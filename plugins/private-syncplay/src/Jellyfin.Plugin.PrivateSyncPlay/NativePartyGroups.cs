using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using MediaBrowser.Controller.Session;
using MediaBrowser.Controller.SyncPlay;
using MediaBrowser.Controller.SyncPlay.GroupStates;
using MediaBrowser.Model.SyncPlay;

namespace Jellyfin.Plugin.PrivateSyncPlay;

public readonly record struct NativePartyPlayback(Guid ItemId, GroupStateType State, double Position);

internal readonly record struct NativePartyPlaybackAnchor(Guid ItemId, GroupStateType State, long PositionTicks, DateTime Activity, DateTime QueueChanged)
{
    internal double Position => PositionTicks / (double)TimeSpan.TicksPerSecond
        + (State == GroupStateType.Playing ? Math.Max(0, (DateTime.UtcNow - Activity).TotalSeconds) : 0);
}

// Jellyfin 12.4 exposes group membership updates and queue commands, but no server-side
// query for a group's current item or session membership. Bind only the reviewed native
// manager and group, using their own locks. Session progress is never a queue authority.
internal sealed class NativePartyGroups
{
    private readonly IDictionary _groups;
    private readonly IDictionary _memberships;
    private readonly FieldInfo _state;
    public Lock Gate { get; }

    private NativePartyGroups(IDictionary groups, IDictionary memberships, FieldInfo state, Lock gate)
    {
        _groups = groups;
        _memberships = memberships;
        _state = state;
        Gate = gate;
    }

    internal static Func<ISyncPlayManager, NativePartyGroups>? Bind(Type manager)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var group = manager.Assembly.GetType("Emby.Server.Implementations.SyncPlay.Group");
        if (manager.FullName != "Emby.Server.Implementations.SyncPlay.SyncPlayManager"
            || group is null || !typeof(IGroupStateContext).IsAssignableFrom(group)) return null;
        var groups = manager.GetField("_groups", fields);
        var memberships = manager.GetField("_sessionToGroupMap", fields);
        var gate = manager.GetField("_groupsLock", fields);
        var state = group.GetField("_state", fields);
        if (groups?.FieldType != typeof(ConcurrentDictionary<,>).MakeGenericType(typeof(Guid), group)
            || memberships?.FieldType != typeof(ConcurrentDictionary<,>).MakeGenericType(typeof(string), group)
            || gate?.FieldType != typeof(Lock) || state?.FieldType != typeof(IGroupState)) return null;
        return engine => new((IDictionary)groups.GetValue(engine)!, (IDictionary)memberships.GetValue(engine)!,
            state, (Lock)gate.GetValue(engine)!);
    }

    // Called under Gate after the native media-access check, before JoinGroup. This
    // refreshes only LastChange: Web otherwise drops an unchanged or older queue
    // after leaving/rejoining or switching from a group whose queue changed later.
    internal void RefreshJoinQueue(Guid id)
    {
        if (_groups[id] is not IGroupStateContext group) return;
        lock (group)
        {
            if (group.PlayQueue.IsItemPlaying())
                group.PlayQueue.SetPlayingItemByIndex(group.PlayQueue.PlayingItemIndex);
        }
    }

    internal bool ContainsSession(Guid group, string session)
        => SessionGroup(session) == group;

    internal Guid? SessionGroup(string session) => (_memberships[session] as IGroupStateContext)?.GroupId;

    internal NativePartyPlayback? Playback(Guid id) => Anchor(id) is { } anchor
        ? new(anchor.ItemId, anchor.State, anchor.Position) : null;

    internal NativePartyPlaybackAnchor? Anchor(Guid id)
    {
        lock (Gate)
        {
            if (_groups[id] is not IGroupStateContext group) return null;
            lock (group)
            {
                if (_state.GetValue(group) is not IGroupState state) return null;
                var item = group.PlayQueue.GetPlayingItemId();
                return new(item, state.Type, group.SanitizePositionTicks(group.PositionTicks), group.LastActivity, group.PlayQueue.LastChange);
            }
        }
    }

    internal void CatchUpReadOnlyMember(Guid id, SessionInfo session, Guid playlistItem)
    {
        lock (Gate)
        {
            if (!ContainsSession(id, session.Id) || _groups[id] is not IGroupStateContext group) return;
            lock (group)
            {
                if (playlistItem == Guid.Empty || playlistItem != group.PlayQueue.GetPlayingItemPlaylistId()
                    || _state.GetValue(group) is not IGroupState state || state.Type == GroupStateType.Idle) return;
                // A late-loading read-only client may have missed the broadcast.
                // Reply only to it, without allowing Ready to change group state.
                var command = group.NewSyncPlayCommand(state.Type == GroupStateType.Playing ? SendCommandType.Unpause : SendCommandType.Pause);
                _ = group.SendCommand(session, SyncPlayBroadcastType.CurrentSession, command, CancellationToken.None);
            }
        }
    }
}
