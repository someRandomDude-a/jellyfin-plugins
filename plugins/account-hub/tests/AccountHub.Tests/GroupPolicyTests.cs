using System.Text.Json;
using AccountHub.Api;
using AccountHub.Core;
using AccountHub.Groups;
using Jellyfin.Plugin.UserManager.Services;
using MediaBrowser.Model.Users;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AccountHub.Tests;

public sealed class GroupPolicyTests
{
    [Fact]public async Task CurrentPolicySchemaReopensWithAStaleMigrationLockWithoutDeletingIt(){
        await using var f=new StoreFixture();await f.InitializeAsync();var native=new Native();
        var original=new GroupPolicyService(f.Paths,native,f.Store,f.Clock);await original.GroupsAsync(0,50);
        await f.ExecuteSqlAsync("INSERT INTO __EFMigrationsLock (Id,Timestamp) VALUES(1,'2026-10-26T00:00:00Z')");
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var reopened=new GroupPolicyService(f.Paths,native,f.Store,f.Clock);await reopened.GroupsAsync(0,50,budget.Token);
        await using var db=reopened.Open();Assert.Equal(1,await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM __EFMigrationsLock WHERE Id=1").SingleAsync());
        Assert.Equal(0,native.Writes);
    }
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    [Fact]
    public async Task BulkAssignmentRejectsAProtectedTargetAtomicallyAndAppliesReviewedTemplateWithOverrides()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native();
        var admin = Guid.NewGuid(); var one = Guid.NewGuid(); var two = Guid.NewGuid();
        native.Users[admin] = new UserPolicy { IsAdministrator = true };
        native.Users[one] = new UserPolicy { MaxActiveSessions = 1 };
        native.Users[two] = new UserPolicy { MaxActiveSessions = 1 };
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        var group = Guid.NewGuid();
        await service.SaveGroupAsync(group, 0, "Fixture template", "", Json(new { MaxActiveSessions = 3 }));
        await service.AssignAsync(one, 0, null, 0, Json(new { MaxActiveSessions = 2 }));
        var revision = (await service.DriftAsync(one)).Revision;
        var rejected = await Assert.ThrowsAsync<HubException>(() =>
            service.AssignTemplateAsync(admin, group, 1, [new(one, revision), new(admin, 0)], default));
        Assert.Equal("administrator_protected", rejected.Code);
        Assert.Null((await service.DriftAsync(one)).GroupId);
        Assert.Empty((await service.MembersAsync(group, 0, 20)).Updates);

        Assert.Equal(2, await service.AssignTemplateAsync(admin, group, 1, [new(one, revision), new(two, 0)], default));
        Assert.Equal(0, native.Writes);
        var restarted = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        while (await restarted.ProcessTemplateUpdateAsync(default)) { }
        Assert.Equal(2, native.Users[one].MaxActiveSessions);
        Assert.Equal(3, native.Users[two].MaxActiveSessions);
        Assert.Equal(2, native.Writes);
    }

    [Fact]
    public async Task TemplateEditsUpdateEnrolledMembersAfterRestartAndPreserveOverridesAndNativeAdmins()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native();
        var admin = Guid.NewGuid(); var member = Guid.NewGuid(); var overrideMember = Guid.NewGuid(); var promoted = Guid.NewGuid();
        foreach (var id in new[] { admin, member, overrideMember, promoted }) native.Users[id] = new UserPolicy { MaxActiveSessions = 1 };
        native.Users[admin].IsAdministrator = true;
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        var group = Guid.NewGuid();
        await service.SaveGroupAsync(group, 0, "Members", "", Json(new { MaxActiveSessions = 1 }), new(), admin, default);
        await service.AssignAsync(member, 0, group, 1, Json(new { }));
        await service.AssignAsync(overrideMember, 0, group, 1, Json(new { MaxActiveSessions = 2 }));
        await service.AssignAsync(promoted, 0, group, 1, Json(new { }));
        native.Users[promoted].IsAdministrator = true;
        await service.SaveGroupAsync(group, 1, "Members", "", Json(new { MaxActiveSessions = 3 }), new(AllowInvitationCreation: true), admin, default);
        Assert.Equal(0, native.Writes);

        var restarted = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        while (await restarted.ProcessTemplateUpdateAsync(default)) { }
        Assert.Equal(3, native.Users[member].MaxActiveSessions);
        Assert.Equal(2, native.Users[overrideMember].MaxActiveSessions);
        Assert.Equal(1, native.Users[promoted].MaxActiveSessions);
        Assert.Equal(2, native.Writes);
        Assert.True(await restarted.WithInvitationTemplatesAsync(member, null, (allowed, _) => Task.FromResult(allowed), default));
        Assert.False(await restarted.WithInvitationTemplatesAsync(Guid.NewGuid(), null, (allowed, _) => Task.FromResult(allowed), default));
        await using var db = restarted.Open();
        Assert.Empty(await db.TemplateUpdates.ToArrayAsync());
        Assert.Equal(2, await db.Snapshots.CountAsync());
    }

    [Fact]
    public async Task InterruptedTemplateWriteDoesNotRepeatOnRestart()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native();
        var actor = Guid.NewGuid(); var member = Guid.NewGuid(); var group = Guid.NewGuid();
        native.Users[actor] = new UserPolicy { IsAdministrator = true };
        native.Users[member] = new UserPolicy { MaxActiveSessions = 1 };
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await service.SaveGroupAsync(group, 0, "Members", "", Json(new { MaxActiveSessions = 1 }), new(), actor, default);
        await service.AssignAsync(member, 0, group, 1, Json(new { }));
        await service.SaveGroupAsync(group, 1, "Members", "", Json(new { MaxActiveSessions = 3 }), new(), actor, default);
        // Simulate shutdown at the persisted native effect boundary.
        await using (var db = service.Open())
        {
            (await db.TemplateUpdates.SingleAsync()).State = "native_claimed";
            await db.SaveChangesAsync();
        }
        var restarted = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        Assert.False(await restarted.ProcessTemplateUpdateAsync(default));
        Assert.Equal(0, native.Writes);
        Assert.Equal("native_claimed", Assert.Single((await restarted.MembersAsync(group, 0, 20)).Updates).State);
    }
    [Fact]
    public async Task DriftBatchChecksLivePoliciesWithoutWritingAndRejectsBrokenIntent()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync();
        var native = new Native();
        var current = Guid.NewGuid(); var drifted = Guid.NewGuid(); var group = Guid.NewGuid();
        native.Users[current] = new UserPolicy { MaxActiveSessions = 3 };
        native.Users[drifted] = new UserPolicy { MaxActiveSessions = 2 };
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await service.SaveGroupAsync(group, 0, "Fixture", "", Json(new { MaxActiveSessions = 3 }));
        await service.AssignAsync(current, 0, group, 1, Json(new { }));
        await service.AssignAsync(drifted, 0, group, 1, Json(new { }));
        Assert.Equal((2, 2, 1), await service.ObserveDriftPageAsync(0, default));

        native.Users[drifted].MaxActiveSessions = 3;
        Assert.Equal((2, 2, 0), await service.ObserveDriftPageAsync(0, default));
        await using (var db = service.Open())
        {
            (await db.Groups.SingleAsync(x => x.Id == group)).NameKey = "DAMAGED";
            await db.SaveChangesAsync();
        }
        Assert.Equal("group_storage_recovery_required",
            (await Assert.ThrowsAsync<HubException>(() => service.ObserveDriftPageAsync(0, default))).Code);
        Assert.Equal(0, native.Writes);
    }
    [Fact]
    public async Task UnversionedExpandedProjectionCannotMasqueradeAsACompleteHistoricalBaseline()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var id = Guid.NewGuid();
        native.Users[id] = new UserPolicy { MaxParentalRating = 17, MaxParentalSubRating = 2 };
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await service.AssignAsync(id, 0, null, 0, Json(new { }));
        var incomplete = ManagedPolicy.ProjectTemplate(native.Users[id]); incomplete.Remove("MaxActiveSessions");
        var original = Json(incomplete).GetRawText();
        await using (var db = service.Open()) { (await db.Assignments.SingleAsync()).BaseJson = original; await db.SaveChangesAsync(); }
        var reopened = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        Assert.Equal("group_storage_recovery_required", (await Assert.ThrowsAsync<HubException>(() => reopened.DriftAsync(id))).Code);
        Assert.Equal(0, native.Writes);
        await using var final = reopened.Open(); Assert.Equal(original, (await final.Assignments.SingleAsync()).BaseJson);
    }
    [Fact]
    public async Task LegacyRatingIsUnknownUntilExplicitNewIntentAndOldSnapshotsRemainUnchanged()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var id = Guid.NewGuid();
        native.Users[id] = new UserPolicy { MaxParentalRating = 17, MaxParentalSubRating = 2 };
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await service.AssignAsync(id, 0, null, 0, Json(new { }));
        var legacy = ManagedPolicy.ProjectTemplate(native.Users[id]); legacy.Remove("MaxParentalSubRating"); var legacyJson = Json(legacy).GetRawText();
        var oldSnapshot = Guid.NewGuid();
        await using (var db = service.Open())
        {
            (await db.Assignments.SingleAsync()).BaseJson = legacyJson;
            db.Snapshots.Add(new PolicySnapshot { Id = oldSnapshot, UserId = id, CommandId = Guid.NewGuid(), BeforeJson = legacyJson, AfterJson = legacyJson, Outcome = "applied", CreatedAt = 1 });
            await db.SaveChangesAsync();
        }
        var reopened = new GroupPolicyService(f.Paths, native, f.Store, f.Clock); var view = await reopened.DriftAsync(id);
        Assert.Equal("rating_review_required", view.Status); Assert.False(view.Desired.TryGetProperty("MaxParentalSubRating", out _));
        foreach (var mode in new[] { "apply", "reset", "rollback" })
            Assert.Equal("rating_review_required", Assert.Single(await reopened.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, view.Revision)], mode, oldSnapshot)).Status);
        Assert.Equal(0, native.Writes);
        await reopened.AssignAsync(id, 1, null, 0, Json(new { MaxParentalRating = 17, MaxParentalSubRating = 1 }));
        view = await reopened.DriftAsync(id); Assert.Equal("ready", view.Status);
        Assert.Equal("applied", Assert.Single(await reopened.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, view.Revision)], "apply")).Status);
        Assert.Equal(1, native.Users[id].MaxParentalSubRating); Assert.Equal(1, native.Writes);
        await using var final = reopened.Open();
        Assert.Equal(legacyJson, (await final.Assignments.SingleAsync()).BaseJson);
        Assert.Equal(legacyJson, (await final.Snapshots.SingleAsync(x => x.Id == oldSnapshot)).BeforeJson);
        var snapshot = await final.Snapshots.SingleAsync(x => x.Id != oldSnapshot);
        Assert.Equal(2, JsonSerializer.Deserialize<JsonElement>(snapshot.BeforeJson).GetProperty(ManagedPolicy.VersionField).GetInt32());
        Assert.Equal(2, JsonSerializer.Deserialize<JsonElement>(snapshot.BeforeJson).GetProperty("MaxParentalSubRating").GetInt32());
    }

    [Theory]
    [InlineData("{\"MaxParentalRating\":17}", "rating_review_required")]
    [InlineData("{\"MaxParentalSubRating\":1}", "rating_review_required")]
    [InlineData("{\"MaxParentalRating\":null,\"MaxParentalSubRating\":1}", "invalid_request")]
    [InlineData("{\"$policyVersion\":3}", "policy_format_unsupported")]
    [InlineData("{\"$policyVersion\":null}", "policy_format_unsupported")]
    [InlineData("{\"$policyVersion\":\"2\"}", "policy_format_unsupported")]
    [InlineData("{\"$policyVersion\":{}}", "policy_format_unsupported")]
    [InlineData("{\"$policyVersion\":2,\"$policyVersion\":2}", "invalid_request")]
    [InlineData("{\"MaxParentalRating\":\"17\",\"MaxParentalSubRating\":1}", "invalid_request")]
    [InlineData("{\"MaxParentalRating\":17,\"MaxParentalSubRating\":false}", "invalid_request")]
    [InlineData("{\"$policyVersion\":2,\"MaxParentalRating\":17}", "rating_review_required")]
    public void IncompleteOrUnsupportedRatingIntentCannotBecomeNativeEffects(string text, string code)
        => Assert.Equal(code, Assert.Throws<HubException>(() => ManagedPolicy.Apply(new UserPolicy(), JsonSerializer.Deserialize<JsonElement>(text))).Code);
    [Fact]
    public async Task MembershipLookupReturnsOnlySelectedActualPrimaryAssignmentsWithoutNativeWrites()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native();
        var assigned = Guid.NewGuid(); var unassigned = Guid.NewGuid(); var other = Guid.NewGuid(); var group = Guid.NewGuid();
        foreach (var id in new[] { assigned, unassigned, other }) native.Users[id] = new UserPolicy();
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await service.SaveGroupAsync(group, 0, "Family", "", Json(new { MaxActiveSessions = 3 }));
        await service.AssignAsync(assigned, 0, group, 1, Json(new { }));
        await service.AssignAsync(other, 0, group, 1, Json(new { }));
        var data = Json(await service.MembershipsAsync([assigned, unassigned])).GetProperty("items");
        Assert.Equal(2, data.GetArrayLength());
        Assert.Equal(group, data[0].GetProperty("groupId").GetGuid()); Assert.Equal("Family", data[0].GetProperty("groupName").GetString());
        Assert.Equal(JsonValueKind.Null, data[1].GetProperty("groupId").ValueKind); Assert.Equal(0, native.Writes);
        foreach (var ids in new[] { Array.Empty<Guid>(), new[] { assigned, assigned }, new[] { Guid.Empty }, Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray() })
            Assert.Equal("invalid_request", (await Assert.ThrowsAsync<HubException>(() => service.MembershipsAsync(ids))).Code);
        await using var db = service.Open(); var row = await db.Groups.SingleAsync(x => x.Id == group); row.NameKey = "DAMAGED"; await db.SaveChangesAsync();
        Assert.Equal("group_storage_recovery_required", (await Assert.ThrowsAsync<HubException>(() => service.MembershipsAsync([assigned]))).Code);
    }
    private sealed class Native : IGroupPolicyNative
    {
        public Dictionary<Guid, UserPolicy> Users { get; } = [];
        public int Writes;
        public bool FailAfterWrite;
        public Action? BeforeRead;
        public UserPolicy Read(Guid id) { BeforeRead?.Invoke(); return PolicyTools.Clone(Users[id]); }
        public Task WriteManagedAsync(Guid actor, Guid id, JsonElement patch, CancellationToken ct)
        {
            if (Users[id].IsAdministrator) throw new HubException("administrator_protected", "Excluded");
            Users[id] = ManagedPolicy.Apply(Users[id], patch); Writes++;
            if (FailAfterWrite) throw new IOException("Synthetic ambiguous native commit");
            return Task.CompletedTask;
        }
    }
    [Fact]
    public async Task PerPersonAccessExpansionDoesNotBroadenInvitationTemplatesOrResetPersonalSettings()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var id = Guid.NewGuid();
        native.Users[id] = new UserPolicy { IsHidden = true, EnableLiveTvAccess = false };
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await service.AssignAsync(id, 0, null, 0, Json(new { MaxActiveSessions = 3 }));
        native.Users[id].EnableLiveTvAccess = true;
        var view = await service.DriftAsync(id);
        Assert.DoesNotContain("EnableLiveTvAccess", view.ChangedFields);
        Assert.Equal("applied", Assert.Single(await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, view.Revision)], "apply")).Status);
        Assert.True(native.Users[id].EnableLiveTvAccess); Assert.True(native.Users[id].IsHidden);
        Assert.Equal("rejected", (await Assert.ThrowsAsync<HubException>(() => service.SaveGroupAsync(Guid.NewGuid(), 0, "Out of scope", "", Json(new { IsHidden = false })))).Code);
        Assert.DoesNotContain("IsHidden", ManagedPolicy.ProjectTemplate(native.Users[id]).Keys);
    }

    [Fact]
    public async Task DurablePrimaryGroupOverridesPrecedenceAndDriftWithoutAutomaticEffects()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var id = Guid.NewGuid();
        native.Users[id] = new UserPolicy { MaxActiveSessions = 2, EnableRemoteAccess = true, AuthenticationProviderId = "protected-provider", IsHidden = true };
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock); var group = Guid.NewGuid();
        await service.SaveGroupAsync(group, 0, "Family", "", Json(new { MaxActiveSessions = 4, EnableRemoteAccess = false }));
        await service.AssignAsync(id, 0, group, 1, Json(new { MaxActiveSessions = 6 }));
        var reopened = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        var view = await reopened.DriftAsync(id);
        Assert.Equal(group, view.GroupId); Assert.Equal(6, view.Desired.GetProperty("MaxActiveSessions").GetInt32());
        Assert.False(view.Desired.GetProperty("EnableRemoteAccess").GetBoolean()); Assert.Equal(0, native.Writes);
        var outcomes = await reopened.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, view.Revision, view.GroupRevision)], "apply");
        Assert.Equal("applied", Assert.Single(outcomes).Status); Assert.Empty((await reopened.DriftAsync(id)).ChangedFields);
        Assert.Equal("protected-provider", native.Users[id].AuthenticationProviderId); Assert.True(native.Users[id].IsHidden);
        native.Users[id].MaxActiveSessions = 9;
        Assert.Contains("MaxActiveSessions", (await reopened.DriftAsync(id)).ChangedFields); Assert.Equal(1, native.Writes);
        await using var db = service.Open(); Assert.Single(await db.Snapshots.ToArrayAsync());
    }
    [Fact]
    public async Task GroupUpdateRequiresRepreviewAndCannotIndirectlyRewritePromotedAdministrator()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var id = Guid.NewGuid(); native.Users[id] = new UserPolicy();
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock); var group = Guid.NewGuid();
        await service.SaveGroupAsync(group, 0, "Group", "", Json(new { MaxActiveSessions = 3 }));
        await service.AssignAsync(id, 0, group, 1, Json(new { }));
        await service.SaveGroupAsync(group, 1, "Group", "", Json(new { MaxActiveSessions = 5 }));
        Assert.Equal("revision_changed", Assert.Single(await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, 1, 1)], "apply")).Status);
        native.Users[id].IsAdministrator = true;
        var view = await service.DriftAsync(id); Assert.Empty(view.ChangedFields);
        Assert.Equal("administrator_skipped", Assert.Single(await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, 1, 2)], "reset")).Status);
        Assert.Equal(0, native.Writes);
    }
    [Fact]
    public async Task AdministratorPromotionIsRecheckedAfterSnapshotBeforeEffect()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var id = Guid.NewGuid(); native.Users[id] = new UserPolicy();
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await service.AssignAsync(id, 0, null, 0, Json(new { MaxActiveSessions = 3 }));
        var reads = 0; native.BeforeRead = () => { if (++reads == 2) native.Users[id].IsAdministrator = true; };
        var result = await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, 1)], "apply");
        Assert.Equal("administrator_skipped", Assert.Single(result).Status); Assert.Equal(0, native.Writes);
    }
    [Fact]
    public async Task ConcurrentAssignmentHasOneWinnerAndGroupDeletionIsRestricted()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var id = Guid.NewGuid(); native.Users[id] = new UserPolicy();
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock); var group = Guid.NewGuid();
        await service.SaveGroupAsync(group, 0, "Group", "", Json(new { }));
        var first = service.AssignAsync(id, 0, group, 1, Json(new { MaxActiveSessions = 2 }));
        var second = service.AssignAsync(id, 0, group, 1, Json(new { MaxActiveSessions = 4 }));
        await first; Assert.Equal("revision_changed", (await Assert.ThrowsAsync<HubException>(() => second)).Code);
        Assert.Equal("rejected", (await Assert.ThrowsAsync<HubException>(() => service.DeleteGroupAsync(group, 1))).Code);
        Assert.Equal("rejected", (await Assert.ThrowsAsync<HubException>(() => service.SaveGroupAsync(Guid.NewGuid(), 0, "group", "", Json(new { })))).Code);
    }
    [Fact]
    public async Task ResetRestoresEnrollmentBaselineAndRollbackChangesIntentWithoutUnmanagedFields()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var id = Guid.NewGuid(); native.Users[id] = new UserPolicy { MaxActiveSessions = 7, IsHidden = true };
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await service.AssignAsync(id, 0, null, 0, Json(new { MaxActiveSessions = 2 }));
        var apply = Assert.Single(await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, 1)], "apply"));
        Assert.Equal(2, native.Users[id].MaxActiveSessions);
        var preview = Assert.Single(await service.PreviewAsync([new(id, 1)], mode: "reset")); Assert.Equal(7, preview.Desired.GetProperty("MaxActiveSessions").GetInt32());
        await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, 1)], "reset");
        Assert.Equal(7, native.Users[id].MaxActiveSessions); Assert.Equal(2, (await service.DriftAsync(id)).Revision);
        native.Users[id].MaxActiveSessions = 10;
        await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, 2)], "rollback", apply.SnapshotId);
        Assert.Equal(7, native.Users[id].MaxActiveSessions); Assert.True(native.Users[id].IsHidden); Assert.Empty((await service.DriftAsync(id)).ChangedFields);
    }
    [Fact]
    public async Task FaultRetainsManagedSnapshotAndReportsPerUserPartialOutcome()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native { FailAfterWrite = true }; var id = Guid.NewGuid(); var other = Guid.NewGuid();
        native.Users[id] = new UserPolicy { MaxActiveSessions = 1 }; native.Users[other] = new UserPolicy { IsAdministrator = true };
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await service.AssignAsync(id, 0, null, 0, Json(new { MaxActiveSessions = 2 }));
        var result = await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, 1), new(other, 0)], "apply");
        Assert.Equal("remediation_pending", result[0].Status); Assert.Equal("administrator_skipped", result[1].Status);
        await using var db = service.Open(); var snapshot = Assert.Single(await db.Snapshots.ToArrayAsync());
        Assert.Equal("remediation_pending", snapshot.Outcome); Assert.Equal(1, JsonSerializer.Deserialize<JsonElement>(snapshot.BeforeJson).GetProperty("MaxActiveSessions").GetInt32());
        Assert.DoesNotContain("AuthenticationProvider", snapshot.BeforeJson); Assert.Equal(1, native.Writes);
    }
    [Theory]
    [InlineData("{\"IsAdministrator\":true}")]
    [InlineData("{\"AuthenticationProviderId\":\"other\"}")]
    [InlineData("{\"EnableRemoteAccess\":null}")]
    [InlineData("{\"EnabledFolders\":[null]}")]
    [InlineData("{\"MaxActiveSessions\":-1}")]
    [InlineData("{\"MaxParentalRating\":-1}")]
    [InlineData("{\"MaxActiveSessions\":1,\"MaxActiveSessions\":2}")]
    public void RejectsProtectedMalformedAndDuplicateFields(string patch) => Assert.ThrowsAny<Exception>(() => ManagedPolicy.Apply(new UserPolicy(), JsonSerializer.Deserialize<JsonElement>(patch)));
    [Fact]
    public async Task ExistingCommandGateRequiresAuthorizationOnceAndNeverReplaysAnAmbiguousEffect()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native { FailAfterWrite = true }; var id = Guid.NewGuid(); native.Users[id] = new UserPolicy();
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await service.AssignAsync(id, 0, null, 0, Json(new { MaxActiveSessions = 2 }));
        var gate = new ExternalCommandGate(f.Store, f.Clock); var actor = Guid.NewGuid(); var command = Guid.NewGuid(); var authorized = 0;
        Task<JsonElement> Apply() => gate.ExecuteAsync(actor, "group-policy.apply", command, 0, new { userId = id },
            (_, _) => { authorized++; return Task.CompletedTask; }, async ct => Json(await service.ApplyAsync(actor, command, [new(id, 1)], "apply", ct: ct)));
        var first = await Apply(); var retry = await Apply();
        Assert.Equal(first.GetRawText(), retry.GetRawText()); Assert.Equal(1, authorized); Assert.Equal(1, native.Writes);
        await Assert.ThrowsAsync<HubException>(() => gate.ExecuteAsync(actor, "group-policy.apply", command, 0, new { userId = Guid.NewGuid() }, (_, _) => Task.CompletedTask, _ => Task.FromResult(Json(new { }))));
    }
    [Fact]
    public async Task BoundsAndSnapshotTargetValidationFailWithoutEffects()
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var native = new Native(); var id = Guid.NewGuid(); native.Users[id] = new UserPolicy();
        var service = new GroupPolicyService(f.Paths, native, f.Store, f.Clock);
        await Assert.ThrowsAsync<HubException>(() => service.PreviewAsync([]));
        await Assert.ThrowsAsync<HubException>(() => service.PreviewAsync([new(id, 0), new(id, 0)]));
        await service.AssignAsync(id, 0, null, 0, Json(new { }));
        Assert.Equal("rejected", Assert.Single(await service.ApplyAsync(Guid.NewGuid(), Guid.NewGuid(), [new(id, 1)], "rollback", Guid.NewGuid())).Status);
        Assert.Equal(0, native.Writes);
    }
}
