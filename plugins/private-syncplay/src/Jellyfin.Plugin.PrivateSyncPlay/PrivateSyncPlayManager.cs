using MediaBrowser.Controller.Session;
using MediaBrowser.Controller.SyncPlay;
using MediaBrowser.Controller.SyncPlay.Requests;
using MediaBrowser.Controller.SyncPlay.PlaybackRequests;
using MediaBrowser.Model.SyncPlay;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.PrivateSyncPlay;

public sealed class PrivateSyncPlayManager : ISyncPlayManager, IDisposable
{
    private readonly ISyncPlayManager _inner;
    private readonly NativePartyGroups? _groups;
    private readonly PartyStore _store;
    private readonly ISessionManager _sessions;
    private readonly Func<Configuration> _configuration;
    private readonly ILogger<PrivateSyncPlayManager> _logger;
    public PluginStatus Status { get; }
    public Configuration Config { get { Status.EnsureAvailable(); return _configuration(); } }

    public PrivateSyncPlayManager(CoreEngine engine, PartyStore store, ISessionManager sessions, Func<Configuration> configuration,
        PluginStatus? status = null, ILogger<PrivateSyncPlayManager>? logger = null)
    {
        _inner = engine.Value;
        _groups = engine.Groups;
        _store = store;
        _sessions = sessions;
        _configuration = configuration;
        Status = status ?? new PluginStatus();
        _logger = logger ?? NullLogger<PrivateSyncPlayManager>.Instance;
        _sessions.SessionEnded += SessionEnded;
        _store.GuestJoined += GuestJoined;
    }

    public GroupInfoDto NewGroup(SessionInfo session, NewGroupRequest request, CancellationToken cancellationToken)
        => Create(session, request, null, null, cancellationToken);

    public GroupInfoDto Create(SessionInfo session, NewGroupRequest request, GroupMode? mode, int? capacity, CancellationToken token)
    {
        lock (_store.Gate)
        {
            var config = Config;
            var effective = mode ?? config.DefaultFor(session.UserId);
            if (!config.CanCreate(session.UserId, effective)) throw new PartyException(403, "This group mode is not permitted.");
            if (string.IsNullOrWhiteSpace(request.GroupName) || request.GroupName.Length > Party.MaxNameLength)
                throw new PartyException(400, $"A group name of 1–{Party.MaxNameLength} characters is required.");
            var max = capacity ?? config.MaxViewers;
            if (max < 1 || max > config.MaxViewers) throw new PartyException(400, "Invalid viewer limit.");
            // NewGroup joins the creator. Never join a second time.
            token.ThrowIfCancellationRequested();
            var group = _inner.NewGroup(session, request, CancellationToken.None);
            _store.RemoveSession(session.Id);
            var party = _store.Create(group.GroupId, session.UserId, session.Id, effective, max, group.GroupName);
            party.PlaybackAnchor = _groups?.Anchor(party.Id);
            // Jellyfin Web can report progress without a queue. If native creation
            // left it empty, use SyncPlay's SetNewQueue path for the current item.
            if (_groups is not null && party.PlaybackAnchor is { ItemId: var queued } && queued == Guid.Empty
                && session.FullNowPlayingItem is { } item && item.Id != Guid.Empty
                && session.NowPlayingItem?.Id == item.Id && _groups.ContainsSession(party.Id, session.Id))
            {
                var position = Math.Max(0, session.PlayState.PositionTicks ?? 0);
                var paused = session.PlayState.IsPaused;
                try
                {
                    _inner.HandleRequest(session, new PlayGroupRequest([item.Id], 0, position), CancellationToken.None);
                    // SyncPlay checks live media access and may reject the queue without throwing.
                    if (_groups.Anchor(party.Id)?.ItemId != item.Id)
                        throw new PartyException(409, "Could not share this video. Check access and try again.");
                    if (paused) _inner.HandleRequest(session, new PauseGroupRequest(), CancellationToken.None);
                    party.PlaybackAnchor = _groups.Anchor(party.Id);
                }
                catch
                {
                    EndParty(party.Id);
                    throw;
                }
            }
            return group;
        }
    }

    public void JoinGroup(SessionInfo session, JoinGroupRequest request, CancellationToken cancellationToken)
    {
        lock (_store.Gate)
        {
            Status.EnsureAvailable();
            var party = _store.Require(request.GroupId); // Unknown groups are never assumed public.
            if (party.Mode == GroupMode.Private && (!party.IsMember(session.Id, session.UserId) || !ContainsNativeSession(party, session.Id)))
                throw new PartyException(404, "Party not found. Use an invitation.");
            JoinAuthorized(session, party, cancellationToken);
        }
    }

    // The controller checks live administrator authority and the opt-in under the store lock.
    internal void JoinFromAdministratorBrowser(SessionInfo session, Guid id, CancellationToken token)
        => JoinAuthorized(session, _store.Require(id), token);

    internal Party? CurrentParty(SessionInfo session, out bool unmanaged)
    {
        var party = _store.ForSession(session.Id, session.UserId);
        var native = _groups?.SessionGroup(session.Id);
        unmanaged = native.HasValue && native != party?.Id;
        return _groups is null || native == party?.Id ? party : null;
    }

    internal bool ContainsNativeSession(Party party, string session) => _groups?.ContainsSession(party.Id, session) != false;

    internal NativePartyPlayback? Playback(Guid id) => _groups?.Playback(id);

    internal HashSet<Guid> NativeAccessibleGroups(SessionInfo session)
        => _inner.ListGroups(session, new ListGroupsRequest()).Select(group => group.GroupId).ToHashSet();

    internal void ObservePlayback(Party party)
    {
        var anchor = _groups?.Anchor(party.Id);
        if (anchor == party.PlaybackAnchor) return;
        party.PlaybackAnchor = anchor;
        _store.Changed(party);
    }

    public void JoinCode(SessionInfo session, string code, CancellationToken token)
    {
        lock (_store.Gate)
        {
            Status.EnsureAvailable();
            _store.RateLimit("code:" + session.UserId);
            _store.RateLimit("code-global", 300);
            JoinAuthorized(session, _store.ByCode(code), token);
        }
    }

    public void JoinInvite(SessionInfo session, string secret, CancellationToken token)
    {
        lock (_store.Gate)
        {
            Status.EnsureAvailable();
            _store.RateLimit("invite:" + session.UserId);
            // An existing member need not redeem again when refreshing a full/used invite.
            var admitted = _store.ForSession(session.Id, session.UserId) is not null;
            var invite = _store.ValidateInvite(secret, Config, admitted ? session.Id : null);
            var party = _store.Require(invite.PartyId);
            var existing = party.IsMember(session.Id, session.UserId);
            JoinAuthorized(session, party, token);
            if (!existing) invite.Uses++;
        }
    }

    private void JoinAuthorized(SessionInfo session, Party party, CancellationToken token)
    {
        if (party.Members.ContainsKey(session.Id) && !party.IsMember(session.Id, session.UserId))
            _store.RemoveSession(session.Id);
        if (party.BlockedUsers.Contains(session.UserId)) throw new PartyException(403, "You have been removed from this party.");
        if (!party.Policy.AllowJoins && !party.IsMember(session.Id, session.UserId) && session.UserId != party.Owner)
            throw new PartyException(403, "This party is not accepting new viewers.");
        _store.CheckSeat(party, session.Id, Config);
        // Keep the native access check, queue handoff and membership confirmation
        // together, including against Jellyfin's own session/wait callbacks.
        if (_groups is null) JoinNative(session, party.Id, token);
        else
        {
            lock (_groups.Gate) JoinNative(session, party.Id, token);
        }
        if (!party.IsMember(session.Id, session.UserId))
        {
            _store.RemoveSession(session.Id);
            party.Members.Add(session.Id, session.UserId);
        }
        party.Account(session.UserId);
        ApplyWaitPermissions(party);
        _store.Changed(party);
    }

    private void JoinNative(SessionInfo session, Guid partyId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_inner.GetGroup(session, partyId) is null) throw new PartyException(403, "You cannot access this party's media.");
        _groups?.RefreshJoinQueue(partyId);
        // Once membership changes, deliver the native handoff even if the HTTP
        // caller has already navigated as a result of receiving GroupJoined.
        _inner.JoinGroup(session, new JoinGroupRequest(partyId), CancellationToken.None);
        if (_groups?.ContainsSession(partyId, session.Id) == false)
            throw new PartyException(409, "The party changed. Open Watch parties to try again.");
    }

    public void LeaveGroup(SessionInfo session, LeaveGroupRequest request, CancellationToken cancellationToken)
    {
        lock (_store.Gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Navigation can cancel the HTTP request while Jellyfin sends GroupLeft.
            // Finish that handoff, and retain membership if the native leave failed.
            try { _inner.LeaveGroup(session, request, CancellationToken.None); }
            catch
            {
                if (_groups is not null && _groups.SessionGroup(session.Id) is null)
                    _store.RemoveSession(session.Id);
                throw;
            }
            _store.RemoveSession(session.Id);
        }
    }
    public List<GroupInfoDto> ListGroups(SessionInfo session, ListGroupsRequest request)
    {
        lock (_store.Gate) { Status.EnsureAvailable(); return _inner.ListGroups(session, request)
              .Where(g => _store.Parties.TryGetValue(g.GroupId, out var p) && p.Mode == GroupMode.Public && !p.BlockedUsers.Contains(session.UserId)).ToList();
        }
    }
    public GroupInfoDto? GetGroup(SessionInfo session, Guid groupId)
    {
        lock (_store.Gate)
        {
            Status.EnsureAvailable();
            if (!_store.Parties.TryGetValue(groupId, out var p) || p.BlockedUsers.Contains(session.UserId)
                || (p.Mode == GroupMode.Private && (!p.IsMember(session.Id, session.UserId) || !ContainsNativeSession(p, session.Id)))) return null;
            return _inner.GetGroup(session, groupId);
        }
    }
    public void HandleRequest(SessionInfo session, IGroupPlaybackRequest request, CancellationToken cancellationToken)
    {
        lock (_store.Gate)
        {
            Status.EnsureAvailable();
            var party = CurrentParty(session, out _) ?? throw new PartyException(404, "Party not found.");
            if (party.BlockedUsers.Contains(session.UserId)) throw new PartyException(403, "You have been removed from this party.");
            if (request is null) throw new PartyException(400, "A playback request is required.");
            var control = party.CanControl(session.UserId);
            var permitted = request.Action switch
            {
                PlaybackRequestType.Ping or PlaybackRequestType.Buffer or PlaybackRequestType.Ready or PlaybackRequestType.IgnoreWait => true,
                PlaybackRequestType.Pause or PlaybackRequestType.Unpause or PlaybackRequestType.Stop or PlaybackRequestType.Seek
                    or PlaybackRequestType.NextItem or PlaybackRequestType.PreviousItem or PlaybackRequestType.SetPlaylistItem => control,
                PlaybackRequestType.Play or PlaybackRequestType.Queue or PlaybackRequestType.RemoveFromPlaylist or PlaybackRequestType.MovePlaylistItem
                    or PlaybackRequestType.SetRepeatMode or PlaybackRequestType.SetShuffleMode => party.CanEditQueue(session.UserId),
                _ => false
            };
            if (!permitted) throw new PartyException(403, "The owner has not allowed this party action.");
            ApplyWaitPermissions(party);
            // A read-only viewer must not pause/seek the group indirectly through buffering/readiness reports.
            if (!control && request.Action is PlaybackRequestType.Buffer or PlaybackRequestType.Ready or PlaybackRequestType.IgnoreWait)
            {
                if (request is ReadyGroupRequest ready) _groups?.CatchUpReadOnlyMember(party.Id, session, ready.PlaylistItemId);
                return;
            }
            _inner.HandleRequest(session, request, cancellationToken);
            if (request.Action != PlaybackRequestType.Ping) ObservePlayback(party);
        }
    }
    public bool IsUserActive(Guid userId) => _inner.IsUserActive(userId);
    public Party OwnedParty(SessionInfo actor, Guid id)
    {
        Status.EnsureAvailable();
        _store.Sweep(Config);
        var party = CurrentParty(actor, out _);
        if (party?.Id != id) throw new PartyException(404, "Party not found for this session.");
        if (party.Owner != actor.UserId) throw new PartyException(403, "Only the party owner may manage participants.");
        return party;
    }
    public void UpdatePolicy(SessionInfo actor, Guid id, PartyPolicy policy, int capacity)
    {
        lock (_store.Gate)
        {
            var party = OwnedParty(actor, id);
            if (capacity < party.Members.Count + (policy.AllowGuests ? _store.GuestCount(id) : 0) || capacity < 1 || capacity > Config.MaxViewers)
                throw new PartyException(400, "The viewer limit must cover current viewers and stay within the server limit.");
            party.Policy = policy; party.Capacity = capacity;
            if (!policy.AllowGuests) _store.RevokeGuestInvitations(party);
            ApplyWaitPermissions(party);
            _store.NotifyDomain(party, "party.settings.changed");
            _store.Changed(party);
        }
    }
    public void SetAccountPermissions(SessionInfo actor, Guid partyId, Guid participant, bool control, bool queue)
    {
        lock (_store.Gate)
        {
            var party = OwnedParty(actor, partyId);
            var account = party.Accounts.Values.FirstOrDefault(a => a.Id == participant) ?? throw new PartyException(404, "Participant not found.");
            if (account.UserId == party.Owner) throw new PartyException(400, "The owner retains management and playback control.");
            account.ControlPlayback = control; account.EditQueue = queue; ApplyWaitPermissions(party);
        _store.NotifyDomain(party, "party.moderation", reason: "account_permissions");
            _store.Changed(party, discovery: false);
        }
    }
    public void Kick(SessionInfo actor, Guid partyId, Guid participant)
    {
        lock (_store.Gate)
        {
            var party = OwnedParty(actor, partyId);
            var guest = _store.Guests(partyId).FirstOrDefault(g => g.Id == participant);
            if (guest is not null) { _store.Revoke(party, guest.InviteId); _store.NotifyDomain(party, "party.moderation", reason: "guest_kicked"); return; }
            var account = party.Accounts.Values.FirstOrDefault(a => a.Id == participant) ?? throw new PartyException(404, "Participant not found.");
            if (account.UserId == party.Owner) throw new PartyException(400, "The owner cannot be kicked. Leave or end the party instead.");
            var targets = _sessions.Sessions.Where(s => s.UserId == account.UserId && party.IsMember(s.Id, s.UserId)).ToArray();
            party.BlockedUsers.Add(account.UserId);
            _store.NotifyDomain(party, "party.moderation", reason: "account_blocked");
            foreach (var session in targets) _store.RemoveSession(session.Id); // Revoke plugin access before native cleanup.
            try
            {
                foreach (var session in targets.Where(s => ContainsNativeSession(party, s.Id)))
                    _inner.LeaveGroup(session, new LeaveGroupRequest(), CancellationToken.None);
            }
            catch (Exception error)
            {
                _logger.LogWarning("Native participant removal failed ({ErrorType}); ending the party.", error.GetType().Name);
                EndParty(partyId); throw new PartyException(503, "Removal could not be confirmed; the party was ended for safety.");
            }
        }
    }
    public void Unblock(SessionInfo actor, Guid partyId, Guid participant)
    {
        lock (_store.Gate)
        {
            var party = OwnedParty(actor, partyId);
            var account = party.Accounts.Values.FirstOrDefault(a => a.Id == participant) ?? throw new PartyException(404, "Participant not found.");
            party.BlockedUsers.Remove(account.UserId); // Does not rejoin, restore permissions, or redeem an invitation.
        _store.NotifyDomain(party, "party.moderation", reason: "account_unblocked");
            _store.Changed(party);
        }
    }
    private void ApplyWaitPermissions(Party party)
    {
        try
        {
            foreach (var session in _sessions.Sessions.Where(s => party.IsMember(s.Id, s.UserId)))
            {
                var readOnly = !party.CanControl(session.UserId);
                if (readOnly == party.ReadOnlySessions.Contains(session.Id)) continue;
                _inner.HandleRequest(session, new IgnoreWaitGroupRequest(readOnly), CancellationToken.None);
                if (readOnly) party.ReadOnlySessions.Add(session.Id); else party.ReadOnlySessions.Remove(session.Id);
            }
        }
        catch (Exception error)
        {
            _logger.LogWarning("Native wait policy update failed ({ErrorType}); ending the party.", error.GetType().Name);
            EndParty(party.Id); throw new PartyException(503, "Permissions could not be applied safely; the party was ended.");
        }
    }
    public void EndParty(Guid id)
    {
        lock (_store.Gate)
        {
            var party = _store.Require(id);
            // Revoke before contacting the native engine: failed cleanup must never leave a valid lease.
            _store.Close(id);
            foreach (var session in _sessions.Sessions.Where(s => party.IsMember(s.Id, s.UserId) && ContainsNativeSession(party, s.Id)).ToArray())
            {
                try { _inner.LeaveGroup(session, new LeaveGroupRequest(), CancellationToken.None); }
                catch (Exception error) { _logger.LogWarning("Native SyncPlay group cleanup failed ({ErrorType}).", error.GetType().Name); }
            }
        }
    }
    private void SessionEnded(object? sender, SessionEventArgs e) { lock (_store.Gate) _store.RemoveSession(e.SessionInfo.Id); }
    private void GuestJoined(Party party, Guest guest)
    {
        // Notification only: guests never become core SyncPlay sessions or buffering participants.
        try
        {
            foreach (var session in _sessions.Sessions.Where(s => party.IsMember(s.Id, s.UserId)).ToArray())
                _ = NotifyGuestJoined(session.Id, party.Id, guest.Name);
        }
        catch (Exception error) { _logger.LogWarning("Guest join notification failed ({ErrorType}).", error.GetType().Name); }
    }
    private async Task NotifyGuestJoined(string session, Guid party, string name)
    {
        try { await _sessions.SendSyncPlayGroupUpdate(session, new SyncPlayUserJoinedUpdate(party, name), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception error) { _logger.LogWarning("Guest join notification failed ({ErrorType}).", error.GetType().Name); }
    }
    public void Dispose()
    {
        _sessions.SessionEnded -= SessionEnded;
        _store.GuestJoined -= GuestJoined;
    }
}

// Retains the actual registered core instance without a second SyncPlay engine or circular DI.
public sealed record CoreEngine(ISyncPlayManager Value) : IDisposable
{
    internal NativePartyGroups? Groups { get; init; }
    public void Dispose() => (Value as IDisposable)?.Dispose();
}
