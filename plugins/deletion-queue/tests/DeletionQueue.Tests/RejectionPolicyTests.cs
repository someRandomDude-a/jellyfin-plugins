using System.Text.Json;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;

namespace DeletionQueue.Tests;

public sealed class RejectionPolicyTests
{
    private static readonly DateTimeOffset Now = QueueRulesTests.Now;
    private static readonly Account Voter = new(Guid.NewGuid(), true);
    private static (QueueState State, Proposal Proposal) Setup()
    {
        var state = QueueRulesTests.State();
        state.Policy.RejectionDays = 3;
        var p = QueueRulesTests.Propose(state);
        QueueRules.Evaluate(state, p, QueueRulesTests.Good, Now);
        return (state, p);
    }
    private static void Vote(QueueState state, Proposal p, Answer answer, DateTimeOffset now) =>
        QueueRules.Consent(state, p.Id, Voter, p.Revision, QueueRules.Snapshot(state, p.Target, Voter.Id), answer, true, now);
    private static void Evaluate(QueueState state, Proposal p, DateTimeOffset now)
    {
        state.LastHeartbeat = now;
        QueueRules.Evaluate(state, p, QueueRulesTests.Good, now);
    }

    [Theory] [InlineData(Answer.No)] [InlineData(Answer.Yes)]
    public void AccessibleUninvolvedUsersMayVoteWithoutImportingTheirPersonalDelay(Answer answer)
    {
        var (state, p) = Setup(); state.Policy.Accounts[Voter.Id] = ProposalAuthority.Denied;
        QueueRules.UpdatePreferences(state, Voter.Id, 0, 8760, true);
        Assert.True(QueueRules.Project(state, p, Voter.Id, Now).CanConsent);
        Vote(state, p, answer, Now); Evaluate(state, p, Now);
        QueueRules.UpdatePreferences(state, Voter.Id, 1, 8000, true);
        Assert.Equal(48, p.DelayFloorHours);
        Assert.Equal(answer == Answer.No ? ProposalStatus.Blocked : ProposalStatus.Waiting, p.Status);
        Assert.Equal(answer == Answer.No ? Now.AddDays(3) : (DateTimeOffset?)null, p.Consents[Voter.Id].RejectionUntil);
    }

    [Theory] [InlineData(Answer.No)] [InlineData(Answer.Yes)]
    public void ActivityFilterRestrictsCommandsAndProjectionButNotRelevantDeniedProposers(Answer answer)
    {
        var (state, p) = Setup(); state.Policy.FilterDisplayedRequestsByUserActivity = true;
        state.Policy.Accounts[Voter.Id] = ProposalAuthority.Denied;
        var before = JsonSerializer.Serialize(p);
        Assert.False(QueueRules.Project(state, p, Voter.Id, Now).CanConsent);
        Assert.Equal("ConsentNotPermitted", Assert.Throws<QueueException>(() => Vote(state, p, answer, Now)).Code);
        Assert.Equal(before, JsonSerializer.Serialize(p));
        QueueRules.RecordActivity(state, Voter.Id, p.Target.ActivityKey, null, false, Now);
        Assert.True(QueueRules.Project(state, p, Voter.Id, Now).CanConsent);
        Vote(state, p, answer, Now);
        Assert.Equal(answer, p.Consents[Voter.Id].Answer);
    }

    [Fact] public void ExpiryEndsRejectionAndStartsNormalSafetyDelayWithoutErasingHistory()
    {
        var (state, p) = Setup(); Vote(state, p, Answer.No, Now);
        var consent = p.Consents[Voter.Id];
        Evaluate(state, p, Now.AddDays(3).AddTicks(-1)); Assert.Equal(ProposalStatus.Blocked, p.Status);
        Evaluate(state, p, Now.AddDays(3)); Assert.Equal(ProposalStatus.Waiting, p.Status);
        Assert.Equal(Now.AddDays(5), p.NotBefore);
        Assert.Null(QueueRules.Project(state, p, Voter.Id, Now.AddDays(3)).OwnAnswer);
        Assert.Equal(consent, p.Consents[Voter.Id]);
        Evaluate(state, p, Now.AddDays(5)); Assert.Equal(ProposalStatus.Ready, p.Status);
    }

    [Fact] public void ExpiredRejectionAlsoEndsForUnchangedRecentViewerButNewActivityNeedsFreshConsent()
    {
        var (state, p) = Setup(); QueueRules.RecordActivity(state, Voter.Id, p.Target.ActivityKey, null, false, Now);
        Vote(state, p, Answer.No, Now);
        Evaluate(state, p, Now.AddDays(3)); Assert.Equal(ProposalStatus.Waiting, p.Status);
        QueueRules.RecordActivity(state, Voter.Id, p.Target.ActivityKey, null, false, Now.AddDays(3).AddMinutes(1));
        Evaluate(state, p, Now.AddDays(3).AddMinutes(1)); Assert.Equal("ConsentRequired", p.Reason);
    }

    [Fact] public void NewActivityEndsTemporaryRejectionButStillRequiresNormalConsentAndDelay()
    {
        var (state, p) = Setup(); Vote(state, p, Answer.No, Now);
        QueueRules.RecordActivity(state, Voter.Id, p.Target.ActivityKey, "play", false, Now.AddHours(1));
        Evaluate(state, p, Now.AddHours(1)); Assert.Equal("PlaybackActive", p.Reason);
        Assert.Null(QueueRules.Project(state, p, Voter.Id, Now.AddHours(1)).OwnRejectionUntil);
        QueueRules.RecordActivity(state, Voter.Id, p.Target.ActivityKey, "play", true, Now.AddHours(2));
        Evaluate(state, p, Now.AddHours(2)); Assert.Equal("ConsentRequired", p.Reason);
        Vote(state, p, Answer.Yes, Now.AddHours(2)); Evaluate(state, p, Now.AddHours(2));
        Assert.Equal(ProposalStatus.Waiting, p.Status); Assert.Equal(Now.AddHours(50), p.NotBefore);
    }

    [Fact] public void FilterChangesDoNotDiscardExistingRejectionsAndSettingsDoNotRenewTheirDeadline()
    {
        var (state, p) = Setup(); Vote(state, p, Answer.No, Now);
        var until = p.Consents[Voter.Id].RejectionUntil;
        var policy = new Policy { FilterDisplayedRequestsByUserActivity = true, RejectionDays = 1 };
        QueueRules.UpdatePolicy(state, policy, 0);
        Evaluate(state, p, Now.AddDays(2)); Assert.Equal(ProposalStatus.Blocked, p.Status);
        Assert.Equal(until, p.Consents[Voter.Id].RejectionUntil);
        Assert.False(QueueRules.Project(state, p, Voter.Id, Now.AddDays(2)).CanConsent);
    }

    [Fact] public void DiscoveringHistoricalActivityDoesNotPrematurelyEndRejection()
    {
        var (state, p) = Setup(); Vote(state, p, Answer.No, Now);
        QueueRules.RecordActivity(state, Voter.Id, p.Target.ActivityKey, null, false, Now.AddDays(-13));
        Evaluate(state, p, Now.AddDays(2)); Assert.Equal(ProposalStatus.Blocked, p.Status);
        Assert.Equal(Answer.No, QueueRules.Project(state, p, Voter.Id, Now.AddDays(2)).OwnAnswer);
        Assert.Equal(Now.AddDays(3), QueueRules.Project(state, p, Voter.Id, Now.AddDays(2)).OwnRejectionUntil);
    }

    [Fact] public void AccessRevocationStaleRevisionAndClaimsCannotBeBypassedByVoting()
    {
        var (state, p) = Setup();
        Assert.Throws<QueueException>(() => QueueRules.Consent(state, p.Id, Voter, p.Revision, QueueRules.Snapshot(state, p.Target, Voter.Id), Answer.No, false, Now));
        var revision = p.Revision; Vote(state, p, Answer.No, Now);
        Assert.Throws<QueueException>(() => QueueRules.Consent(state, p.Id, Voter, revision, QueueRules.Snapshot(state, p.Target, Voter.Id), Answer.Yes, true, Now));
        p.Claim = new(Guid.NewGuid(), Now, p.Target.Fingerprint, p.Revision); p.Status = ProposalStatus.Uncertain;
        var before = JsonSerializer.Serialize(p);
        Assert.Throws<QueueException>(() => Vote(state, p, Answer.Yes, Now));
        Evaluate(state, p, Now.AddDays(30)); Assert.Equal(before, JsonSerializer.Serialize(p));
    }

    [Theory] [InlineData(0)] [InlineData(366)]
    public void RejectInvalidRejectionBounds(int days)
    {
        var (state, _) = Setup(); Assert.Throws<QueueException>(() => QueueRules.UpdatePolicy(state, new Policy { RejectionDays = days }, 0));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void InterruptedMigrationRollsBackBeforeCommitOrFailsClosedAfterCommit(bool afterCommit)
    {
        var directory = Path.Combine(Path.GetTempPath(), "dq-rejection-fault-" + Guid.NewGuid().ToString("N"));
        try {
            Guid id;
            using (var seed = new AuthenticatedStore(directory))
                id = seed.Write(Guid.NewGuid(), "fixture", "Legacy", s => {
                    s.Schema = 2;
                    var p = QueueRulesTests.Propose(s);
                    p.Consents[Voter.Id] = new(Answer.No, QueueRules.Snapshot(s, p.Target, Voter.Id), Now);
                    return p.Id;
                });
            using (var interrupted = new AuthenticatedStore(directory, stage => {
                if (afterCommit && stage == "AppendCommitted") throw new IOException("synthetic migration interruption");
            })) {
                Assert.Throws<IOException>(() => interrupted.Write(Guid.NewGuid(), "migration", "BoundedRejectionV3", s => {
                    QueueMigrations.UpgradeToV3(s);
                    if (!afterCommit) throw new IOException("synthetic migration interruption");
                    return true;
                }));
            }
            if (afterCommit) {
                // Same established store contract: do not repair the seal or reset
                // the database to make a partial durable append appear accepted.
                Assert.Throws<IntegrityException>(() => new AuthenticatedStore(directory));
                Assert.True(File.Exists(Path.Combine(directory, "queue.sqlite3")));
            } else {
                using var retry = new AuthenticatedStore(directory);
                Assert.Equal(2, retry.Read().Schema);
                Assert.Null(QueueRules.Find(retry.Read(), id).Consents[Voter.Id].RejectionUntil);
                retry.Write(Guid.NewGuid(), "migration", "BoundedRejectionV3", s => { QueueMigrations.UpgradeToV3(s); return true; });
                Assert.Equal(3, retry.Read().Schema);
                Assert.Equal(Now.AddDays(30), QueueRules.Find(retry.Read(), id).Consents[Voter.Id].RejectionUntil);
            }
        } finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact] public void SyntheticLegacySchemaUpgradePreservesFloorsClaimsAndAnswersAcrossRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "dq-rejection-upgrade-" + Guid.NewGuid().ToString("N"));
        try {
            Guid id; Guid claimedId;
            using (var store = new AuthenticatedStore(directory)) {
                (id, claimedId) = store.Write(Guid.NewGuid(), "fixture", "Legacy", state => {
                    state.Schema = 2;
                    var p = QueueRulesTests.Propose(state); p.DelayFloorHours = 8760;
                    p.Consents[Voter.Id] = new(Answer.No, QueueRules.Snapshot(state, p.Target, Voter.Id), Now);
                    var claimed = QueueRulesTests.Propose(state, QueueRulesTests.Target with { Key = "other-media", ActivityKey = "movie:2" });
                    claimed.Claim = new(Guid.NewGuid(), Now, claimed.Target.Fingerprint, claimed.Revision); claimed.Status = ProposalStatus.Uncertain;
                    return (p.Id, claimed.Id);
                });
                store.Write(Guid.NewGuid(), "migration", "BoundedRejectionV3", state => { QueueMigrations.UpgradeToV3(state); return true; });
            }
            using var reopened = new AuthenticatedStore(directory); var state = reopened.Read();
            Assert.Equal(3, state.Schema); var p = QueueRules.Find(state, id);
            Assert.Equal(Now.AddDays(30), p.Consents[Voter.Id].RejectionUntil); Assert.Equal(8760, p.DelayFloorHours);
            Assert.Equal(Answer.No, p.Consents[Voter.Id].Answer);
            Assert.Equal(ProposalStatus.Uncertain, QueueRules.Find(state, claimedId).Status); Assert.NotNull(QueueRules.Find(state, claimedId).Claim);
        } finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
