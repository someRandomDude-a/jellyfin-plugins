using System.Text.Json;
using AccountHub.Api;
using AccountHub.Api.Contracts;
using AccountHub.Core;
using AccountHub.Core.Seerr;
using MediaBrowser.Model.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AccountHub.Groups;

public interface IGroupPolicyNative
{
    UserPolicy Read(Guid userId);
    Task WriteManagedAsync(Guid actor, Guid userId, JsonElement patch, CancellationToken ct);
}
public sealed record PolicyTarget(Guid UserId, long Revision, long GroupRevision = 0);
public sealed record PolicyOutcome(Guid UserId, string Status, Guid? SnapshotId = null);
public sealed record PolicyMembersPage(int Total, PolicyAssignment[] Items, TemplateUpdate[] Updates);
public sealed record PolicyView(Guid UserId, long Revision, Guid? GroupId, long GroupRevision, bool Administrator,
    JsonElement Current, JsonElement Desired, string[] ChangedFields, JsonElement Overrides, string Status = "ready");

public sealed class GroupPolicyService(HubPaths paths, IGroupPolicyNative native, HubStore audit, TimeProvider clock,
    InvitationOwnerService? owners = null, SeerrLifecycle? seerr = null)
{
    private const int UpdateLimit = 10000;
    private readonly SemaphoreSlim lease = new(1, 1);
    internal SemaphoreSlim TemplateChanged { get; } = new(0, 1);
    private void SignalTemplateChanged()
    {
        try { TemplateChanged.Release(); }
        catch (SemaphoreFullException) { }
    }
    public GroupPolicyDbContext Open() => new(new DbContextOptionsBuilder<GroupPolicyDbContext>()
        .UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = paths.Database, Pooling = false, DefaultTimeout = 10, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite }.ToString(), o => o.MigrationsHistoryTable("__HubGroupPolicyHistory"))
        .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)).Options);
    public Task EnsureReadyAsync(CancellationToken ct = default) => Locked(_ => Task.FromResult(true), ct);
    private async Task<T> Locked<T>(Func<GroupPolicyDbContext, Task<T>> action, CancellationToken ct)
    {
        await lease.WaitAsync(ct);
        try { await using var db = Open(); await GroupPolicyStorage.EnsureAsync(db, audit, ct); return await action(db); }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or DbUpdateException or IOException or System.Security.Cryptography.CryptographicException) { throw GroupPolicyStorage.Recovery(); }
        finally { lease.Release(); }
    }
    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);
    private static JsonElement Project(UserPolicy value) => JsonSerializer.SerializeToElement(ManagedPolicy.ProjectTemplate(value));
    private static void Validate(JsonElement fields)
    {
        _ = ManagedPolicy.Apply(new UserPolicy(), fields);
        if (fields.EnumerateObject().Any(field => field.Name != ManagedPolicy.VersionField && !ManagedPolicy.TemplateFields.Contains(field.Name, StringComparer.Ordinal)))
            throw new HubException("rejected", "Per-person settings are not invitation template fields");
    }
    private static void Revision(long actual, long expected)
    { if (actual != expected) throw new HubException("revision_changed", "Refresh policy intent before applying"); }
    private static void Targets(PolicyTarget[] targets)
    {
        if (targets.Length is < 1 or > 100 || targets.Any(x => x is null || x.UserId == Guid.Empty || x.Revision < 0) || targets.Select(x => x.UserId).Distinct().Count() != targets.Length)
            throw new HubException("invalid_request", "Select 1–100 distinct users");
    }
    public Task<object> GroupsAsync(int skip, int limit, CancellationToken ct = default) => Locked<object>(async db =>
    {
        if (skip < 0 || limit is < 1 or > 100) throw new HubException("invalid_request", "Invalid pagination");
        var items = await db.Groups.AsNoTracking().OrderBy(x => x.NameKey).Skip(skip).Take(limit).ToArrayAsync(ct);
        foreach (var item in items) GroupPolicyStorage.Validate(item);
        var ids = items.Select(item => item.Id).ToArray();
        var updates = await db.TemplateUpdates.Where(update => ids.Contains(update.GroupId)).GroupBy(update => new { update.GroupId, update.State })
            .Select(group => new { group.Key.GroupId, group.Key.State, Count = group.Count() }).ToArrayAsync(ct);
        return new { total = await db.Groups.CountAsync(ct), items = items.Select(GroupView).ToArray(), updates };
    }, ct);
    internal static object GroupView(PolicyGroup group)
    {
        var settings = GroupPolicyStorage.Settings(group);
        return new { group.Id, group.Name, group.Description, group.PolicyJson, group.IsSystem, group.Revision,
            settings = new { settings.Version, settings.AllowInvitationCreation, settings.Seerr } };
    }
    public Task<PolicyGroup> GroupAsync(Guid id, CancellationToken ct = default) => Locked(async db =>
    {
        var group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(group => group.Id == id, ct) ?? throw new HubException("not_found", "Group no longer exists");
        GroupPolicyStorage.Validate(group); return group;
    }, ct);
    public Task<object> CatalogAsync(CancellationToken ct = default) => Locked<object>(async db =>
    {
        var items = await db.Groups.AsNoTracking().OrderBy(group => group.NameKey).Take(UpdateLimit + 1).ToArrayAsync(ct);
        if (items.Length > UpdateLimit) throw new HubException("template_capacity", "Too many access templates to list");
        foreach (var item in items) GroupPolicyStorage.Validate(item);
        return new { items = items.Select(item => new { item.Id, item.Name, item.IsSystem, item.Revision, GroupPolicyStorage.Settings(item).AllowInvitationCreation }).ToArray() };
    }, ct);

    internal Task<T> ClaimInvitationOwnerAsync<T>(Guid id, Func<Task<T>> claim, CancellationToken ct) => Locked(async db =>
    {
        var assignment = await db.Assignments.FindAsync([id], ct);
        if (assignment is not null) GroupPolicyStorage.Validate(assignment);
        // Claiming is permanent. Clear old membership without touching any native permission.
        if (assignment?.GroupId is not null)
            throw new HubException("administrator_protected", "Remove the existing access template assignment before claiming invitation ownership.");
        return await claim();
    }, ct);
    internal Task<T> WithInvitationTemplatesAsync<T>(Guid actor, Guid? template, Func<bool, PolicyGroup?, Task<T>> issue, CancellationToken ct)
        => Locked(async db =>
        {
            var membership = await db.Assignments.FindAsync([actor], ct);
            if (membership is not null) GroupPolicyStorage.Validate(membership);
            var group = await FindGroup(template);
            var creator = membership?.GroupId == template ? group : await FindGroup(membership?.GroupId);
            var owner = owners is null ? null : await owners.ReadAsync(ct);
            return await issue(owner != actor && creator is not null && GroupPolicyStorage.Settings(creator).AllowInvitationCreation, group);

            async Task<PolicyGroup?> FindGroup(Guid? id)
            {
                if (id is null) return null;
                var found = await db.Groups.FindAsync([id], ct) ?? throw new HubException("not_found", "Access template no longer exists");
                GroupPolicyStorage.Validate(found);
                return found;
            }
        }, ct);
    internal Task<T> WithExistingTemplatesAsync<T>(IEnumerable<Guid> ids, Func<Task<T>> save, CancellationToken ct)
        => Locked(async db =>
        {
            foreach (var id in ids.Distinct())
            {
                var group = await db.Groups.FindAsync([id], ct) ?? throw new HubException("not_found", "Access template no longer exists");
                GroupPolicyStorage.Validate(group);
            }
            return await save();
        }, ct);
    internal Task<bool> MatchesSeerrTemplateAsync(Guid templateId, Guid userId, SeerrDesired desired, CancellationToken ct)
        => Locked(async db =>
        {
            var assignment = await db.Assignments.FindAsync([userId], ct);
            if (assignment is null) return false;
            GroupPolicyStorage.Validate(assignment);
            if (assignment.GroupId != templateId || owners is not null && await owners.ReadAsync(ct) == userId) return false;
            var group = await db.Groups.FindAsync([templateId], ct) ?? throw GroupPolicyStorage.Recovery();
            GroupPolicyStorage.Validate(group);
            return GroupPolicyStorage.Settings(group).Seerr == desired;
        }, ct);
    public Task<PolicyMembersPage> MembersAsync(Guid? groupId, int skip, int limit, CancellationToken ct = default) => Locked(async db =>
    {
        if (skip < 0 || limit is < 1 or > 100) throw new HubException("invalid_request", "Invalid pagination");
        var query = db.Assignments.AsNoTracking().Where(x => x.GroupId == groupId);
        var items = await query.OrderBy(x => x.UserId).Skip(skip).Take(limit).ToArrayAsync(ct);
        foreach (var item in items) GroupPolicyStorage.Validate(item);
        var ids = items.Select(item => item.UserId).ToArray();
        var updates = groupId is null ? [] : await db.TemplateUpdates.AsNoTracking().Where(update => update.GroupId == groupId && ids.Contains(update.UserId))
            .OrderByDescending(update => update.GroupRevision).ToArrayAsync(ct);
        return new PolicyMembersPage(await query.CountAsync(ct), items, updates);
    }, ct);
    public Task<object> MembershipsAsync(Guid[] userIds, CancellationToken ct = default) => Locked<object>(async db =>
    {
        if (userIds.Length is < 1 or > 100 || userIds.Any(id => id == Guid.Empty) || userIds.Distinct().Count() != userIds.Length)
            throw new HubException("invalid_request", "Select 1–100 distinct users");
        var assignments = await db.Assignments.AsNoTracking().Where(a => userIds.Contains(a.UserId)).ToArrayAsync(ct);
        foreach (var assignment in assignments) GroupPolicyStorage.Validate(assignment);
        var ids = assignments.Where(a => a.GroupId != null).Select(a => a.GroupId!.Value).Distinct().ToArray();
        var groups = await db.Groups.AsNoTracking().Where(g => ids.Contains(g.Id)).ToArrayAsync(ct);
        foreach (var group in groups) GroupPolicyStorage.Validate(group);
        if (groups.Length != ids.Length) throw GroupPolicyStorage.Recovery();
        return new { items = userIds.Select(userId => { var assignment = assignments.SingleOrDefault(a => a.UserId == userId); var group = groups.SingleOrDefault(g => g.Id == assignment?.GroupId); return new { userId, groupId = group?.Id, groupName = group?.Name, revision = assignment?.Revision ?? 0 }; }).ToArray() };
    }, ct);
    public Task<PolicyGroup> SaveGroupAsync(Guid id, long revision, string name, string description, JsonElement fields, CancellationToken ct = default)
        => SaveGroupAsync(id, revision, name, description, fields, null, null, ct);

    public async Task<PolicyGroup> SaveGroupAsync(Guid id, long revision, string name, string description, JsonElement fields,
        AccessTemplateSettings? settings, Guid? actor, CancellationToken ct)
    {
        Validate(fields);
        if (settings is not null) GroupPolicyStorage.Validate(settings);
        name = name.Trim(); description = description.Trim();
        if (id == Guid.Empty || name.Length is < 1 or > 100 || description.Length > 1000 || name.Any(char.IsControl)) throw new HubException("invalid_request", "Invalid access template");
        var saved = await Locked(async db =>
        {
            if (actor is { } initiator && native.Read(initiator) is not { IsAdministrator: true, IsDisabled: false })
                throw new HubException("forbidden", "Current native administrator required");
            var group = await db.Groups.FindAsync([id], ct);
            if (group is not null) GroupPolicyStorage.Validate(group);
            Revision(group?.Revision ?? 0, revision);
            var key = name.ToUpperInvariant();
            if (await db.Groups.AnyAsync(x => x.NameKey == key && x.Id != id, ct)) throw new HubException("rejected", "Access template name already exists");
            var policyJson = ManagedPolicy.Persist(fields).GetRawText();
            var queued = 0;
            if (group is null)
            {
                if (await db.Groups.CountAsync(ct) >= UpdateLimit) throw new HubException("template_capacity", "Access template limit reached");
                group = new PolicyGroup { Id = id };
                db.Groups.Add(group);
            }
            else
            {
                if (group.IsSystem) throw new HubException("rejected", "System access template is protected");
                if (await db.TemplateUpdates.AnyAsync(update => update.GroupId == id && (update.State == "pending" || update.State == "seerr" || update.State == "seerr_dispatching"), ct))
                    throw new HubException("template_update_active", "Wait for the current member updates before changing this template.");
                group.Revision++;
                var previous = GroupPolicyStorage.Settings(group);
                var oldFields = Json(group.PolicyJson);
                var updateJellyfin = ManagedPolicy.TemplateFields.Any(field =>
                    oldFields.TryGetProperty(field, out var before) != fields.TryGetProperty(field, out var after) ||
                    before.ValueKind != JsonValueKind.Undefined && before.GetRawText() != after.GetRawText());
                var syncSeerr = settings?.Seerr is not null && settings.Seerr != previous.Seerr;
                if (actor is { } author && (updateJellyfin || syncSeerr))
                {
                    var owner = owners is null ? null : await owners.ReadAsync(ct);
                    var members = await db.Assignments.Where(assignment => assignment.GroupId == id && assignment.UserId != owner)
                        .OrderBy(assignment => assignment.UserId).Take(UpdateLimit + 1).ToArrayAsync(ct);
                    var outstanding = await db.TemplateUpdates.CountAsync(ct);
                    if (members.Length + outstanding > UpdateLimit)
                        throw new HubException("template_update_capacity", "The member update queue is full. Review blocked updates before editing this template.");
                    foreach (var member in members)
                    {
                        GroupPolicyStorage.Validate(member);
                        db.TemplateUpdates.Add(new TemplateUpdate { Id = Guid.NewGuid(), GroupId = id, GroupRevision = group.Revision,
                            UserId = member.UserId, AssignmentRevision = member.Revision, ActorId = author,
                            ApplyJellyfin = updateJellyfin, SyncSeerr = syncSeerr, State = updateJellyfin ? "pending" : "seerr" });
                    }
                    queued = members.Length;
                }
            }
            group.Name = name; group.NameKey = key; group.Description = description; group.PolicyJson = policyJson;
            if (settings is not null)
            {
                var previous = GroupPolicyStorage.Settings(group);
                group.SettingsJson = JsonSerializer.Serialize(settings with { SeerrAuthorizedBy = settings.Seerr is null ? null
                    : settings.Seerr == previous.Seerr ? previous.SeerrAuthorizedBy : actor });
            }
            await db.SaveChangesAsync(ct);
            return (group, queued);
        }, ct);
        if (saved.queued != 0) SignalTemplateChanged();
        return saved.group;
    }
    public Task<bool> DeleteGroupAsync(Guid id, long revision, CancellationToken ct = default) => Locked(async db =>
    {
        var group = await db.Groups.FindAsync([id], ct) ?? throw new HubException("invalid_request", "Unknown group");
        GroupPolicyStorage.Validate(group);
        Revision(group.Revision, revision);
        if (group.IsSystem || await db.Assignments.AnyAsync(x => x.GroupId == id, ct)) throw new HubException("rejected", "System or assigned group cannot be deleted");
        if (await db.TemplateUpdates.AnyAsync(update => update.GroupId == id && update.State != "blocked", ct))
            throw new HubException("rejected", "Review recorded member updates before deleting this template.");
        if (await audit.InvitationUsesTemplateAsync(id, ct)) throw new HubException("rejected", "Change the invitation settings before deleting this template. Existing invitations still need their selected template.");
        db.Groups.Remove(group); await db.SaveChangesAsync(ct); return true;
    }, ct);
    private async Task<PolicyView> View(GroupPolicyDbContext db, Guid id, CancellationToken ct)
    {
        var current = native.Read(id);
        var assignment = await db.Assignments.FindAsync([id], ct);
        var group = assignment?.GroupId is Guid gid ? await db.Groups.FindAsync([gid], ct) : null;
        if (assignment is not null) GroupPolicyStorage.Validate(assignment);
        if (assignment?.GroupId is not null && group is null) throw GroupPolicyStorage.Recovery();
        if (group is not null) GroupPolicyStorage.Validate(group);
        // Baseline is captured at explicit enrollment so sparse group fields can later be reset safely.
        var unknownRating = false;
        var desired = current;
        foreach (var text in new[] { assignment?.BaseJson, group?.PolicyJson, assignment?.OverridesJson }.Where(text => text is not null))
        {
            var fields = Json(text!); desired = ManagedPolicy.Apply(desired, fields, allowLegacyRating: true);
            if (fields.TryGetProperty("MaxParentalRating", out _)) unknownRating = ManagedPolicy.UnknownRating(fields);
        }
        if (current.IsAdministrator) desired = current;
        var before = Project(current); var after = Project(desired);
        if (unknownRating && !current.IsAdministrator) { var node = System.Text.Json.Nodes.JsonNode.Parse(after.GetRawText())!.AsObject(); node.Remove("MaxParentalSubRating"); after = JsonSerializer.SerializeToElement(node); }
        return new(id, assignment?.Revision ?? 0, assignment?.GroupId, group?.Revision ?? 0, current.IsAdministrator,
            before, after, Changed(before, after), Json(assignment?.OverridesJson ?? "{}"), unknownRating && !current.IsAdministrator ? "rating_review_required" : "ready");
    }
    private static string[] Changed(JsonElement before, JsonElement after) => ManagedPolicy.TemplateFields.Where(name =>
        !before.TryGetProperty(name, out var previous) || !after.TryGetProperty(name, out var next) || previous.GetRawText() != next.GetRawText()).ToArray();
    public Task<PolicyView> DriftAsync(Guid id, CancellationToken ct = default) => Locked(db => View(db, id, ct), ct);
    internal Task<(int Scanned, int Checked, int Drifted)> ObserveDriftPageAsync(int skip, CancellationToken ct) => Locked(async db =>
    {
        // Keep the context/lease bounded to one page, with a single storage
        // integrity check rather than repeating it for every native user.
        var assignments = await db.Assignments.OrderBy(x => x.UserId).Skip(skip).Take(100).ToArrayAsync(ct);
        var checkedUsers = 0;
        var drifted = 0;
        foreach (var assignment in assignments)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var view = await View(db, assignment.UserId, ct);
                checkedUsers++;
                if (view.ChangedFields.Length > 0) drifted++;
            }
            catch (HubException ex) when (ex.Code == "not_found") { }
        }
        return (assignments.Length, checkedUsers, drifted);
    }, ct);
    public Task<PolicyView[]> PreviewAsync(PolicyTarget[] targets, CancellationToken ct = default, string mode = "apply") => Locked(async db =>
    {
        Targets(targets); if (mode is not ("apply" or "reset")) throw new HubException("invalid_request", "Invalid preview mode");
        var results = new List<PolicyView>();
        foreach (var target in targets)
        {
            try
            {
                var view = await View(db, target.UserId, ct);
                if (mode == "reset" && !view.Administrator)
                {
                    var assignment = await db.Assignments.FindAsync([target.UserId], ct);
                    if (assignment is not null) { var desired = Json(assignment.BaseJson); view = view with { Desired = desired, ChangedFields = Changed(view.Current, desired), Status = ManagedPolicy.UnknownRating(desired) ? "rating_review_required" : "ready" }; }
                }
                results.Add(view);
            }
            catch (HubException ex) when (ex.Code == "not_found")
            { results.Add(new(target.UserId, 0, null, 0, false, Json("{}"), Json("{}"), [], Json("{}"), "not_found")); }
        }
        return results.ToArray();
    }, ct);
    public Task<PolicyView> AssignAsync(Guid id, long revision, Guid? groupId, long groupRevision, JsonElement overrides, CancellationToken ct = default) => Locked(async db =>
    {
        Validate(overrides); var current = native.Read(id);
        if (owners is not null && await owners.ReadAsync(ct) == id) throw new HubException("administrator_protected", "The invitation owner cannot join an access template");
        var assignment = await db.Assignments.FindAsync([id], ct); if (assignment is not null) GroupPolicyStorage.Validate(assignment); Revision(assignment?.Revision ?? 0, revision);
        if (current.IsAdministrator && (groupId is not null || assignment?.GroupId is null))
            throw new HubException("administrator_protected", "Administrators cannot be enrolled in group reconciliation");
        if (groupId is Guid gid) { var group = await db.Groups.FindAsync([gid], ct) ?? throw new HubException("invalid_request", "Unknown group"); GroupPolicyStorage.Validate(group); Revision(group.Revision, groupRevision); }
        else Revision(0, groupRevision);
        if (assignment is null) { assignment = new PolicyAssignment { UserId = id, BaseJson = ManagedPolicy.Persist(Project(current)).GetRawText() }; db.Assignments.Add(assignment); }
        else assignment.Revision++;
        assignment.GroupId = groupId; assignment.OverridesJson = ManagedPolicy.Persist(overrides).GetRawText();
        await db.SaveChangesAsync(ct); return await View(db, id, ct);
    }, ct);
    public async Task<int> AssignTemplateAsync(Guid actor, Guid? groupId, long groupRevision, PolicyTarget[] targets, CancellationToken ct)
    {
        Targets(targets);
        var count = await Locked(async db =>
        {
            if (native.Read(actor) is not { IsAdministrator: true, IsDisabled: false })
                throw new HubException("forbidden", "Current native administrator required");
            var group = groupId is { } id ? await db.Groups.FindAsync([id], ct)
                ?? throw new HubException("invalid_request", "Unknown group") : null;
            if (group is not null) GroupPolicyStorage.Validate(group);
            Revision(group?.Revision ?? 0, groupRevision);
            var owner = owners is null ? null : await owners.ReadAsync(ct);
            var ids = targets.Select(target => target.UserId).ToArray();
            var assignments = await db.Assignments.Where(row => ids.Contains(row.UserId)).ToDictionaryAsync(row => row.UserId, ct);
            if (await db.TemplateUpdates.AnyAsync(update => ids.Contains(update.UserId) &&
                (update.State != "blocked" || update.Error == "seerr_handoff_needs_review" || update.Error == "native_update_uncertain"), ct))
                throw new HubException("template_update_active", "Wait for the current member updates before changing the template.");
            if (group is not null && await db.TemplateUpdates.CountAsync(ct) + targets.Length > UpdateLimit)
                throw new HubException("template_update_capacity", "The member update queue is full. Review blocked updates before assigning this template.");
            var syncSeerr = group is not null && GroupPolicyStorage.Settings(group).Seerr is not null;
            var changed = 0;
            foreach (var target in targets)
            {
                var current = native.Read(target.UserId);
                if (current.IsAdministrator || owner == target.UserId)
                    throw new HubException("administrator_protected", "The owner and administrators cannot join an access template");
                var assignment = assignments.GetValueOrDefault(target.UserId);
                if (assignment is not null) GroupPolicyStorage.Validate(assignment);
                Revision(assignment?.Revision ?? 0, target.Revision);
                if (assignment?.GroupId == groupId) continue;
                if (assignment is null)
                {
                    assignment = new PolicyAssignment { UserId = target.UserId, BaseJson = ManagedPolicy.Persist(Project(current)).GetRawText() };
                    db.Assignments.Add(assignment);
                }
                else assignment.Revision++;
                assignment.GroupId = groupId;
                if (group is not null)
                    db.TemplateUpdates.Add(new TemplateUpdate { Id = Guid.NewGuid(), GroupId = group.Id, GroupRevision = group.Revision,
                        UserId = target.UserId, AssignmentRevision = assignment.Revision, ActorId = actor,
                        ApplyJellyfin = true, SyncSeerr = syncSeerr, State = "pending" });
                changed++;
            }
            if (changed != 0) await db.SaveChangesAsync(ct);
            return changed;
        }, ct);
        if (count != 0 && groupId is not null) SignalTemplateChanged();
        return count;
    }

    public Task<object> SnapshotsAsync(Guid id, int skip, int limit, CancellationToken ct = default) => Locked<object>(async db =>
    {
        if (skip < 0 || limit is < 1 or > 100) throw new HubException("invalid_request", "Invalid pagination");
        var query = db.Snapshots.AsNoTracking().Where(x => x.UserId == id);
        var items = await query.OrderByDescending(x => x.CreatedAt).Skip(skip).Take(limit).ToArrayAsync(ct);
        foreach (var item in items) GroupPolicyStorage.Validate(item);
        return new { total = await query.CountAsync(ct), items };
    }, ct);
    public Task<PolicyOutcome[]> ApplyAsync(Guid actor, Guid commandId, PolicyTarget[] targets, string mode, Guid? snapshotId = null, CancellationToken ct = default)
        => Locked(db => ApplyAsync(db, actor, commandId, targets, mode, snapshotId, ct), ct);

    private async Task<PolicyOutcome[]> ApplyAsync(GroupPolicyDbContext db, Guid actor, Guid commandId, PolicyTarget[] targets, string mode, Guid? snapshotId, CancellationToken ct)
    {
        Targets(targets);
        if (mode is not ("apply" or "reset" or "rollback") || mode == "rollback" && targets.Length != 1) throw new HubException("invalid_request", "Invalid policy action");
        var outcomes = new List<PolicyOutcome>();
        var owner = owners is null ? null : await owners.ReadAsync(ct);
        foreach (var target in targets)
        {
            PolicySnapshot? snapshot = null;
            try
            {
                var view = await View(db, target.UserId, ct);
                if (view.Administrator || owner == target.UserId) { outcomes.Add(new(target.UserId, "administrator_skipped")); continue; }
                Revision(view.Revision, target.Revision); Revision(view.GroupRevision, target.GroupRevision);
                var assignment = await db.Assignments.FindAsync([target.UserId], ct);
                if (assignment is null) { outcomes.Add(new(target.UserId, "unmanaged")); continue; }
                var desired = view.Desired;
                if (mode == "reset") desired = Json(assignment.BaseJson);
                if (mode == "rollback")
                {
                    var old = await db.Snapshots.FindAsync([snapshotId ?? Guid.Empty], ct);
                    if (old is null || old.UserId != target.UserId) throw new HubException("rejected", "Snapshot target mismatch");
                    GroupPolicyStorage.Validate(old);
                    desired = Json(old.BeforeJson); Validate(desired);
                }
                if (ManagedPolicy.UnknownRating(desired)) throw ManagedPolicy.RatingReview();
                // Persist snapshots before the effect, including no-op resets which change intent.
                snapshot = new PolicySnapshot { Id = Guid.NewGuid(), UserId = target.UserId, CommandId = commandId, BeforeJson = ManagedPolicy.Persist(view.Current).GetRawText(), AfterJson = ManagedPolicy.Persist(desired).GetRawText(), CreatedAt = clock.GetUtcNow().ToUnixTimeMilliseconds() };
                db.Snapshots.Add(snapshot); await db.SaveChangesAsync(ct);
                await Audit(actor, commandId, snapshot, "prepared", ct);
                // Re-read immediately before effects; adapter also rechecks and overlays only managed fields.
                if (native.Read(target.UserId).IsAdministrator) { snapshot.Outcome = "administrator_skipped"; await db.SaveChangesAsync(ct); outcomes.Add(new(target.UserId, snapshot.Outcome, snapshot.Id)); continue; }
                await native.WriteManagedAsync(actor, target.UserId, desired, ct);
                if (mode is "reset" or "rollback")
                {
                    assignment.GroupId = null;
                    assignment.OverridesJson = ManagedPolicy.Persist(mode == "reset" ? Json("{}") : desired).GetRawText();
                    assignment.Revision++;
                }
                snapshot.Outcome = "applied";
                await db.SaveChangesAsync(CancellationToken.None);
                await Audit(actor, commandId, snapshot, "applied", CancellationToken.None);
                outcomes.Add(new(target.UserId, "applied", snapshot.Id));
            }
            catch (HubException ex) when (snapshot is null) { outcomes.Add(new(target.UserId, ex.Code)); }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // A native update can have committed before it throws. Never retry automatically.
                if (snapshot is not null) { snapshot.Outcome = "remediation_pending"; await db.SaveChangesAsync(CancellationToken.None); await Audit(actor, commandId, snapshot, "uncertain", CancellationToken.None); }
                outcomes.Add(new(target.UserId, snapshot is null ? "unavailable" : "remediation_pending", snapshot?.Id));
            }
        }
        return outcomes.ToArray();
    }

    internal Task<bool> ProcessTemplateUpdateAsync(CancellationToken ct) => Locked(async db =>
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var update = await db.TemplateUpdates.Where(item => (item.State == "pending" || item.State == "seerr" || item.State == "seerr_dispatching") && item.Due <= now)
            .OrderBy(item => item.Due).ThenBy(item => item.Id).FirstOrDefaultAsync(ct);
        if (update is null) return false;
        if (update.Id == Guid.Empty || update.GroupId == Guid.Empty || update.ActorId == Guid.Empty || update.UserId == Guid.Empty ||
            update.GroupRevision < 1 || update.AssignmentRevision < 1 || update.Attempts is < 0 or > 8 || update.Due < 0 ||
            update.State == "pending" && !update.ApplyJellyfin || update.State == "seerr_dispatching" && !update.SyncSeerr)
            throw GroupPolicyStorage.Recovery();
        if (update.State == "seerr_dispatching")
        {
            // Inspect the original handoff after an interruption, even if membership has since changed.
            if (seerr is not null && (await seerr.StatusAsync(ct)).Jobs.Any(job => job.Id == update.Id)) db.TemplateUpdates.Remove(update);
            else { update.State = "blocked"; update.Error = "seerr_handoff_needs_review"; }
            await db.SaveChangesAsync(ct);
            return true;
        }
        var assignment = await db.Assignments.FindAsync([update.UserId], ct);
        var group = await db.Groups.FindAsync([update.GroupId], ct);
        if (assignment?.GroupId != update.GroupId || assignment.Revision != update.AssignmentRevision || group?.Revision != update.GroupRevision)
        {
            db.TemplateUpdates.Remove(update);
            await db.SaveChangesAsync(ct);
            return true;
        }
        GroupPolicyStorage.Validate(assignment);
        GroupPolicyStorage.Validate(group);
        try
        {
            var owner = owners is null ? null : await owners.ReadAsync(ct);
            if (owner == update.UserId || native.Read(update.UserId).IsAdministrator) db.TemplateUpdates.Remove(update);
            else if (native.Read(update.ActorId) is not { IsAdministrator: true, IsDisabled: false })
            { update.State = "blocked"; update.Error = "actor_unauthorized"; }
            else
            {
                if (update.State == "pending")
                {
                    // An interrupted native write requires review; untouched rows can resume at startup.
                    update.State = "native_claimed";
                    await db.SaveChangesAsync(ct);
                    var view = await View(db, update.UserId, ct);
                    var result = view.ChangedFields.Length == 0 && view.Status == "ready" ? new PolicyOutcome(update.UserId, "applied")
                        : (await ApplyAsync(db, update.ActorId, update.Id, [new(update.UserId, update.AssignmentRevision, update.GroupRevision)], "apply", null, ct))[0];
                    update.State = result.Status == "applied" ? "seerr" : "blocked";
                    if (update.State == "blocked") update.Error = result.Status;
                    await db.SaveChangesAsync(CancellationToken.None);
                }
                if (update.State == "seerr")
                {
                    var desired = update.SyncSeerr ? GroupPolicyStorage.Settings(group).Seerr : null;
                    if (desired is not null)
                    {
                        if (seerr is null) throw new HubException("seerr_unavailable", "Seerr is unavailable");
                        update.State = "seerr_dispatching";
                        await db.SaveChangesAsync(ct);
                        // The queue row ID also identifies the Seerr job for read-only reconciliation.
                        await seerr.EnqueueAsync(update.Id, update.ActorId, update.UserId, desired, provision: true, ct, group.Id);
                    }
                    db.TemplateUpdates.Remove(update);
                }
            }
        }
        catch (HubException ex)
        {
            update.Error = ex.Code;
            if (update.State == "seerr_dispatching" && ex.Code is ("seerr_job_active" or "seerr_queue_full") && ++update.Attempts < 8)
            {
                update.State = "seerr";
                update.Due = now + Math.Min(900_000, 15_000 * (1 << update.Attempts)) + Random.Shared.Next(1_000, 15_000);
            }
            else update.State = "blocked";
        }
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    internal Task<long?> NextTemplateUpdateAsync(CancellationToken ct) => Locked(db =>
        db.TemplateUpdates.Where(item => item.State == "pending" || item.State == "seerr" || item.State == "seerr_dispatching").MinAsync(item => (long?)item.Due, ct), ct);
    private Task<AuditAcceptance> Audit(Guid actor, Guid command, PolicySnapshot snapshot, string outcome, CancellationToken ct) => audit.AppendAuditAsync(new AccountHub.Api.Contracts.AuditEvent
    {
        EventId = Guid.NewGuid(), Source = "account-hub", EventType = "user.policy." + outcome,
        ActorUserId = actor, SubjectType = "user", SubjectId = snapshot.UserId.ToString("D"), CorrelationId = command,
        OccurredAt = clock.GetUtcNow(), Outcome = outcome == "uncertain" ? "failure" : "success",
        Metadata = JsonSerializer.SerializeToElement(new { snapshotId = snapshot.Id, before = Json(snapshot.BeforeJson), after = Json(snapshot.AfterJson), changedFields = Changed(Json(snapshot.BeforeJson), Json(snapshot.AfterJson)) })
    }, ct);
}
