using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace AccountHub.Core.Seerr;

/// <summary>Native identities are authoritative. Import uncertainty is sticky across restarts and manual retries.</summary>
public sealed class SeerrLifecycle(SeerrStore store, ISeerrUpstream upstream, ISeerrDirectory directory, ISeerrEvents events, TimeProvider clock,
    ISeerrTemplateAuthority? templates = null)
{
    private readonly SemaphoreSlim worker = new(1, 1);
    public const long Admin = 2, ManageUsers = 8;
    public const long KnownMask = 1610612734; // pinned Seerr Permission enum; bit 29 is intentionally unknown
    private const long RetentionMilliseconds = 30L * 24 * 60 * 60 * 1000;
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    public Task<SeerrState> StatusAsync(CancellationToken ct = default) => store.ReadAsync(ct);
    public async Task<SeerrCapabilities> DiscoverAsync(CancellationToken ct = default)
    {
        var session = await upstream.OpenAsync(ct);
        return await store.UpdateAsync(s =>
        {
            var capabilities = session.Capabilities;
            // Read-only discovery proves equivalence only for this exact legacy
            // hash. Do not reset jobs, uncertainty, revisions, desired policy or audit.
            if (capabilities.Fingerprint.StartsWith("seerr-instance-v2:", StringComparison.Ordinal) && capabilities.LegacyFingerprint is { Length: > 0 } legacy)
            {
                for (var i = 0; i < s.Links.Count; i++)
                    if (s.Links[i].Fingerprint == legacy) s.Links[i] = s.Links[i] with { Fingerprint = capabilities.Fingerprint };
                for (var i = 0; i < s.Jobs.Count; i++)
                    if (s.Jobs[i].Fingerprint == legacy) s.Jobs[i] = s.Jobs[i] with { Fingerprint = capabilities.Fingerprint };
            }
            return s.Capabilities = capabilities;
        }, ct);
    }
    public static void Validate(SeerrDesired desired)
    {
        if (desired.Permissions < 0 || (desired.Permissions & ~KnownMask) != 0 || (desired.Permissions & Admin) != 0)
            throw new HubException("invalid_request", "Only known non-administrator permissions may be managed");
        if (desired.MovieQuota is null || desired.TvQuota is null) throw new HubException("invalid_request", "Seerr quotas are required");
        desired.MovieQuota.Validate(); desired.TvQuota.Validate();
    }
    private SeerrNativeUser RequireNative(Guid id)
    {
        var user = directory.Find(id) ?? throw new HubException("not_found", "Native account no longer exists");
        if (user.Administrator) throw new HubException("administrator_protected", "Native administrator is protected");
        if (user.Disabled) throw new HubException("native_user_disabled", "Disabled native accounts cannot be provisioned or synchronized");
        if (string.IsNullOrWhiteSpace(user.Username) || user.Username.Length > 256) throw new HubException("invalid_request", "A valid native username is required");
        return user;
    }
    private void RequireAdministrator(SeerrJob job)
    {
        // Deletion jobs follow committed native absence, including externally
        // deleted accounts. Their authority is the saved verified link, not a
        // perpetual browser session or the continued presence of the actor.
        if (job.Kind == "delete") return;
        var actor = job.ActorId is {} id ? directory.Find(id) : null;
        if (actor is null || actor.Disabled || !actor.Administrator)
            throw new HubException("seerr_actor_unauthorized", "The initiating administrator is missing, disabled or no longer an administrator; cancel and recreate this job with a current administrator");
    }
    public static void Verify(SeerrAccount account, Guid userId, int? expectedId = null, string? createdAt = null)
    {
        if (account.Id <= 1 || (account.Permissions & Admin) != 0) throw new HubException("administrator_protected", "Seerr owner or administrator is protected");
        if (!account.Jellyfin || account.NativeId != userId || expectedId.HasValue && account.Id != expectedId || string.IsNullOrEmpty(account.CreatedAt) || createdAt is not null && account.CreatedAt != createdAt)
            throw new HubException("seerr_identity_mismatch", "Immutable native identity evidence no longer matches");
    }
    public async Task<SeerrDesired?> ReadTemplateSourceAsync(Guid id, CancellationToken ct)
    {
        ISeerrSession session;
        try { session = await upstream.OpenAsync(ct); }
        catch (HubException ex) when (ex.Code == "seerr_not_configured") { return null; }
        var source = await session.FindNativeAsync(id, ct);
        if (source is null || source.Id <= 1) return null;
        if (!source.Jellyfin || source.NativeId != id || string.IsNullOrWhiteSpace(source.CreatedAt))
            throw new HubException("seerr_identity_mismatch", "Cannot verify this Jellyfin account in Seerr");
        var permissions = await session.ReadDesiredAsync(source.Id, ct);
        var current = await session.FindAsync(source.Id, ct);
        if (current is null || current.NativeId != id || !current.Jellyfin || current.CreatedAt != source.CreatedAt || current.Permissions != source.Permissions)
            throw new HubException("seerr_identity_mismatch", "The Seerr account changed during import");
        var result = permissions with { Permissions = permissions.Permissions & ~Admin };
        Validate(result);
        return result;
    }

    public async Task<object> ImportVerifiedLinksAsync(Guid actor, Guid? owner, CancellationToken ct)
    {
        var session = await upstream.OpenAsync(ct);
        var accounts = await session.ListAccountsAsync(ct);
        var candidates = accounts.Where(a => a.NativeId.HasValue && a.NativeId.Value != Guid.Empty)
            .GroupBy(a => a.NativeId!.Value).ToArray();
        return await store.UpdateAsync(state =>
        {
            if (directory.Find(actor) is not { Administrator: true, Disabled: false })
                throw new HubException("forbidden", "A current native administrator is required");
            var existing = state.Links.ToDictionary(link => link.UserId);
            var fingerprint = session.Capabilities.Fingerprint;
            var linkedIds = state.Links.Where(link => link.Fingerprint == fingerprint).Select(link => link.SeerrId).ToHashSet();
            var added = 0;
            var unchanged = 0;
            var skipped = 0;
            foreach (var group in candidates)
            {
                var id = group.Key;
                if (group.Count() != 1 || group.First() is not { Jellyfin: true, Id: > 1 } account ||
                    (account.Permissions & Admin) != 0 || string.IsNullOrWhiteSpace(account.CreatedAt) ||
                    id == owner || directory.Find(id) is not { Administrator: false, Disabled: false })
                { skipped++; continue; }
                if (existing.TryGetValue(id, out var link))
                {
                    if (link.Fingerprint == fingerprint && link.SeerrId == account.Id && link.CreatedAt == account.CreatedAt) unchanged++;
                    else skipped++;
                    continue;
                }
                if (linkedIds.Contains(account.Id)) { skipped++; continue; }
                try { Busy(state, id); }
                catch (HubException) { skipped++; continue; }
                if (state.Links.Count >= 10000) throw new HubException("seerr_queue_full", "Seerr link storage is at its configured bound", true);
                linkedIds.Add(account.Id);
                state.Links.Add(new(id, account.Id, fingerprint, account.CreatedAt, null));
                added++;
            }
            if (added > 0) state.Capabilities = session.Capabilities;
            return new { added, unchanged, skipped };
        }, ct);
    }
    public async Task<SeerrLink> LinkAsync(Guid id, int seerrId, CancellationToken ct)
    {
        RequireNative(id);
        var session = await upstream.OpenAsync(ct);
        var actual = await session.FindAsync(seerrId, ct) ?? throw new HubException("not_found", "Seerr account missing");
        Verify(actual, id, seerrId);
        // Also require the immutable-ID lookup to agree; ambiguous imports cannot be linked by name.
        var byNative = await session.FindNativeAsync(id, ct);
        if (byNative?.Id != seerrId) throw new HubException("seerr_identity_mismatch", "Native lookup does not agree");
        RequireNative(id);
        return await store.UpdateAsync(s =>
        {
            Busy(s, id);
            if (s.Links.Any(l => l.UserId != id && l.Fingerprint == session.Capabilities.Fingerprint && l.SeerrId == seerrId)) throw new HubException("seerr_link_conflict", "Account already linked");
            var old = s.Links.SingleOrDefault(l => l.UserId == id);
            if (old is not null && (old.SeerrId != seerrId || old.Fingerprint != session.Capabilities.Fingerprint)) throw new HubException("seerr_link_conflict", "Unlink the old connection explicitly first");
            var link = new SeerrLink(id, seerrId, session.Capabilities.Fingerprint, actual.CreatedAt, old?.Desired, (old?.Revision ?? 0) + 1);
            s.Links.RemoveAll(l => l.UserId == id); s.Links.Add(link); s.Capabilities = session.Capabilities; return link;
        }, ct);
    }
    public Task<bool> UnlinkAsync(Guid id, CancellationToken ct) => store.UpdateAsync(s => { Busy(s, id); return s.Links.RemoveAll(l => l.UserId == id) != 0; }, ct);
    private static void Busy(SeerrState state, Guid id)
    {
        if (state.Jobs.Any(j => j.UserId == id && j.Active)) throw new HubException("seerr_job_active", "Wait for or resolve the active job");
        // A new command or unlink/relink must not bypass an older effect's fence.
        // Retry of the original job can reconcile it without sending it again.
        if (state.Jobs.Any(j => j.UserId == id && HasUnresolvedEffect(j)))
            throw new HubException("seerr_effect_uncertain", "An earlier attempted effect remains unresolved. Review Seerr and reconcile the original job before replacing or unlinking it.");
    }
    private static bool HasUnresolvedEffect(SeerrJob job) =>
        job.State != "completed" && (job.ImportAttempted || job.DeleteAttempted || job.PolicyAttempted);
    private static void Capacity(SeerrState state)
    {
        if (state.Jobs.Count >= 10000 || state.Jobs.Count(j => j.Active) >= 1000 || state.Links.Count >= 10000) throw new HubException("seerr_queue_full", "Seerr durable storage is at its configured bound", true);
    }
    public Task<SeerrJob> EnqueueAsync(Guid commandId, Guid actor, Guid id, SeerrDesired? desired, bool provision, CancellationToken ct, Guid? templateId = null)
    {
        if (commandId == Guid.Empty || actor == Guid.Empty || id == Guid.Empty)
            throw new HubException("invalid_request", "Valid command, actor and account identities are required");
        if (templateId == Guid.Empty || templateId.HasValue && desired is null)
            throw new HubException("invalid_request", "A template job requires explicit Seerr settings");
        RequireNative(id); if (desired is not null) Validate(desired);
        return store.UpdateAsync(s =>
        {
            var existing = s.Jobs.SingleOrDefault(j => j.Id == commandId);
            if (existing is not null)
            {
                var sameIntent = existing.UsesLinkedDesired switch
                {
                    true => desired is null,
                    false => desired is not null && existing.Desired == desired,
                    _ => existing.Desired is null && desired is null
                };
                if (existing.ActorId != actor || existing.UserId != id || existing.TemplateId != templateId || existing.Kind != (provision ? "provision" : "reconcile") || !sameIntent)
                    throw new HubException("command_conflict", "Job command identity or payload differs");
                return existing;
            }
            Busy(s, id); Capacity(s);
            var link = s.Links.SingleOrDefault(l => l.UserId == id);
            if (!provision && link is null) throw new HubException("seerr_not_linked", "Explicitly verify a native link first");
            var fingerprint = link?.Fingerprint ?? s.Capabilities?.Fingerprint ?? throw new HubException("seerr_discovery_required", "Discover the connection before provisioning");
            var job = new SeerrJob { Id = commandId, ActorId = actor, UserId = id, Kind = provision ? "provision" : "reconcile", Fingerprint = fingerprint, SeerrId = link?.SeerrId, AccountCreatedAt = link?.CreatedAt, Desired = desired ?? link?.Desired, TemplateId = templateId, UsesLinkedDesired = desired is null, Due = Now, Updated = Now };
            s.Jobs.Add(job); return job;
        }, ct);
    }
    /// <summary>Call and await BEFORE native deletion. Worker only proceeds after native absence, including crash/external deletion recovery.</summary>
    public Task<SeerrJob?> PrepareDeletionAsync(Guid commandId, Guid? actor, Guid id, CancellationToken ct = default) => store.UpdateAsync(s =>
    {
        if (commandId == Guid.Empty || id == Guid.Empty || actor == Guid.Empty)
            throw new HubException("invalid_request", "Valid command and account identities are required");
        var replay = s.Jobs.SingleOrDefault(j => j.Id == commandId);
        if (replay is not null)
        {
            if (replay.Kind != "delete" || replay.UserId != id || replay.ActorId != actor)
                throw new HubException("command_conflict", "Job command identity or payload differs");
            return replay;
        }
        var native = directory.Find(id); if (native?.Administrator == true) throw new HubException("administrator_protected", "Native administrator is protected");
        var link = s.Links.SingleOrDefault(l => l.UserId == id); if (link is null) return null;
        Busy(s, id); Capacity(s);
        var job = new SeerrJob { Id = commandId, ActorId = actor, UserId = id, Kind = "delete", Fingerprint = link.Fingerprint, SeerrId = link.SeerrId, AccountCreatedAt = link.CreatedAt, State = "awaiting_native_delete", Due = Now, Updated = Now };
        s.Jobs.Add(job); return job;
    }, ct);
    public Task<SeerrJob> RetryAsync(Guid jobId, CancellationToken ct) => store.UpdateAsync(s =>
    {
        var job = s.Jobs.SingleOrDefault(j => j.Id == jobId) ?? throw new HubException("not_found", "Job missing");
        if (job.Active || job.State == "completed") return job;
        if (s.Jobs.Any(j => j.Id != job.Id && j.UserId == job.UserId && (j.Active || j.State != "completed" && (j.ImportAttempted || j.DeleteAttempted || j.PolicyAttempted))))
            throw new HubException("seerr_job_active", "Resolve the other job for this account first");
        FreezeLegacyAudit(s, job);
        // Never clear import/delete attempt fences, target identity or connection snapshot, even with new fresh proof.
        job.State = job.Kind == "delete" ? "awaiting_native_delete" : "pending"; job.Attempts = 0; job.Due = Now; job.Updated = Now; job.Error = null; return job;
    }, ct);
    public Task<SeerrJob> CancelAsync(Guid jobId, CancellationToken ct) => store.UpdateAsync(s =>
    {
        var job = s.Jobs.SingleOrDefault(j => j.Id == jobId) ?? throw new HubException("not_found", "Job missing");
        if (job.State == "running") throw new HubException("seerr_job_active", "Cannot cancel an in-flight effect");
        if (job.State == "completed") throw new HubException("command_conflict", "Completed effects cannot be undone");
        if (job.State == "cancelled") return job;
        FreezeLegacyAudit(s, job);
        job.State = "cancelled"; job.Updated = Now; QueueAudit(s, job); return job;
    }, ct);
    public async Task<object> DriftAsync(Guid id, CancellationToken ct)
    {
        var state = await store.ReadAsync(ct); var link = state.Links.SingleOrDefault(l => l.UserId == id);
        if (link is null) return new { linked = false };
        var session = await upstream.OpenAsync(ct); CheckConnection(link.Fingerprint, session);
        var account = await session.FindAsync(link.SeerrId, ct) ?? throw new HubException("seerr_account_missing", "Linked account is missing");
        Verify(account, id, link.SeerrId, link.CreatedAt);
        var actual = await session.ReadDesiredAsync(link.SeerrId, ct);
        return new { linked = true, link, actual, drift = link.Desired is not null && link.Desired != actual };
    }
    private static void CheckConnection(string fingerprint, ISeerrSession session)
    {
        if (fingerprint != session.Capabilities.Fingerprint) throw new HubException("seerr_connection_changed", "Instance identity is not equivalent. For a published URL-bound link, restore the original endpoint and run connection discovery before moving it. Otherwise cancel and recreate unattempted work with verified linking; never replace an uncertain effect");
    }
    public async Task<JsonElement> RequestsAsync(Guid id, int skip, int limit, CancellationToken ct)
    {
        if (skip < 0 || limit is < 1 or > 100) throw new HubException("invalid_request", "Invalid pagination");
        var state = await store.ReadAsync(ct); var link = state.Links.SingleOrDefault(l => l.UserId == id) ?? throw new HubException("seerr_not_linked", "No verified link");
        var session = await upstream.OpenAsync(ct); CheckConnection(link.Fingerprint, session);
        Verify(await session.FindAsync(link.SeerrId, ct) ?? throw new HubException("not_found", "Account missing"), id, link.SeerrId, link.CreatedAt);
        return await session.RequestsAsync(link.SeerrId, skip, limit, ct);
    }
    public async Task TickAsync(CancellationToken ct = default)
    {
        if (!await worker.WaitAsync(0, ct)) return;
        try
        {
            // Bounded inventory scans use only saved immutable links, never discover/guess identities on install.
            var state = await store.ReadAsync(ct);
            if (state.Jobs.Any(j => j.AuditPending))
                state = await store.UpdateAsync(s => { foreach (var j in s.Jobs) FreezeLegacyAudit(s, j); return s; }, ct);
            var excluded = state.Jobs.Where(j => j.Active || j.Kind == "delete" || HasUnresolvedEffect(j)).Select(j => j.UserId).ToHashSet();
            var enqueued = false;
            foreach (var link in state.Links.Where(l => !excluded.Contains(l.UserId) && directory.Find(l.UserId) is null).Take(50))
            {
                try { enqueued |= await PrepareDeletionAsync(Guid.NewGuid(), null, link.UserId, ct) is not null; }
                catch (HubException ex) when (ex.Code is "seerr_job_active" or "seerr_effect_uncertain") { }
                catch (HubException ex) when (ex.Code == "seerr_queue_full") { break; }
            }
            if (enqueued) state = await store.ReadAsync(ct);
            for (var count = 0; count < 10; count++)
            {
                var due = state.Jobs.FirstOrDefault(IsDue);
                if (due is null) break;
                var job = await store.UpdateAsync(s =>
                {
                    var j = s.Jobs.FirstOrDefault(j => j.Id == due.Id && IsDue(j));
                    if (j is not null) { j.State = "running"; j.Attempts++; j.Updated = Now; j.Due = Now + 120000; }
                    return j;
                }, ct);
                if (job is not null)
                {
                    try { await ExecuteAsync(job, ct); await FinishAsync(job.Id, "completed", null, ct); }
                    catch (HubException ex) { await FinishAsync(job.Id, "blocked", ex.Code, CancellationToken.None); }
                    catch (Exception) { await FinishAsync(job.Id, job.Attempts >= 8 ? "failed" : "pending", "seerr_unavailable", CancellationToken.None); }
                }
                state = await store.ReadAsync(ct);
            }
            foreach (var entry in state.AuditOutbox.Take(50))
            {
                await events.PublishAsync(entry.Event, ct);
                // Acknowledge only this immutable snapshot, never the current mutable job state.
                await store.UpdateAsync(s => s.AuditOutbox.RemoveAll(e => e.Event.EventId == entry.Event.EventId), ct);
            }
            if (RetentionDeadline(state) <= Now)
                await store.UpdateAsync(s =>
                {
                    var audited = s.AuditOutbox.Select(e => e.JobId).ToHashSet();
                    return s.Jobs.RemoveAll(j => j.State == "completed" && !j.AuditPending && !audited.Contains(j.Id) && j.Updated <= Now - RetentionMilliseconds);
                }, ct);
        }
        finally { worker.Release(); }
    }
    private static long RunnableAt(SeerrJob job) => job.State == "running" ? Math.Max(job.Due, job.Updated + 120000) : job.Due;
    private bool IsDue(SeerrJob job) => job.Active && RunnableAt(job) <= Now && (job.Kind != "delete" || directory.Find(job.UserId) is null);
    private static long RetentionDeadline(SeerrState state)
    {
        var unacknowledged = state.AuditOutbox.Select(e => e.JobId).ToHashSet();
        return state.Jobs.Where(j => j.State == "completed" && !j.AuditPending && !unacknowledged.Contains(j.Id))
            .Select(j => j.Updated + RetentionMilliseconds).DefaultIfEmpty(long.MaxValue).Min();
    }

    public async Task WaitForWorkAsync(CancellationToken ct)
    {
        // Clear prior commits before reading, so any later commit can wake us.
        store.ConsumeChange(ct);
        var state = await store.ReadAsync(ct);
        var now = Now;
        var next = RetentionDeadline(state);
        if (state.AuditOutbox.Count > 0 || state.Jobs.Any(j => j.AuditPending)) next = now;
        foreach (var job in state.Jobs.Where(j => j.Active))
        {
            var due = RunnableAt(job);
            if (job.Kind == "delete" && due <= now && directory.Find(job.UserId) is not null) continue;
            next = Math.Min(next, due);
        }
        // Native accounts can disappear outside Hub. Check saved links (and
        // pending native deletions) on the existing cadence, never an empty store.
        if (state.Links.Count > 0 || state.Jobs.Any(j => j.Kind == "delete" && j.Active))
            next = Math.Min(next, now + 15000);
        if (next <= now) await Task.Delay(TimeSpan.FromSeconds(1), clock, ct);
        else await store.WaitForChangeAsync(next == long.MaxValue ? Timeout.InfiniteTimeSpan :
            TimeSpan.FromMilliseconds(Math.Min(next - now, int.MaxValue)), ct);
    }
    private Task<bool> FinishAsync(Guid id, string state, string? error, CancellationToken ct) => store.UpdateAsync(s =>
    {
        var j = s.Jobs.Single(j => j.Id == id); FreezeLegacyAudit(s, j); j.State = state; j.Error = error; j.Updated = Now;
        j.Due = Now + Math.Min(3600000, 15000L * (1L << Math.Min(j.Attempts, 8))); if (state is "completed" or "blocked" or "failed") QueueAudit(s, j); return true;
    }, ct);
    private static void QueueAudit(SeerrState state, SeerrJob job, Guid? eventId = null)
    {
        state.AuditOutbox.Add(new(job.Id, new(eventId ?? Guid.NewGuid(), job.ActorId, "seerr." + job.Kind + "." + job.State, job.State, job.Error, job.Updated)));
        job.AuditPending = false;
    }
    private static void FreezeLegacyAudit(SeerrState state, SeerrJob job)
    {
        if (!job.AuditPending) return;
        // Preserve the pre-outbox ID if delivery already committed before an upgrade/crash.
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{job.Id:N}:{job.State}:{job.Attempts}:{job.Updated}:{job.Error}")).AsSpan(0, 16));
        if (!state.AuditOutbox.Any(e => e.Event.EventId == id)) QueueAudit(state, job, id);
        job.AuditPending = false;
    }
    private async Task ExecuteAsync(SeerrJob job, CancellationToken ct)
    {
        RequireAdministrator(job);
        if (job.Kind != "delete") RequireNative(job.UserId);
        else if (directory.Find(job.UserId) is not null) throw new HubException("native_user_still_exists", "Native account must be absent");
        async Task<bool> MatchesTemplate() => job.TemplateId is null || job.Desired is not null && templates is not null &&
            await templates.MatchesAsync(job.TemplateId.Value, job.UserId, job.Desired, ct);
        HubException TemplateChanged() => new("seerr_template_changed", "The member's access template or its Seerr settings changed.");
        var matchesTemplate = await MatchesTemplate();
        if (!matchesTemplate && !job.ImportAttempted && !job.PolicyAttempted) throw TemplateChanged();
        var session = await upstream.OpenAsync(ct); CheckConnection(job.Fingerprint, session);
        var actual = job.SeerrId.HasValue ? await session.FindAsync(job.SeerrId.Value, ct) : await session.FindNativeAsync(job.UserId, ct);
        if (job.Kind == "delete")
        {
            if (actual is not null)
            {
                Verify(actual, job.UserId, job.SeerrId, job.AccountCreatedAt);
                if (directory.Find(job.UserId) is not null) throw new HubException("native_user_still_exists", "Native account reappeared");
                if (job.DeleteAttempted) throw new HubException("seerr_delete_uncertain", "Deletion was attempted; inspect Seerr without resending. Retry only reconciles absence");
                await store.UpdateAsync(s => { s.Jobs.Single(j => j.Id == job.Id).DeleteAttempted = true; return true; }, ct);
                await session.DeleteAsync(actual.Id, job.UserId, job.AccountCreatedAt!, ct);
                if (await session.FindAsync(actual.Id, ct) is not null) throw new IOException("Delete not confirmed");
            }
            await store.UpdateAsync(s => { s.Links.RemoveAll(l => l.UserId == job.UserId && l.Fingerprint == job.Fingerprint && l.SeerrId == job.SeerrId); return true; }, ct); return;
        }
        if (actual is null)
        {
            if (job.Kind != "provision" || job.SeerrId.HasValue) throw new HubException("seerr_account_missing", "Saved account missing; no automatic replacement");
            if (job.ImportAttempted) throw new HubException("seerr_create_uncertain", "Import was attempted; inspect upstream before explicit verified linking");
            if (!await MatchesTemplate()) throw TemplateChanged();
            if ((session.Capabilities.DefaultPermissions & Admin) != 0) throw new HubException("seerr_unsafe_defaults", "Seerr defaults would create an administrator; change defaults in Seerr explicitly first");
            RequireNative(job.UserId);
            RequireAdministrator(job);
            await store.UpdateAsync(s => { s.Jobs.Single(j => j.Id == job.Id).ImportAttempted = true; return true; }, ct);
            RequireAdministrator(job);
            await session.ImportAsync(job.UserId, ct);
            actual = await session.FindNativeAsync(job.UserId, ct) ?? throw new HubException("seerr_create_uncertain", "Import did not prove a unique native account");
        }
        Verify(actual, job.UserId, job.SeerrId, job.AccountCreatedAt); RequireNative(job.UserId);
        // Persist proven identity before policy writes, so every restart uses the original ID and creation timestamp.
        await store.UpdateAsync(s =>
        {
            var j = s.Jobs.Single(j => j.Id == job.Id); j.SeerrId = actual.Id; j.AccountCreatedAt = actual.CreatedAt;
            var old = s.Links.SingleOrDefault(l => l.UserId == job.UserId);
            if (old is not null && (old.SeerrId != actual.Id || old.Fingerprint != job.Fingerprint)) throw new HubException("seerr_link_conflict", "Link changed");
            s.Links.RemoveAll(l => l.UserId == job.UserId); s.Links.Add(new(job.UserId, actual.Id, job.Fingerprint, actual.CreatedAt, matchesTemplate ? job.Desired ?? old?.Desired : old?.Desired, (old?.Revision ?? 0) + 1)); return true;
        }, ct);
        if (job.Desired is not null)
        {
            var current = await session.ReadDesiredAsync(actual.Id, ct);
            if (current == job.Desired) return;
            if (job.PolicyAttempted) throw new HubException("seerr_policy_uncertain", "Review the saved permissions and quotas in Seerr before reconciling this job. The update will not be sent again.");
            if (!await MatchesTemplate())
            {
                if (job.ImportAttempted) return; // Verified the claimed import; the old policy was never sent.
                throw TemplateChanged();
            }
            if ((actual.Permissions & ManageUsers) != 0 && (current.MovieQuota != job.Desired.MovieQuota || current.TvQuota != job.Desired.TvQuota))
                throw new HubException("seerr_quota_privilege_bypass", "Remove Manage users explicitly before changing quotas");
            RequireNative(job.UserId); RequireAdministrator(job);
            await store.UpdateAsync(s => { s.Jobs.Single(j => j.Id == job.Id).PolicyAttempted = true; return true; }, ct);
            RequireNative(job.UserId); RequireAdministrator(job);
            await session.ApplyAsync(actual.Id, job.UserId, actual.CreatedAt, job.Desired, ct);
            if (await session.ReadDesiredAsync(actual.Id, ct) != job.Desired) throw new HubException("seerr_policy_not_applied", "Upstream did not apply desired permissions/quotas; review bypass privileges");
        }
    }
}
