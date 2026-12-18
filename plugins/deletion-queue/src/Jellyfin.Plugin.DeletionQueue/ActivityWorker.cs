using System.Diagnostics;
using System.Threading.Channels;
using DeletionQueue.Core;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DeletionQueue;

public sealed class ActivityWorker(QueueRuntime runtime, TargetResolver resolver, LiveIdentity identity,
    ISessionManager sessions, IUserDataManager userData, TimeProvider clock, ILogger<ActivityWorker> logger, ActivityFence fence,
    ILibraryManager? library = null) : BackgroundService
{
    private sealed record Captured(Guid Item, Guid[] Users, string? Session, bool Stopped, DateTimeOffset At, bool Notify,
        KeyValuePair<Guid, MetadataChange>[]? Changes = null);
    private readonly Channel<Captured> events = Channel.CreateBounded<Captured>(new BoundedChannelOptions(256)
    { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly Dictionary<string, (long Position, DateTimeOffset At)> progress = [];
    private readonly object progressLock = new();
    private DateTimeOffset lastUtc;
    private long lastTimestamp;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // No journal replay or writes on Jellyfin's startup/event dispatch thread.
        await Task.Yield();
        try
        {
            if (!runtime.Available) return;
            sessions.PlaybackStart += Started;
            sessions.PlaybackProgress += Playback;
            sessions.PlaybackStopped += Stopped;
            userData.UserDataSaved += Interaction;
            if (library is not null)
            {
                library.ItemUpdated += ItemUpdated;
                library.ItemAdded += EpisodeStructureChanged;
                library.ItemRemoved += EpisodeStructureChanged;
            }
            runtime.Write(Guid.NewGuid(), "collector", "CollectionStarted", state =>
            {
                QueueRules.BreakCoverage(state, "RestartWarmup", clock.GetUtcNow());
                return true;
            });
            runtime.MarkCollectorStarted();
            lastUtc = clock.GetUtcNow(); lastTimestamp = Stopwatch.GetTimestamp();
            var nextTick = Stopwatch.GetTimestamp();
            while (!stoppingToken.IsCancellationRequested)
            {
                // Bounded batch prevents playback traffic starving coverage checks or shutdown.
                var processed = 0;
                 for (; processed < 64 && !stoppingToken.IsCancellationRequested && events.Reader.TryRead(out var captured); processed++)
                 {
                     var signal = false;
                     try{
                         string? key;
                         try { key = resolver.ActivityKey(captured.Item); }
                         catch (QueueException error) when (error.Code == "ActivityTargetUnverified") { key = null; }
                         if (key is null)
                         {
                             runtime.MarkCollectorFailed();
                             // Presentation-only rules can match media with no removal-provider ID.
                             signal = true;
                             continue;
                        }
                         var kind = captured.Notify ? "ActivityCaptured" : captured.Stopped ? "PlaybackStoppedCaptured" : "PlaybackProgressCaptured";
                         runtime.Observe("jellyfin-activity", kind, state =>
                        {
                            foreach (var user in captured.Users) QueueRules.RecordActivity(state, user, key, captured.Session, captured.Stopped, captured.At);
                            return true;
                         });
                         signal = true;
                     }
                     catch
                     {
                         var wasHealthy = runtime.CollectorHealthy;
                         runtime.MarkCollectorFailed();
                         if (!runtime.Available) throw;
                         if (wasHealthy) logger.LogWarning("Activity processing was incomplete; fresh playback verification is required.");
                     }
                     finally
                     {
                         fence.Captured();
                         if (signal && captured.Changes is { } changes) runtime.RequestMetadataReevaluation(changes);
                     }
                }
                stoppingToken.ThrowIfCancellationRequested();
                if (Stopwatch.GetTimestamp() >= nextTick)
                {
                    try { Tick(); }
                    catch (QueueException e) when (e.Code == "QueueBusy")
                    {
                        // Coverage remains incomplete until a later heartbeat
                        // commits and the native activity scan is verified.
                        runtime.MarkCollectorFailed();
                    }
                    nextTick = Stopwatch.GetTimestamp() + (30 * Stopwatch.Frequency);
                }
                if (processed > 0)
                {
                    // Preserve write pacing even when a flood arrives as many small batches.
                    await Task.Delay(100, stoppingToken);
                    continue;
                }
                var remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), nextTick);
                if (remaining <= TimeSpan.Zero) continue;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(remaining);
                try
                {
                    if (!await events.Reader.WaitToReadAsync(deadline.Token)) break;
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { /* Heartbeat due. */ }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            runtime.MarkCollectorFailed();
            // Hosted-service exceptions must not reach HostOptions.BackgroundServiceExceptionBehavior.StopHost.
            try { logger.LogError("Deletion queue collector stopped safely ({FailureType}); coverage is incomplete. Jellyfin remains running.", error.GetType().Name); } catch (Exception) { }
        }
        finally
        {
            runtime.MarkCollectorStopped();
            try { sessions.PlaybackStart -= Started; } catch (Exception) { }
            try { sessions.PlaybackProgress -= Playback; } catch (Exception) { }
            try { sessions.PlaybackStopped -= Stopped; } catch (Exception) { }
            try { userData.UserDataSaved -= Interaction; } catch (Exception) { }
            if (library is not null)
            {
                library.ItemUpdated -= ItemUpdated;
                library.ItemAdded -= EpisodeStructureChanged;
                library.ItemRemoved -= EpisodeStructureChanged;
            }
            events.Writer.TryComplete();
            while (events.Reader.TryRead(out _)) fence.Captured();
        }
    }

    private void Tick()
    {
        var now = clock.GetUtcNow();
        var timestamp = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(lastTimestamp, timestamp);
        var clockHealthy = Math.Abs(((now - lastUtc) - elapsed).TotalSeconds) < 10;
        var gap=runtime.CollectorFailureGeneration;
        var recovering=!runtime.CollectorHealthy;
        if (clockHealthy && !recovering && runtime.TryIdleHeartbeat(now))
        {
            lastUtc = now; lastTimestamp = timestamp;
            return;
        }
        runtime.Observe("collector", "CoverageHeartbeatAndEvaluation", state =>
        {
            if (!clockHealthy) { state.ClockHealthy = false; QueueRules.BreakCoverage(state, "ClockDiscontinuity", now); }
            if (recovering) QueueRules.BreakCoverage(state, "CollectorFailure", now);
            state.CoverageHealthy = runtime.CollectorHealthy && state.ClockHealthy;
            state.LastHeartbeat = now;
            if (state.CoverageHealthy) state.CoverageProblem = "NativeHistoryVerificationRequired";
            foreach (var p in state.Proposals.Where(p => !p.Terminal && p.Claim is null && !QueueRules.HistoricalMediaNeedsReview(p)))
            {
                var previous = (p.Status, p.Reason, p.NotBefore, p.EligibleSince, p.DelayFloorHours);
                 QueueRules.Expire(state, p, now);
                 if (p.Terminal) continue;
                 var owner = identity.Account(p.OwnerId);
                 var authority = QueueRules.Authority(state, owner.Id);
                 var authorized = owner.Enabled && authority != ProposalAuthority.Denied &&
                     (authority == ProposalAuthority.AnyAccessibleItem || p.Target.OwnRequestVerified) &&
                     (p.AutomaticAuthorizerId is not { } authorizer || identity.Account(authorizer) is { Enabled: true, Administrator: true }) &&
                     resolver.Accessible(owner.Id, p.Target);
                // The execution worker supplies fresh target/inventory evidence. Do not erase its eligibility epoch here.
                if (!authorized || !state.CoverageHealthy)
                    QueueRules.Evaluate(state, p, new EvaluationEvidence(authorized, false, false, true, true), now);
                if (previous != (p.Status, p.Reason, p.NotBefore, p.EligibleSince, p.DelayFloorHours)) p.Revision++;
            }
            return true;
        });
        lastUtc = now; lastTimestamp = timestamp;
        // A newer concurrent fault is not acknowledged by this write. Recovering
        // collector health does not replace a fresh native-history verification.
        if(recovering)runtime.AcknowledgeCollectorGap(gap);
    }

    private void Started(object? sender, PlaybackProgressEventArgs e) => Record(e, false, true);
    private void Playback(object? sender, PlaybackProgressEventArgs e) => Record(e, false, false);
    private void Stopped(object? sender, PlaybackStopEventArgs e) => Record(e, true, true);
    private void Record(PlaybackProgressEventArgs e, bool stopped, bool force)
    {
        try
        {
            if (e.Item is not (Movie or Series or Episode or Season)) return;
            var participants = (e.Users??[]).Take(33).ToArray();
            var users = participants.Select(u => u.Id).Concat(e.Session?.UserId is {} nativeUser&&nativeUser!=Guid.Empty?new[]{nativeUser}:[])
                .Concat(e.Session?.AdditionalUsers?.Select(u=>u.UserId)??[]).Distinct().Take(33).ToArray();
            var session=e.PlaySessionId is {Length:>0 and <=128}?e.PlaySessionId:e.Session?.Id is {Length:>0 and <=120} nativeSession?"native:"+nativeSession:null;
            if (participants.Length>32||users.Length is 0 or >32||users.Contains(Guid.Empty)||session is null) { runtime.MarkCollectorFailed(); return; }
            var now = clock.GetUtcNow(); var position = e.PlaybackPositionTicks ?? 0;
            lock (progressLock)
            {
                if (!force && progress.TryGetValue(session, out var previous) && now - previous.At < TimeSpan.FromMinutes(1) &&
                    Math.Abs((decimal)position - previous.Position) < TimeSpan.FromSeconds(30).Ticks) return;
                if (stopped) progress.Remove(session);
                else { if (progress.Count >= 1024 && !progress.ContainsKey(session)) { runtime.MarkCollectorFailed(); return; } progress[session] = (position, now); }
            }
            fence.Capturing();
             if (!events.Writer.TryWrite(new Captured(e.Item.Id, users, session, stopped, now, force && !stopped,
                  force ? MetadataTargets(e.Item, MetadataChange.Playback | MetadataChange.ResumePosition) : null))) { fence.Captured(); runtime.MarkCollectorFailed(); }
        }
        catch (Exception) { runtime.MarkCollectorFailed(); }
    }
    private void Interaction(object? sender, UserDataSaveEventArgs e)
    {
        try
        {
            if (e.Item is not (Movie or Series or Episode or Season)) return;
             if (e.SaveReason is UserDataSaveReason.PlaybackStart or UserDataSaveReason.PlaybackFinished or UserDataSaveReason.PlaybackProgress)
             {
                // A native user-data save can arrive even if the session report
                // cannot be attributed to a removal-provider activity key.
                  var playbackChange = e.SaveReason == UserDataSaveReason.PlaybackProgress
                      ? MetadataChange.ResumePosition : MetadataChange.Playback | MetadataChange.ResumePosition;
                  runtime.RequestMetadataReevaluation(MetadataTargets(e.Item, playbackChange));
                return;
            }
             var change = e.SaveReason switch
             {
                  UserDataSaveReason.TogglePlayed => MetadataChange.Playback | MetadataChange.ResumePosition,
                 UserDataSaveReason.UpdateUserRating => MetadataChange.UserRating,
                  UserDataSaveReason.UpdateUserData or UserDataSaveReason.Import =>
                      MetadataChange.Playback | MetadataChange.ResumePosition | MetadataChange.UserRating,
                 _ => MetadataChange.None
             };
             if (change == MetadataChange.None) return;
             if (e.SaveReason == UserDataSaveReason.Import)
             {
                 runtime.RequestMetadataReevaluation(MetadataTargets(e.Item, change));
                 return;
             }
             fence.Capturing();
             if (!events.Writer.TryWrite(new Captured(e.Item.Id, [e.UserId], null, false, clock.GetUtcNow(), true,
                  MetadataTargets(e.Item, change)))) { fence.Captured(); runtime.MarkCollectorFailed(); }
        }
        catch (Exception) { runtime.MarkCollectorFailed(); }
    }

    private void ItemUpdated(object? sender, ItemChangeEventArgs e)
    {
        const ItemUpdateType details = ItemUpdateType.MetadataEdit | ItemUpdateType.MetadataImport | ItemUpdateType.MetadataDownload;
        if ((e.UpdateReason & details) == 0 || e.Item is not (Movie or Series or Season or Episode)) return;
        runtime.RequestMetadataReevaluation(MetadataTargets(e.Item, MetadataChange.ItemDetails));
    }

    private void EpisodeStructureChanged(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is Episode episode)
            runtime.RequestMetadataReevaluation(MetadataTargets(episode, MetadataChange.EpisodeStructure));
    }

    internal static KeyValuePair<Guid, MetadataChange>[] MetadataTargets(BaseItem item, MetadataChange change)
    {
        var inherited = change & (MetadataChange.Playback | MetadataChange.ResumePosition | MetadataChange.EpisodeStructure);
        if (item is Episode && (change & MetadataChange.ItemDetails) != 0) inherited |= MetadataChange.EpisodeDetails;
        if (inherited == MetadataChange.None) return [new(item.Id, change)];
        return item switch
        {
            Episode episode => [new(item.Id, change), new(episode.SeasonId, inherited), new(episode.SeriesId, inherited)],
            Season season => [new(item.Id, change), new(season.SeriesId, inherited)],
            _ => [new(item.Id, change)]
        };
    }
}
