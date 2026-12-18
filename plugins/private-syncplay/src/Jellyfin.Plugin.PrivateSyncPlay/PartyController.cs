using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Controller.SyncPlay.Requests;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.SyncPlay;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;

namespace Jellyfin.Plugin.PrivateSyncPlay;

[ApiController, Route("PrivateSyncPlay"), Authorize(Policy = Policies.SyncPlayHasAccess), RequestSizeLimit(8192)]
public sealed class PartyController(PrivateSyncPlayManager manager, PartyStore store, ISessionManager sessions, IUserManager users,
    ILibraryManager? library = null) : ControllerBase
{
    private User RequireUser(Guid id)
    {
        var user = users.GetUserById(id) ?? throw new PartyException(403, "User not found.");
        if (user.SyncPlayAccess == SyncPlayUserAccessType.None || user.Permissions.Any(p => p.Kind == PermissionKind.IsDisabled && p.Value))
            throw new PartyException(403, "SyncPlay access is unavailable.");
        return user;
    }

    private string Claim(string name) => User.FindFirst("Jellyfin-" + name)?.Value ?? string.Empty;

    private Guid ActorId()
    {
        if (User.Identity?.IsAuthenticated != true || !bool.TryParse(Claim("IsApiKey"), out var apiKey) || apiKey ||
            !Guid.TryParse(Claim("UserId"), out var id) || id == Guid.Empty || string.IsNullOrEmpty(Claim("DeviceId")))
            throw new PartyException(403, "A signed-in user and device are required.");
        return id;
    }

    private (SessionInfo Session, User Account) ExistingActor()
    {
        var user = RequireUser(ActorId());
        var client = Claim("Client");
        var device = Claim("DeviceId");
        var session = sessions.Sessions.FirstOrDefault(s => s.UserId == user.Id
            && string.Equals(s.DeviceId, device, StringComparison.OrdinalIgnoreCase)
            && string.Equals(s.Client, client, StringComparison.OrdinalIgnoreCase))
            ?? throw new PartyException(403, "A signed-in device is required.");
        return (session, user);
    }

    private async Task<(SessionInfo Session, User Account)> Actor()
    {
        var id = ActorId();
        var user = RequireUser(id);
        var session = await sessions.LogSessionActivity(Claim("Client"), Claim("Version"), Claim("DeviceId"), Claim("Device"),
            HttpContext.Connection.RemoteIpAddress?.ToString() ?? string.Empty, user);
        if (session.UserId != id) throw new PartyException(403, "The session account changed.");
        return (session, user);
    }

    private async Task<SessionInfo> Session() => (await Actor()).Session;

    [HttpGet("Me")]
    public async Task<object> Me()
    {
        var (session, account) = await Actor();
        lock (store.Gate)
        {
            var config = manager.Config;
            store.Sweep(config);
            var party = manager.CurrentParty(session, out var unmanaged);
            return Describe(session, account, config, party, unmanaged);
        }
    }

    private object Describe(SessionInfo session, User account, Configuration config, Party? party, bool unmanaged)
    {
        var mayCreate = account.SyncPlayAccess == SyncPlayUserAccessType.CreateAndJoinGroups;
        var canCreatePublic = mayCreate && config.CanCreate(account.Id, GroupMode.Public);
        var canCreatePrivate = mayCreate && config.CanCreate(account.Id, GroupMode.Private);
        var owned = party?.Owner == account.Id;
        return new { RealtimeReady = session.SessionControllers.Any(c => c.IsSessionActive),
            DefaultMode = canCreatePublic || canCreatePrivate ? config.DefaultFor(account.Id).ToString() : null,
            DefaultPartyName = canCreatePublic || canCreatePrivate ? DefaultPartyName(account.Username) : null,
            CanCreatePublic = canCreatePublic, CanCreatePrivate = canCreatePrivate, UnmanagedGroup = unmanaged,
            CanInviteGuests = config.CanInviteGuests(account.Id), config.MaxViewers, config.MaxInviteUses,
            Party = party is null ? null : new { party.Id, party.Name, Mode = party.Mode.ToString(), party.Capacity,
                IsOwner = owned, AllowGuests = party.Policy.AllowGuests, AcceptingJoins = party.Policy.AllowJoins,
                CanControlPlayback = party.CanControl(account.Id), CanEditQueue = party.CanEditQueue(account.Id),
                Code = owned && party.Mode == GroupMode.Private ? party.Code : null,
                Viewers = party.Members.Count + store.GuestCount(party.Id),
                Invites = owned ? store.Invites(party.Id).Select(i => new { i.Id, i.AllowGuests, i.Uses, i.MaxUses, i.ExpiresAt }).ToArray() : [] } };
    }

    private static string DefaultPartyName(string username)
    {
        const string suffix = "'s party";
        var available = Party.MaxNameLength - suffix.Length;
        if (username.Length > available)
        {
            if (char.IsHighSurrogate(username[available - 1])) available--;
            username = username[..available].TrimEnd();
        }
        return username + suffix;
    }

    private static bool CanBrowseAll(User user, Configuration config) => config.AllowAdministratorPartyBrowsing
        && user.Permissions.Any(p => p.Kind == PermissionKind.IsAdministrator && p.Value);

    private static PartyChange? VisiblePartyChanges(Party? party, User user)
        => party?.Owner == user.Id ? party.OwnerChanges : party?.Changes;

    private static string Cursor(PartyChange discovery, PartyChange? member, bool unmanaged)
        => $"{discovery.Revision:N}{member?.Revision ?? Guid.Empty:N}{(unmanaged ? 1 : 0)}";

    [HttpGet("View")]
    public object ViewParties()
    {
        lock (store.Gate)
        {
            var (session, account) = ExistingActor();
            var config = manager.Config;
            store.Sweep(config);
            var party = manager.CurrentParty(session, out var unmanaged);
            var browseAll = CanBrowseAll(account, config);
            var accessible = party is null ? manager.NativeAccessibleGroups(session) : [];
            IEnumerable<Party> candidates = party is null ? store.Parties.Values : [];
            var items = new Dictionary<Guid, BaseItem?>();
            var viewerAccounts = new Dictionary<Guid, User?>();
            var guestCounts = party is null ? store.GuestCounts() : null;
            var rows = candidates.Where(p => browseAll || (p.Mode == GroupMode.Public && !p.BlockedUsers.Contains(account.Id)))
                .OrderByDescending(p => p.Owner == account.Id).ThenByDescending(p => p.CreatedAt).ThenBy(p => p.Id)
                .Select(p =>
                {
                    var playback = manager.Playback(p.Id);
                    var nativeAccess = accessible.Contains(p.Id) && !p.BlockedUsers.Contains(account.Id);
                    var state = playback?.State switch { GroupStateType.Playing => "Playing", GroupStateType.Paused or GroupStateType.Waiting => "Paused", _ => "Idle" };
                    BaseItem? item = null;
                    if (nativeAccess && playback is { ItemId: var id } && id != Guid.Empty && state != "Idle"
                        && !items.TryGetValue(id, out item))
                        items[id] = item = library?.GetItemById<BaseItem>(id, account);
                    var duration = item?.RunTimeTicks / (double)TimeSpan.TicksPerSecond;
                    var media = item is null ? null : new { item.Id, item.Name, HasImage = item.HasImage(ImageType.Primary, 0),
                        Duration = duration, Position = Math.Clamp(playback!.Value.Position, 0, duration ?? double.MaxValue) };
                    var guests = guestCounts!.GetValueOrDefault(p.Id);
                    var viewers = p.Members.Count + guests;
                    var capacity = Math.Min(p.Capacity, config.MaxViewers);
                    var canJoin = playback.HasValue && nativeAccess
                        && (p.Policy.AllowJoins || p.Owner == account.Id)
                        && viewers < capacity;
                    return new { p.Id, p.Name, p.CreatedAt, Mode = p.Mode.ToString(), IsOwner = p.Owner == account.Id,
                        CanJoin = canJoin, State = state, Media = media, Viewers = viewers, Capacity = capacity,
                        Avatars = ViewerAvatars(p, guests, account.Id, nativeAccess, browseAll, viewerAccounts) };
                }).ToArray();
            return new { Cursor = Cursor(browseAll ? store.AllChanges : store.PublicChanges, VisiblePartyChanges(party, account), unmanaged),
                Me = Describe(session, account, config, party, unmanaged),
                Parties = rows, CanBrowsePrivateParties = browseAll,
                Members = party is null ? null : Members(party, party.Owner == account.Id) };
        }
    }

    private sealed record ViewerAvatar(string? Name = null, Guid? ImageId = null);

    private ViewerAvatar[] ViewerAvatars(Party party, int guests, Guid actor, bool nativeAccess, bool administrator, Dictionary<Guid, User?> accounts)
    {
        const int limit = 4;
        var icons = new List<ViewerAvatar>(limit);
        foreach (var id in party.Members.Values.Distinct().Take(limit))
        {
            User? user = null;
            if (nativeAccess && !accounts.TryGetValue(id, out user))
                accounts[id] = user = users.GetUserById(id);
            var visible = user is not null && !user.Permissions.Any(p => p.Value &&
                (p.Kind == PermissionKind.IsDisabled || (p.Kind == PermissionKind.IsHidden && !administrator && id != actor)));
            icons.Add(visible ? new(user!.Username, user.ProfileImage is null ? null : id) : new());
        }
        icons.AddRange(Enumerable.Repeat(new ViewerAvatar(), Math.Min(guests, limit - icons.Count)));
        return icons.ToArray();
    }

    [HttpGet("Changes")]
    public async Task<IActionResult> Changes([FromQuery, StringLength(65, MinimumLength = 65)] string cursor)
    {
        string sessionId;
        Task discoverySignal;
        Task? memberSignal;
        lock (store.Gate)
        {
            var (session, account) = ExistingActor();
            var discovery = CanBrowseAll(account, manager.Config) ? store.AllChanges : store.PublicChanges;
            var party = manager.CurrentParty(session, out var unmanaged);
            var member = VisiblePartyChanges(party, account);
            if (cursor != Cursor(discovery, member, unmanaged)) return Ok(new { Changed = true });
            sessionId = session.Id;
            store.StartWatching(sessionId);
            discoverySignal = discovery.Wait;
            memberSignal = member?.Wait;
        }
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        wait.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var changed = memberSignal is null ? discoverySignal.WaitAsync(wait.Token)
                : await Task.WhenAny(discoverySignal.WaitAsync(wait.Token), memberSignal.WaitAsync(wait.Token));
            await changed;
            return Ok(new { Changed = true });
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { return new EmptyResult(); }
        catch (OperationCanceledException) when (wait.IsCancellationRequested) { return Ok(new { Changed = false }); }
        finally
        {
            wait.Cancel();
            lock (store.Gate) store.StopWatching(sessionId);
        }
    }

    [HttpPost("Groups/{id:guid}/AdministratorJoin"), Authorize(Policy = Policies.SyncPlayJoinGroup)]
    public async Task<IActionResult> AdministratorJoin(Guid id)
    {
        var site = Request.Headers["Sec-Fetch-Site"].ToString();
        if ((site.Length > 0 && site is not ("same-origin" or "none"))
            || (Request.Headers.TryGetValue("Origin", out var origin)
                && !string.Equals(origin.ToString(), $"{Request.Scheme}://{Request.Host}", StringComparison.OrdinalIgnoreCase)))
            throw new PartyException(403, "Same-origin requests are required.");
        var (session, account) = await Actor();
        lock (store.Gate)
        {
            if (session.UserId != account.Id || !CanBrowseAll(RequireUser(account.Id), manager.Config))
                throw new PartyException(403, "Administrator party browsing is unavailable.");
            manager.JoinFromAdministratorBrowser(session, id, HttpContext.RequestAborted);
        }
        return NoContent();
    }
    [HttpPost("Groups"), Authorize(Policy = Policies.SyncPlayCreateGroup)]
    public async Task<object> Create(CreateRequest request)
    {
        var session = await Session();
        return manager.Create(session, new NewGroupRequest(request.Name.Trim()), request.Mode, request.MaxViewers, HttpContext.RequestAborted);
    }
    [HttpPost("JoinCode"), Authorize(Policy = Policies.SyncPlayJoinGroup)]
    public async Task<IActionResult> JoinCode(CodeRequest request)
    {
        manager.JoinCode(await Session(), request.Code, HttpContext.RequestAborted);
        return NoContent();
    }
    [HttpPost("JoinInvite"), Authorize(Policy = Policies.SyncPlayJoinGroup)]
    public async Task<IActionResult> JoinInvite(TokenRequest request)
    {
        manager.JoinInvite(await Session(), request.Token, HttpContext.RequestAborted);
        return NoContent();
    }
    [HttpPost("Invites")]
    public async Task<object> Invite(InviteRequest request)
    {
        var session = await Session();
        lock (store.Gate)
        {
            var party = manager.CurrentParty(session, out _) ?? throw new PartyException(404, "Join a party first.");
            var invite = store.Issue(party, session.UserId, request.AllowGuests, request.MaxUses, request.ExpiresAt, manager.Config);
            return new { invite.Value.Id, invite.Token };
        }
    }
    [HttpDelete("Invites/{id:guid}")]
    public async Task<IActionResult> Revoke(Guid id)
    {
        var session = await Session();
        lock (store.Gate)
        {
            var party = manager.CurrentParty(session, out _) ?? throw new PartyException(404, "Party not found.");
            if (party.Owner != session.UserId) throw new PartyException(403, "Only the owner may revoke invitations.");
            store.Revoke(party, id);
        }
        return NoContent();
    }
    [HttpGet("Groups/{id:guid}/Management")]
    public async Task<object> Management(Guid id)
    {
        var actor = await Session();
        lock (store.Gate)
        {
            store.Sweep(manager.Config); var party = manager.OwnedParty(actor, id);
            return Members(party, true);
        }
    }

    private object Members(Party party, bool owner)
    {
        if (!owner)
            return new { Participants = party.Members.Values.GroupBy(id => id).Select(group => new {
                Name = users.GetUserById(group.Key)?.Username ?? "Signed-in participant", Sessions = group.Count(),
                Kind = "account", IsOwner = group.Key == party.Owner }).Concat(store.Guests(party.Id).Select(g => new {
                g.Name, Sessions = 1, Kind = "guest", IsOwner = false })).ToArray() };
        var snapshot = PartyManagementSnapshot.Capture(party, store, sessions, users, manager.Config);
        var participants = snapshot.Accounts.Select(a => (object)new { Id = a.ParticipantId, a.Name, Kind = "account", Sessions = a.SessionCount, a.IsOwner,
            CanControlPlayback = a.EffectivePermissions.ControlPlayback, CanEditQueue = a.EffectivePermissions.EditQueue,
            PlaybackAllowed = a.Permissions.ControlPlayback, QueueAllowed = a.Permissions.EditQueue }).ToList();
        participants.AddRange(snapshot.Guests.Select(g => (object)new { Id = g.ParticipantId, g.Name, Kind = "guest", Sessions = 1, IsOwner = false,
            SharedInviteViewers = g.SharedInviteGuestCount }));
        return new { party.Id, party.Capacity, Policy = party.Policy, Participants = participants,
            Blocked = snapshot.BlockedAccounts.Select(a => new { Id = a.ParticipantId, a.Name }).ToArray() };
    }
    [HttpPost("Groups/{id:guid}/Policy")]
    public async Task<IActionResult> Policy(Guid id, PartyPolicyRequest request)
    {
        manager.UpdatePolicy(await Session(), id, new(request.AllowJoins!.Value, request.AllowGuests!.Value,
            request.ParticipantsControlPlayback!.Value, request.ParticipantsEditQueue!.Value), request.MaxViewers!.Value);
        return NoContent();
    }
    [HttpPost("Groups/{id:guid}/Participants/{participant:guid}/Permissions")]
    public async Task<IActionResult> Permissions(Guid id, Guid participant, ParticipantPermissionRequest request)
    {
        var actor = await Session();
        if (request.Kind == "account")
        {
            if (!request.ControlPlayback.HasValue || !request.EditQueue.HasValue) throw new PartyException(400, "Both account permissions are required.");
            manager.SetAccountPermissions(actor, id, participant, request.ControlPlayback.Value, request.EditQueue.Value);
        }
        else throw new PartyException(400, "Only account playback and queue permissions can be changed here. Guest player options are administrator-only.");
        return NoContent();
    }
    [HttpDelete("Groups/{id:guid}/Participants/{participant:guid}")]
    public async Task<IActionResult> Kick(Guid id, Guid participant)
    { manager.Kick(await Session(), id, participant); return NoContent(); }
    [HttpPost("Groups/{id:guid}/Blocked/{participant:guid}/Unblock")]
    public async Task<IActionResult> Unblock(Guid id, Guid participant)
    { manager.Unblock(await Session(), id, participant); return NoContent(); }
    [HttpDelete("Groups/{id:guid}")]
    public async Task<IActionResult> EndParty(Guid id)
    {
        var actor = await Session();
        lock (store.Gate)
        {
            var party = store.Require(id);
            if (party.Owner != actor.UserId && users.GetUserById(actor.UserId)?.Permissions.Any(p => p.Kind == PermissionKind.IsAdministrator && p.Value) != true)
                throw new PartyException(403, "Only the owner or administrator may end this party.");
            manager.EndParty(id);
        }
        return NoContent();
    }
}

public sealed record CreateRequest([Required, StringLength(Party.MaxNameLength, MinimumLength = 1)] string Name, GroupMode? Mode, int? MaxViewers);
public sealed record CodeRequest([Required, StringLength(8, MinimumLength = 6)] string Code);
public sealed record TokenRequest([Required, StringLength(64, MinimumLength = 64)] string Token);
public sealed record InviteRequest(bool AllowGuests, int MaxUses, DateTimeOffset? ExpiresAt);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartyPolicyRequest([Required] bool? AllowJoins, [Required] bool? AllowGuests,
    [Required] bool? ParticipantsControlPlayback, [Required] bool? ParticipantsEditQueue, [Required, Range(1, 1000)] int? MaxViewers);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ParticipantPermissionRequest([Required] string Kind, bool? ControlPlayback, bool? EditQueue);
