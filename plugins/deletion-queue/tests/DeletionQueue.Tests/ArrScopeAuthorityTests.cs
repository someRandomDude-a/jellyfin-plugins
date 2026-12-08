using DeletionQueue.Core;

namespace DeletionQueue.Tests;

public sealed class ArrScopeAuthorityTests
{
    private static readonly Account Owner = new(Guid.NewGuid(), true);
    private static readonly ArrRemovalTarget Series = new(ArrSource.Sonarr, ArrScope.Series, 7, 200, "/series/fixture")
        { Files = [new(10, "S01/a.mkv", 1), new(20, "S02/b.mkv", 1)] };
    private static VerifiedTarget Target(ArrRemovalTarget arr, string key)
    {
        var target = new VerifiedTarget(key, "tv:100", "", Guid.NewGuid(), "Fixture", MediaKind.Series, 0, false, true, false, true,
            DestructiveScopeKey: key) { ArrTarget = arr };
        return target with { Fingerprint = MediaIdentity.Fingerprint(target) };
    }
    private static QueueState State() => new() { Policy = new() { DefaultAuthority = ProposalAuthority.AnyAccessibleItem } };
    private static Proposal Propose(QueueState state, VerifiedTarget target) => QueueRules.Propose(state, Owner, target, true,
        QueueRules.Snapshot(state, target, Owner.Id), DateTimeOffset.UtcNow);

    [Fact]
    public void WholeSeriesAndSeasonCannotCreateOverlappingRequests()
    {
        var state = State(); Propose(state, Target(Series, "series"));
        var season = Target(Series with { Scope = ArrScope.Season, SeasonNumber = 1, Files = [Series.Files[0]] }, "season1");
        Assert.Equal("ArrScopeConflict", Assert.Throws<QueueException>(() => Propose(state, season)).Code);
        Assert.Equal("ArrScopeConflict", Assert.Throws<QueueException>(() => QueueRules.ProposeAutomatically(state, Owner, season, DateTimeOffset.UtcNow)).Code);
        Assert.Single(state.Proposals);
    }

    [Fact]
    public void DisjointSeasonsCanCoexistButSharedFileCannot()
    {
        var state = State();
        Propose(state, Target(Series with { Scope = ArrScope.Season, SeasonNumber = 1, Files = [Series.Files[0]] }, "season1"));
        Propose(state, Target(Series with { Scope = ArrScope.Season, SeasonNumber = 2, Files = [Series.Files[1]] }, "season2"));
        Assert.Equal(2, state.Proposals.Count);
        Assert.Throws<QueueException>(() => Propose(state, Target(Series with { Scope = ArrScope.Season, SeasonNumber = 3, Files = [Series.Files[0]] }, "season3")));
    }

    [Fact]
    public void NativeAliasCannotEvadeClaimedScopeLock()
    {
        var state = State(); var proposal = Propose(state, Target(Series, "first-native-alias"));
        proposal.Claim = new(Guid.NewGuid(), DateTimeOffset.UtcNow, proposal.Target.Fingerprint, proposal.Revision);
        proposal.Status = ProposalStatus.Uncertain;
        Assert.Equal("ArrScopeConflict", Assert.Throws<QueueException>(() => Propose(state, Target(Series, "different-native-alias"))).Code);
        var remapped = Series with { ServiceId = 77, Path = "/new-mount/fixture", Files = [new(99, "new.mkv", 1)] };
        Assert.Equal("ArrScopeConflict", Assert.Throws<QueueException>(() => Propose(state, Target(remapped, "remapped-native-alias"))).Code);
    }

    [Fact]
    public void PriorDeniedSeasonCannotBeRecreatedAsWholeSeriesAutomation()
    {
        var state = State(); var proposal = Propose(state, Target(Series with { Scope = ArrScope.Season, SeasonNumber = 1, Files = [Series.Files[0]] }, "season1"));
        proposal.Status = ProposalStatus.Cancelled;
        Assert.Equal("PriorRemovalDeclined", Assert.Throws<QueueException>(() => QueueRules.ProposeAutomatically(state, Owner, Target(Series, "series"), DateTimeOffset.UtcNow)).Code);
    }

    [Fact]
    public void SeerrOptInCannotEnableArrAndMissingNativeProofCannotEnterQueue()
    {
        var state = State(); state.Policy.AutomaticDeletion = true; state.Policy.SeerrManagedDeletionAcknowledged = true;
        var target = Target(Series, "series");
        Assert.False(ArrRemovalRules.ExecutionEnabled(state, target));
        state.Policy.AutomaticDeletion = false;
        state.Policy.SeerrManagedDeletionAcknowledged = false;
        var sonarr = new ArrConnectionChange(0, "https://synthetic.example.test", "fixture-key", true);
        state.Arr.Radarr = ArrRemovalRules.Change(state.Arr.Radarr, sonarr);
        Assert.False(ArrRemovalRules.ExecutionEnabled(state, target));
        state.Arr.Sonarr = ArrRemovalRules.Change(state.Arr.Sonarr, sonarr);
        Assert.True(ArrRemovalRules.ExecutionEnabled(state, target));
        state.Policy.Suspended = true;
        Assert.False(ArrRemovalRules.ExecutionEnabled(state, target));
        state.Policy.Suspended = false;
        foreach (var invalid in new[] { target with { FilesPinned = false }, target with { Fingerprint = "not-proof" }, target with { JellyfinItemId = Guid.Empty }, target with { RequestOnly = true } })
            Assert.Throws<QueueException>(() => Propose(state, invalid));
        state.Policy.DefaultAuthority = ProposalAuthority.OwnRequests;
        Assert.Equal("ProposalNotPermitted", Assert.Throws<QueueException>(() => Propose(state, target)).Code);
    }

    [Fact]
    public void HistoricalActiveAndUncertainTargetsCannotBeRecreatedThroughDirectTransport()
    {
        foreach (var status in new[] { ProposalStatus.Blocked, ProposalStatus.Uncertain })
        {
            var state = State(); var direct = Target(Series, "series");
            state.Proposals.Add(new() { Id = Guid.NewGuid(), OwnerId = Owner.Id, Target = direct with { ArrTarget = null }, Status = status });
            Assert.Equal("HistoricalTargetReviewRequired", Assert.Throws<QueueException>(() => Propose(state, direct)).Code);
            Assert.Single(state.Proposals);
        }
    }

    [Fact]
    public void HistoricalDeclineCannotBeEvadedByAutomaticDirectIntake()
    {
        var state = State(); var direct = Target(Series, "series");
        state.Proposals.Add(new() { Id = Guid.NewGuid(), OwnerId = Owner.Id, Target = direct with { ArrTarget = null, Key = "historical-seerr" }, Status = ProposalStatus.Cancelled });
        Assert.Equal("PriorRemovalDeclined", Assert.Throws<QueueException>(() => QueueRules.ProposeAutomatically(state, Owner, direct, DateTimeOffset.UtcNow)).Code);
        Assert.Single(state.Proposals);
    }

    [Fact]
    public void MigratedRequestHasAnOwnerOnlyExitAndFreshIntakeNeverCopiesOldApproval()
    {
        var now = DateTimeOffset.UtcNow;
        var state = State(); state.Schema = 2;
        var direct = Target(Series, "series");
        var legacy = direct with { Key = "legacy", ArrTarget = null, SeerrMediaId = 42, Fingerprint = "published-seerr-scope" };
        var old = QueueRules.Propose(state, Owner, legacy, true, QueueRules.Snapshot(state, legacy, Owner.Id), now);
        var admin = new Account(Guid.NewGuid(), true, true);
        state.Policy.RequireAdministratorApproval = true;
        QueueRules.AdministratorDecision(state, old.Id, admin, old.Revision, QueueRules.AdministratorSnapshot(state, old), true, true, now);
        var approval = old.AdministratorApproval;
        var answer = old.Consents[Owner.Id];
        old.Status = ProposalStatus.Ready; old.NotBefore = now.AddDays(-1);
        QueueMigrations.UpgradeToV3(state);

        var owner = QueueRules.Project(state, old, Owner.Id, now);
        var other = QueueRules.Project(state, old, admin.Id, now);
        Assert.Equal("HistoricalTargetReviewRequired", owner.Reason);
        Assert.Equal("Blocked", owner.Status);
        Assert.True(owner.CanUndo); Assert.False(other.CanUndo);
        Assert.False(owner.CanConsent); Assert.Null(owner.ScheduledFor);
        Assert.Equal("OwnerOnly", Assert.Throws<QueueException>(() => QueueRules.Undo(state, old.Id, admin.Id, old.Revision, now)).Code);
        Assert.Equal("HistoricalTargetReviewRequired", Assert.Throws<QueueException>(() => QueueRules.Claim(state, old.Id, old.Revision,
            QueueRulesTests.Good, now)).Code);
        Assert.Equal("HistoricalTargetReviewRequired", Assert.Throws<QueueException>(() => Propose(state, direct)).Code);
        QueueRules.Undo(state, old.Id, Owner.Id, old.Revision, now);
        Assert.Equal("PriorRemovalDeclined", Assert.Throws<QueueException>(() => QueueRules.ProposeAutomatically(state, admin, direct, now)).Code);
        var fresh = Propose(state, direct);
        Assert.NotEqual(old.Id, fresh.Id);
        Assert.Equal(approval, old.AdministratorApproval); Assert.Equal(answer, old.Consents[Owner.Id]);
        Assert.Equal(ProposalStatus.Cancelled, old.Status);
        Assert.Null(fresh.AdministratorApproval); Assert.Null(fresh.NotBefore); Assert.Null(fresh.Claim);
        Assert.NotEqual(answer.Snapshot, fresh.Consents[Owner.Id].Snapshot);
    }

    [Fact]
    public void WithdrawalCannotShortenAnOlderKeepOrExposeWhoVoted()
    {
        var now = DateTimeOffset.UtcNow;
        var state = State(); state.Schema = 2;
        var direct = Target(Series with { Scope = ArrScope.Season, SeasonNumber = 1, Files = [Series.Files[0]] }, "season");
        var legacy = direct with { Key = "legacy-series", ArrTarget = null, SeerrMediaId = 42 };
        var old = QueueRules.Propose(state, Owner, legacy, true, QueueRules.Snapshot(state, legacy, Owner.Id), now);
        var voter = new Account(Guid.NewGuid(), true);
        old.Consents[voter.Id] = new(Answer.No, QueueRules.Snapshot(state, legacy, voter.Id), now);
        QueueMigrations.UpgradeToV3(state);
        Assert.Null(QueueRules.Project(state, old, Owner.Id, now).OwnRejectionUntil);
        Assert.Equal(now.AddDays(30), QueueRules.Project(state, old, voter.Id, now).OwnRejectionUntil);
        QueueRules.Undo(state, old.Id, Owner.Id, old.Revision, now);
        QueueRules.RecordActivity(state, voter.Id, legacy.ActivityKey, null, true, now.AddDays(1));
        Assert.Equal("HistoricalKeepActive", Assert.Throws<QueueException>(() => Propose(state, direct)).Code);
        var snapshot = QueueRules.Snapshot(state, direct, Owner.Id);
        var fresh = QueueRules.Propose(state, Owner, direct, true, snapshot, now.AddDays(30));
        Assert.False(fresh.Consents.ContainsKey(voter.Id));
        Assert.NotNull(old.Consents[voter.Id].RejectionUntil);
    }

    [Fact]
    public void ARequestWithdrawnBeforeUpgradeRetainsItsKeepForTheOriginalWindow()
    {
        var now = DateTimeOffset.UtcNow;
        var state = State();
        state.Schema = 2;
        var current = Target(Series, "series");
        var previous = current with { Key = "legacy-series", ArrTarget = null, SeerrMediaId = 42 };
        var request = QueueRules.Propose(state, Owner, previous, true, QueueRules.Snapshot(state, previous, Owner.Id), now);
        var voter = new Account(Guid.NewGuid(), true);
        var keep = new Consent(Answer.No, QueueRules.Snapshot(state, previous, voter.Id), now);
        request.Consents[voter.Id] = keep;
        QueueRules.Undo(state, request.Id, Owner.Id, request.Revision, now.AddDays(1));

        QueueMigrations.UpgradeToV3(state);

        Assert.Equal(ProposalStatus.Cancelled, request.Status);
        Assert.Equal(keep with { RejectionUntil = now.AddDays(30) }, request.Consents[voter.Id]);
        Assert.Equal("HistoricalKeepActive", Assert.Throws<QueueException>(() => QueueRules.RequireHistoricalIntake(state, current, now.AddDays(2))).Code);
        QueueRules.RequireHistoricalIntake(state, current, now.AddDays(30));
    }
}
