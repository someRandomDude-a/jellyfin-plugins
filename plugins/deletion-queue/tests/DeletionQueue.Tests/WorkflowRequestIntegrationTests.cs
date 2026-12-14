using System.Reflection;
using System.Text.Json;
using AccountHub.Api;
using AccountHub.Notifications;
using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.DeletionQueue;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Users;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeletionQueue.Tests;

// Real authenticated Queue storage and real Notifications intake/receipts. Native
// accounts/library are isolated fakes; this is not installed/provider/UI evidence.
public sealed class WorkflowRequestIntegrationTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2026-11-12T00:00:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private static T Fake<T>(Func<MethodInfo, object?[], object?> call) where T : class
    { var value = DispatchProxy.Create<T, ArrConnectionsApiTests.Proxy>(); ((ArrConnectionsApiTests.Proxy)(object)value).Call = call; return value; }

    private sealed class Fixture : IDisposable, INotificationHost
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "opencode", "workflow-request-" + Guid.NewGuid().ToString("N"));
        private readonly ServiceProvider services;
        private readonly IApplicationPaths paths;
        private readonly IUserManager users;
        private readonly ILibraryManager library;
        public readonly Clock Time = new();
        public readonly User Alice = new("synthetic-alice", "auth", "reset") { Id = Guid.NewGuid() };
        public readonly User Bob = new("synthetic-bob", "auth", "reset") { Id = Guid.NewGuid() };
        public readonly HashSet<Guid> Hidden = [];
        public readonly HashSet<Guid> Disabled = [];
        public readonly HashSet<Guid> Administrators = [];
        public QueueRuntime Runtime = null!;
        public RequestWorkflowService Workflows = null!;
        public NotificationCommands Commands = null!;
        public WorkflowInboxDispatcher Dispatcher = null!;
        public readonly NotificationStore Inbox;
        public readonly NotificationService Notifications;
        public int Publishes;
        public bool LosePublicationAck;
        public Action? AfterPublication;
        public Guid Request;
        public TargetResolver Targets = null!;
        public LiveIdentity Identity;

        public Fixture(bool twoUsers = false, int reminders = 0)
        {
            paths = Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? root : throw new NotSupportedException(m.Name));
            users = Fake<IUserManager>((m, a) => m.Name switch
            {
                "GetUserById" => new[] { Alice, Bob }.SingleOrDefault(u => u.Id == (Guid)a[0]!),
                "GetUserDto" => new UserDto { Id = ((User)a[0]!).Id, Policy = new UserPolicy { IsDisabled = Disabled.Contains(((User)a[0]!).Id), IsAdministrator = Administrators.Contains(((User)a[0]!).Id) } },
                "GetUsers" => new[] { Alice, Bob },
                _ => throw new NotSupportedException(m.Name)
            });
            library = Fake<ILibraryManager>((m, a) => m.Name == "GetItemById" && !a.OfType<User>().Any(u => Hidden.Contains(u.Id))
                ? new Movie { Id = a.OfType<Guid>().First(), Name = "Synthetic film" } : null);
            Identity = new(users);
            var options = new NotificationOptions { DatabasePath = Path.Combine(root, "notifications", "inbox.db") };
            Inbox = new(options, DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "notification-keys"))), Time);
            Notifications = new(Inbox, this, options);
            var collection = new ServiceCollection();
            collection.AddKeyedSingleton<Func<bool>>(NotificationIntegration.OwnerKey, (_, _) => () => true);
            collection.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(NotificationIntegration.ServiceKey, (_, _) => async (json, ct) =>
            {
                using var message = JsonDocument.Parse(json);
                var publication = message.RootElement.GetProperty("operation").GetString() == "notifications.publish";
                if (publication) Publishes++;
                var result = await Notifications.DispatchAsync(json, ct);
                if (publication) { AfterPublication?.Invoke(); if (LosePublicationAck) throw new IOException("Synthetic lost local acknowledgment"); }
                return result;
            });
            collection.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(NotificationIntegration.InboxReceiptKey, (_, _) => Notifications.InboxReceiptAsync);
            services = collection.BuildServiceProvider();
            OpenRuntime();
            Request = Create(Graph(twoUsers ? [Alice.Id, Bob.Id] : [Alice.Id], reminders));
        }

        public WorkflowGraph Graph(Guid[] recipients, int reminders = 0) => new(1,
            [new("start", WorkflowNodeKind.Start), new("users", WorkflowNodeKind.Users) { Users = recipients },
             new("consent", WorkflowNodeKind.Consent) { Text = "Synthetic consent request" }, new("wait", WorkflowNodeKind.Wait),
             .. Enumerable.Range(0, reminders).Select(i => new WorkflowNode("notice-" + i, WorkflowNodeKind.Notification) { ConsentBlockId = "consent", Text = "Explicit synthetic notice " + i })],
            [new("start", "out", "consent", "request"), new("users", "users", "consent", "users"), new("start", "out", "wait", "in"),
             .. Enumerable.Range(0, reminders).SelectMany(i => new WorkflowWire[] { new("start", "out", "notice-" + i, "request"), new("users", "users", "notice-" + i, "users") })]);

        private void OpenRuntime()
        {
            Runtime = new(paths, NullLogger<QueueRuntime>.Instance, Time);
            Targets = new(library, users, Runtime, null!, null!);
            Workflows = new(Identity, Targets, Time);
            Commands = new(Runtime, Targets, Identity, Time, Workflows);
            Dispatcher = new(Runtime, Workflows, new(services), Time);
        }
        public void Restart() { Runtime.Dispose(); OpenRuntime(); }
        public Guid Create(WorkflowGraph graph) => Runtime.Write(Guid.NewGuid(), "fixture", "FixtureRequest", state =>
        {
            state.RuleWorkflows = state.RuleWorkflows! with { Manual = [] };
            SetHistoricalGraph(state, graph);
            var id = Guid.NewGuid();
            var p = new Proposal { Id = id, OwnerId = Alice.Id, CreatedAt = Time.Now,
                Target = new("movie:" + id, "movie:" + id, id.ToString("N"), Guid.NewGuid(), "Synthetic film", MediaKind.Movie, 1, false, true, true, true) };
            state.Proposals.Add(p); RequestWorkflowRules.Bind(state, p, "test", null, Time.Now); Workflows.Evaluate(state, p); return id;
        });
        public Proposal Proposal => QueueRules.Find(Runtime.Read(), Request);
        public WorkflowNotificationIntent Notice(Guid user) => Proposal.Workflow!.Runtime.Notifications.Values.First(n => n.UserId == user);
        public (Answer? Answer, int NotificationCount, DateTimeOffset? SeenAt) Recipient(Guid user)
        {
            var runtime = Proposal.Workflow!.Runtime;
            var recipient = runtime.Consents["consent"].Recipients[user];
            var receipts = runtime.Notifications.Values.Where(n => n.ConsentBlockId == "consent" && n.UserId == user &&
                n.ConsentScopeFingerprint == recipient.ScopeFingerprint && n.InboxCreatedAt is not null).ToArray();
            return (recipient.Answer, receipts.Length, receipts.Min(n => n.SeenAt));
        }
        public void SetGraph(WorkflowGraph graph) => Runtime.Write(Guid.NewGuid(), "fixture", "RequestWorkflowsChanged", state =>
        { SetHistoricalGraph(state, graph); return true; });
        public static void SetHistoricalGraph(QueueState state, WorkflowGraph graph)
        {
            var published = state.RequestWorkflows!;
            published.Handlers = [.. published.Handlers.Where(handler => handler.Id != "test"), new("test", "Published workflow", true, graph)];
            published.Revision++;
        }
        public void Evaluate() => Runtime.Write(Guid.NewGuid(), "fixture", "FixtureEvaluation", state => { Workflows.Evaluate(state, QueueRules.Find(state, Request)); return true; });
        public Jellyfin.Plugin.DeletionQueue.Api.WorkflowSettingsController PreviewController()
        {
            Administrators.Add(Alice.Id);
            var http = new DefaultHttpContext(); http.Request.Scheme = "http"; http.Request.Host = new("localhost", 8096);
            http.User = new(new System.Security.Claims.ClaimsIdentity([new("Jellyfin-UserId", Alice.Id.ToString("D")), new("Jellyfin-IsApiKey", "false")], "fixture"));
            return new(Runtime, Identity, users, Targets, Time, Workflows) { ControllerContext = new() { HttpContext = http } };
        }
        public Jellyfin.Plugin.DeletionQueue.Api.QueueController QueueController() =>
            new(Runtime, Identity, Targets, users, null!, Time, null!) { ControllerContext = PreviewController().ControllerContext };
        public NotificationEvent Event(Guid user) => Assert.Single(Inbox.Inbox(user, 0, 100, "deletion-queue", false)).Event;
        public async Task<NotificationCommand[]> Controls(Guid user, NotificationEvent? entry = null) =>
            JsonSerializer.Deserialize<NotificationCommand[]>(await Commands.DispatchAsync(user, Contract.Serialize(entry ?? Event(user)), null, default), Contract.Json)!;
        public async Task Respond(Guid user, string action, NotificationEvent? entry = null)
        {
            entry ??= Event(user); var command = Assert.Single(await Controls(user, entry), c => c.Id == action);
            await Commands.DispatchAsync(user, Contract.Serialize(entry), Contract.Serialize(new NotificationCommandRequest(action, Guid.NewGuid(), command.Revision, command.Snapshot)), default);
        }
        public IReadOnlyList<NotificationRegistration> NotificationRegistrations => [new("deletion-queue", "1", [
            new("proposal.workflow", "Workflow requests", "Request handler notice", "explicit-users", new(), []) { Commands = ["allow", "keep"] }
        ]) { RequireAccess = true }];
        public Task<Guid?> CurrentUserAsync(HttpContext context, CancellationToken ct) => Task.FromResult<Guid?>(null);
        public Task<bool> IsAdministratorAsync(Guid userId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> UserExistsAsync(Guid userId, CancellationToken ct) => Task.FromResult(Identity.Account(userId).Enabled);
        public Task<IReadOnlyList<Guid>> AdministratorsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>([]);
        public Task AuthorizeManagementAsync(HttpContext context, bool configurationWrite, CancellationToken ct) => throw new NotSupportedException();
        public Task AuthorizeAuditAsync(HttpContext context, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> DiscordLinkAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<object> AppendAuditAsync(AuditEvent entry, CancellationToken ct) => Task.FromResult<object>(new { });
        public Task<object> ExportAuditAsync(string format, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> CanAccessNotificationAsync(Guid user, NotificationEvent entry, CancellationToken ct)
        {
            var state = Runtime.Read();
            var p = state.Proposals.SingleOrDefault(p => entry.Metadata?.GetValueOrDefault("proposalId") == p.Id.ToString("D"));
            var intent = p?.Workflow?.Runtime.Notifications.GetValueOrDefault(entry.EventId.ToString("D"));
            return Task.FromResult(p is not null && intent is not null && intent.UserId == user && Workflows.RecipientCurrent(state, p, intent));
        }
        public void Dispose() { Runtime.Dispose(); services.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PersistedIntentRealInboxAndNativeAnswersAreOneScopedWorkflow()
    {
        using var f = new Fixture(); Assert.Equal(0, f.Recipient(f.Alice.Id).NotificationCount);
        await f.Dispatcher.DeliverAsync(default);
        Assert.Equal(1, f.Recipient(f.Alice.Id).NotificationCount); Assert.Null(f.Recipient(f.Alice.Id).Answer);
        Assert.Equal(new[] { "allow", "keep" }, (await f.Controls(f.Alice.Id)).Select(c => c.Id));
        await f.Respond(f.Alice.Id, "keep"); Assert.Equal(Answer.No, f.Recipient(f.Alice.Id).Answer);
        Assert.False(f.Proposal.Terminal); Assert.Empty(f.Proposal.Consents); // Keep follows the graph, not legacy cancellation/consent.
        await f.Respond(f.Alice.Id, "allow"); Assert.Equal(Answer.Yes, f.Recipient(f.Alice.Id).Answer);
        Assert.Null(f.Proposal.Claim);
        f.Restart(); Assert.Equal(Answer.Yes, f.Recipient(f.Alice.Id).Answer);
        await f.Dispatcher.DeliverAsync(default); Assert.Equal(1, f.Publishes); Assert.Equal(1, f.Recipient(f.Alice.Id).NotificationCount);
    }

    [Fact]
    public async Task SeenReceiptRecordsNativeViewWithoutConsentingOrRecreatingInbox()
    {
        using var f = new Fixture(); await f.Dispatcher.DeliverAsync(default);
        var row = Assert.Single(f.Inbox.Inbox(f.Alice.Id, 0, 100, null, false));
        f.Time.Now = f.Time.Now.AddMinutes(2); f.Inbox.Mark(f.Alice.Id, row.Id, false);
        await f.Dispatcher.DeliverAsync(default);
        Assert.Equal(f.Time.Now, f.Recipient(f.Alice.Id).SeenAt); Assert.Null(f.Recipient(f.Alice.Id).Answer);
        Assert.Equal(1, f.Recipient(f.Alice.Id).NotificationCount); Assert.Equal(1, f.Publishes);
    }

    [Fact]
    public async Task SuppressedInboxDoesNotIncrementAndRestorationUsesReadOnlyReceipt()
    {
        using var f = new Fixture(); f.Inbox.Preferences(f.Alice.Id, [new("deletion-queue", "*", "in-app", false)]);
        await f.Dispatcher.DeliverAsync(default);
        Assert.Equal(0, f.Recipient(f.Alice.Id).NotificationCount); Assert.Null(f.Notice(f.Alice.Id).InboxCreatedAt);
        Assert.NotNull(f.Notice(f.Alice.Id).PublishedAt);
        f.Time.Now = f.Time.Now.AddMinutes(2); f.Inbox.Preferences(f.Alice.Id, []);
        await f.Notifications.RestoreBlockedAsync(f.Alice.Id, default); await f.Dispatcher.DeliverAsync(default);
        Assert.Equal(1, f.Recipient(f.Alice.Id).NotificationCount); Assert.Equal(1, f.Publishes);
    }

    [Fact]
    public async Task LostAcknowledgmentAndRestartReconcileTheSameInboxWithoutAResend()
    {
        using var f = new Fixture(); f.LosePublicationAck = true;
        await f.Dispatcher.DeliverAsync(default); Assert.Equal(0, f.Recipient(f.Alice.Id).NotificationCount);
        Assert.Single(f.Inbox.Inbox(f.Alice.Id, 0, 100, null, false));
        f.Restart(); f.LosePublicationAck = false; f.Time.Now = f.Time.Now.AddMinutes(2);
        await f.Dispatcher.DeliverAsync(default); Assert.Equal(1, f.Recipient(f.Alice.Id).NotificationCount); Assert.Equal(1, f.Publishes);
    }

    [Fact]
    public async Task CrossRecipientCrossRequestStaleRevisionAndRevokedVisibilityCannotChangeAnswers()
    {
        using var f = new Fixture(twoUsers: true); await f.Dispatcher.DeliverAsync(default);
        var alice = f.Event(f.Alice.Id); var before = JsonSerializer.Serialize(f.Proposal.Workflow);
        await Assert.ThrowsAsync<QueueException>(() => f.Controls(f.Bob.Id, alice));
        Assert.Equal(before, JsonSerializer.Serialize(f.Proposal.Workflow));
        var control = Assert.Single(await f.Controls(f.Alice.Id), c => c.Id == "allow");
        await f.Respond(f.Bob.Id, "keep");
        await Assert.ThrowsAsync<QueueException>(() => f.Commands.DispatchAsync(f.Alice.Id, Contract.Serialize(alice), Contract.Serialize(new NotificationCommandRequest("allow", Guid.NewGuid(), control.Revision, control.Snapshot)), default));
        f.Hidden.Add(f.Alice.Id); await Assert.ThrowsAsync<QueueException>(() => f.Respond(f.Alice.Id, "allow", alice));
        Assert.Null(f.Recipient(f.Alice.Id).Answer); f.Hidden.Clear();
        var other = f.Create(f.Graph([f.Alice.Id, f.Bob.Id]));
        var forged = alice with { Metadata = new(alice.Metadata!) { ["proposalId"] = other.ToString("D") } };
        await Assert.ThrowsAsync<QueueException>(() => f.Controls(f.Alice.Id, forged));
    }

    [Fact]
    public async Task ClaimDuringInboxPublicationPreservesTheClaimAndNeverReopensActions()
    {
        using var f = new Fixture(); var claim = new ExecutionClaim(Guid.NewGuid(), f.Time.Now, f.Proposal.Target.Fingerprint, f.Proposal.Revision);
        f.AfterPublication = () => f.Runtime.Write(Guid.NewGuid(), "fixture", "FixtureClaim", state =>
        { var p = QueueRules.Find(state, f.Request); p.Claim = claim; p.Status = ProposalStatus.Uncertain; return true; });
        await f.Dispatcher.DeliverAsync(default); f.AfterPublication = null;
        Assert.Equal(claim, f.Proposal.Claim); Assert.Equal(0, f.Recipient(f.Alice.Id).NotificationCount);
        await f.Dispatcher.DeliverAsync(default); Assert.Equal(1, f.Publishes);
        Assert.Empty(await f.Controls(f.Alice.Id));
    }

    [Fact]
    public async Task ExplicitNotificationsCountDistinctInboxRowsAndWorkerBatchesAreBounded()
    {
        using var f = new Fixture(twoUsers: true, reminders: 11);
        await f.Dispatcher.DeliverAsync(default); Assert.Equal(20, f.Publishes);
        await f.Dispatcher.DeliverAsync(default); Assert.Equal(24, f.Publishes);
        Assert.Equal(12, f.Recipient(f.Alice.Id).NotificationCount); Assert.Equal(12, f.Recipient(f.Bob.Id).NotificationCount);
        Assert.Equal(12, f.Inbox.Inbox(f.Alice.Id, 0, 100, null, false).Count);
        Assert.Null(f.Recipient(f.Alice.Id).Answer); Assert.Null(f.Recipient(f.Bob.Id).Answer);
    }

    [Fact]
    public void MissingManualEntryDeniesCreationButCannotAssignAnOldRequestOrClearClaims()
    {
        using var f = new Fixture(); var state = f.Runtime.Read();
        Assert.False(RequestWorkflowRules.ManualAllowed(state, new(f.Alice.Id, true)));
        Assert.Equal("ManualEntryPointRequired", Assert.Throws<QueueException>(() => RequestWorkflowRules.ManualEntry(state, new(f.Alice.Id, true))).Code);
        Assert.Equal("WorkflowAlreadyBound", Assert.Throws<QueueException>(() => RequestWorkflowRules.Bind(state, QueueRules.Find(state, f.Request), "test", null, f.Time.Now)).Code);
        Assert.All(state.Proposals, p => Assert.Null(p.Claim));
    }

    [Fact]
    public async Task DisabledRecipientOrChangedHandlerScopeCannotUseEmptyInputsAsNotificationAuthority()
    {
        using var f = new Fixture(twoUsers: true); var fingerprint = f.Proposal.Workflow!.Runtime.ExecutionFingerprint;
        f.Disabled.Add(f.Bob.Id);
        f.Runtime.Write(Guid.NewGuid(), "fixture", "FixtureEvaluation", state => { f.Workflows.Evaluate(state, QueueRules.Find(state, f.Request)); return true; });
        Assert.Equal(fingerprint, f.Proposal.Workflow!.Runtime.ExecutionFingerprint); // Native evidence is not a graph edit.
        await f.Dispatcher.DeliverAsync(default); Assert.Equal(1, f.Publishes); Assert.Equal(0, f.Recipient(f.Bob.Id).NotificationCount);
        f.Disabled.Clear(); f.Time.Now = f.Time.Now.AddMinutes(2); await f.Dispatcher.DeliverAsync(default); Assert.Equal(2, f.Publishes);
        f.Runtime.Write(Guid.NewGuid(), "fixture", "FixtureGraphEdit", state =>
        {
            Fixture.SetHistoricalGraph(state, f.Graph([f.Bob.Id]));
            f.Workflows.Evaluate(state, QueueRules.Find(state, f.Request)); return true;
        });
        Assert.Empty(await f.Controls(f.Alice.Id)); Assert.Equal(1, f.Recipient(f.Alice.Id).NotificationCount);
        Assert.Null(f.Recipient(f.Alice.Id).Answer); Assert.Equal(1, f.Recipient(f.Bob.Id).NotificationCount);
    }

    [Fact]
    public void UnknownPersistedWorkflowVersionIsRejectedWithoutARepairOrPartialCommit()
    {
        using var f = new Fixture(); var before = JsonSerializer.Serialize(f.Proposal.Workflow);
        Assert.Equal("InvalidRequestWorkflowState", Assert.Throws<QueueException>(() => f.Runtime.Write(Guid.NewGuid(), "fixture", "FixtureFutureVersion", state =>
        { QueueRules.Find(state, f.Request).Workflow!.Version = 999; return true; })).Code);
        Assert.True(f.Runtime.Available); Assert.Equal(before, JsonSerializer.Serialize(f.Proposal.Workflow));
        f.Restart(); Assert.Equal(before, JsonSerializer.Serialize(f.Proposal.Workflow));
    }

    [Fact]
    public async Task PreviewCannotConsumeAPulseAndCommittedPulseIntentSurvivesUntilInboxCreation()
    {
        using var f = new Fixture(); await f.Dispatcher.DeliverAsync(default); var first = f.Event(f.Alice.Id);
        var graph = f.Graph([f.Alice.Id]);
        graph = graph with
        {
            Nodes = [.. graph.Nodes, new("pulse", WorkflowNodeKind.Decoder) { Number = 1 }, new("reminder", WorkflowNodeKind.Notification) { ConsentBlockId = "consent", Text = "Explicit pulse reminder" }],
            Wires = [.. graph.Wires, new("consent", "count", "pulse", "values"), new("pulse", "out", "reminder", "request"), new("pulse", "users", "reminder", "users")]
        };
        f.SetGraph(graph); var before = JsonSerializer.Serialize(f.Proposal.Workflow);
        var preview = f.PreviewController().Preview(new(graph, f.Request));
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(preview);
        Assert.Equal(before, JsonSerializer.Serialize(f.Proposal.Workflow));
        f.Evaluate(); Assert.NotEmpty(f.Proposal.Workflow!.Runtime.PulseLatches);
        var reminder = Assert.Single(f.Proposal.Workflow.Runtime.Notifications.Values, n => n.NodeId == "reminder");
        Assert.Null(reminder.InboxCreatedAt);
        f.Restart(); await f.Dispatcher.DeliverAsync(default);
        Assert.Equal(2, f.Publishes); Assert.Equal(2, f.Recipient(f.Alice.Id).NotificationCount);
        Assert.Equal(2, f.Inbox.Inbox(f.Alice.Id, 0, 100, null, false).Count);
        await f.Respond(f.Alice.Id, "keep", first); // Unrelated reminder did not invalidate the original consent notice.
        var second = f.Inbox.Inbox(f.Alice.Id, 0, 100, null, false).Single(row => row.Event.EventId == reminder.Id).Event;
        await f.Respond(f.Alice.Id, "allow", second); Assert.Equal(Answer.Yes, f.Recipient(f.Alice.Id).Answer);
        f.Evaluate(); await f.Dispatcher.DeliverAsync(default); Assert.Equal(2, f.Publishes);
    }

    [Fact]
    public async Task MissingManualEntryIsEnforcedAtCapabilitiesAndProposalBoundaryBeforeProviderReads()
    {
        using var f = new Fixture(); var api = f.QueueController();
        var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(api.Capabilities(f.Proposal.Target.JellyfinItemId));
        Assert.False(JsonSerializer.SerializeToElement(result.Value).GetProperty("CanPropose").GetBoolean());
        var error = await Assert.ThrowsAsync<QueueException>(() => api.Propose(new(Guid.NewGuid(), new(f.Proposal.Target.JellyfinItemId, null, false), new string('A', 64), new string('B', 64)), default, f.Workflows));
        Assert.Equal("ManualEntryPointRequired", error.Code); Assert.Single(f.Runtime.Read().Proposals);
    }

    [Fact]
    public async Task LegacyExecutionCannotClaimOrDispatchAWorkflowBoundRequestAndProjectionDoesNotInventStages()
    {
        using var f = new Fixture(twoUsers: true); var before = JsonSerializer.Serialize(f.Proposal.Workflow);
        var error = Assert.Throws<QueueException>(() => f.Runtime.Write(Guid.NewGuid(), "fixture", "FixtureAttemptedClaim", state =>
            QueueRules.Claim(state, f.Request, f.Proposal.Revision, new(true, true, true, true, true), f.Time.Now)));
        Assert.Equal("WorkflowExecutionNotReady", error.Code); Assert.Null(f.Proposal.Claim);
        var gateway = new SeerrExecutionGateway(f.Runtime, null!, f.Identity, null!, null!, f.Time, null!);
        Assert.Equal("WorkflowExecutionNotReady", (await Assert.ThrowsAsync<QueueException>(() => gateway.DeleteOnceAsync(f.Proposal, default))).Code);
        Assert.Equal(before, JsonSerializer.Serialize(f.Proposal.Workflow));
        var projection = QueueRules.Project(f.Runtime.Read(), f.Proposal, f.Alice.Id, f.Time.Now);
        Assert.Equal("Handler", projection.Stage); Assert.Equal("Published workflow", projection.HandlerName);
        Assert.False(projection.HandlerAuthorityIntegrated); Assert.Null(projection.ScheduledFor);
        Assert.Contains("not removal authority", projection.StatusHelp);
        Assert.DoesNotContain(projection.Timeline, stage => stage.Key is "approval" or "delay" && stage.State == "complete");
        Assert.DoesNotContain(f.Bob.Id.ToString("D"), JsonSerializer.Serialize(projection));
    }

    private static WorkflowGraph TerminalGraph(bool cancel) => new(1,
        [new("start", WorkflowNodeKind.Start), new("remove", WorkflowNodeKind.Remove),
         new("wait", WorkflowNodeKind.Wait), .. cancel ? new WorkflowNode[] { new("cancel", WorkflowNodeKind.Cancel) } : []],
        [new("start", "out", "remove", "in"), new("start", "out", "wait", "in"),
         .. cancel ? new WorkflowWire[] { new("start", "out", "cancel", "in") } : []]);

    [Fact]
    public async Task ExplicitCancelWinsOverRemoveAndWaitAndSurvivesRestartWithoutClearingHistory()
    {
        using var f = new Fixture(); await f.Dispatcher.DeliverAsync(default);
        var before = f.Proposal; var notices = JsonSerializer.Serialize(before.Workflow!.Runtime.Notifications);
        f.SetGraph(TerminalGraph(cancel: true)); f.Evaluate();
        var cancelled = f.Proposal;
        Assert.Equal(ProposalStatus.Cancelled, cancelled.Status); Assert.Equal("HandlerCancelled", cancelled.Reason);
        Assert.Equal(f.Time.Now, cancelled.ClosedAt); Assert.True(cancelled.Revision > before.Revision);
        Assert.Null(cancelled.Claim); Assert.Null(cancelled.FilesDeletedAt);
        Assert.Equal(notices, JsonSerializer.Serialize(cancelled.Workflow!.Runtime.Notifications));
        await f.Dispatcher.DeliverAsync(default); Assert.Equal(1, f.Publishes);
        f.Restart(); f.Evaluate();
        Assert.Equal(ProposalStatus.Cancelled, f.Proposal.Status);
        var projection = QueueRules.Project(f.Runtime.Read(), f.Proposal, f.Alice.Id, f.Time.Now);
        Assert.Equal("HandlerCancelled", projection.Reason); Assert.Equal("History", projection.Stage);
        Assert.Contains("handler", projection.StatusLabel, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(projection.Timeline, step => step.Key is "checks" or "delay" or "approval" or "confirmed");
    }

    [Fact]
    public void CancelPreviewIsPureAndRemoveRemainsFenced()
    {
        using var f = new Fixture(); var before = JsonSerializer.Serialize(f.Proposal);
        f.PreviewController().Preview(new(TerminalGraph(cancel: true), f.Request));
        Assert.Equal(before, JsonSerializer.Serialize(f.Proposal));
        f.SetGraph(TerminalGraph(cancel: false)); f.Evaluate();
        Assert.Equal(WorkflowOutcome.Remove, f.Proposal.Workflow!.Outcome);
        Assert.False(f.Proposal.Terminal); Assert.Null(f.Proposal.Claim);
        Assert.Equal("WorkflowExecutionNotReady", Assert.Throws<QueueException>(() => f.Runtime.Write(Guid.NewGuid(), "fixture", "AttemptedClaim", state =>
            QueueRules.Claim(state, f.Request, f.Proposal.Revision, new(true, true, true, true, true), f.Time.Now))).Code);
    }

    [Fact]
    public void CancelCannotCloseOrClearAnAlreadyClaimedUncertainRequest()
    {
        using var f = new Fixture(); f.SetGraph(TerminalGraph(cancel: true));
        f.Runtime.Write(Guid.NewGuid(), "fixture", "ClaimFixture", state =>
        {
            var p = QueueRules.Find(state, f.Request);
            p.Claim = new(Guid.NewGuid(), f.Time.Now, p.Target.Fingerprint, p.Revision);
            p.Status = ProposalStatus.Uncertain; return true;
        });
        var before = JsonSerializer.Serialize(f.Proposal);
        f.Evaluate(); f.Restart(); f.Evaluate();
        Assert.Equal(before, JsonSerializer.Serialize(f.Proposal));
        Assert.Equal("WorkflowNotMutable", Assert.Throws<QueueException>(() => RequestWorkflowRules.Cancel(f.Proposal, f.Time.Now)).Code);
    }

    [Fact]
    public void StaleAdvisoryCancelCannotCloseARequestWithoutFreshEvaluation()
    {
        using var f = new Fixture(); var p = f.Proposal;
        p.Workflow!.Outcome = WorkflowOutcome.Cancel; p.Workflow.EvaluatedAt = f.Time.Now.AddMinutes(-1);
        var before = JsonSerializer.Serialize(p);
        Assert.Equal("WorkflowNotMutable", Assert.Throws<QueueException>(() => RequestWorkflowRules.Cancel(p, f.Time.Now)).Code);
        Assert.Equal(before, JsonSerializer.Serialize(p));
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("hidden")]
    [InlineData("missing")]
    public void UnavailableViewersRetainActivityPlaybackAndConsentProtection(string unavailable)
    {
        using var f = new Fixture(); var state = f.Runtime.Read(); var p = QueueRules.Find(state, f.Request);
        var user = unavailable == "missing" ? Guid.NewGuid() : f.Bob.Id;
        if (unavailable == "disabled") f.Disabled.Add(user);
        if (unavailable == "hidden") f.Hidden.Add(user);
        state.Activity.Add(new() { UserId = user, Key = p.Target.ActivityKey, At = f.Time.Now, Sessions = ["synthetic"] });
        p.Consents[user] = new(Answer.Yes, QueueRules.Snapshot(state, p.Target, user), f.Time.Now);
        p.LastCheckedAt = f.Time.Now;
        p.LastCheckEvidence = new(true, true, true, true, true) { NativeHistoryVerified = true };
        var facts = f.Workflows.Context(state, p).Facts;
        Assert.False(facts["activity.inactive"].Boolean); Assert.False(facts["activity.playbackClear"].Boolean);
        Assert.False(facts["consent.satisfied"].Boolean);
        Assert.Contains(user, facts["request.requiredUsers"].Users);
        Assert.NotNull(facts["request.requiredUsers"].UnavailableReason);
    }

    [Fact]
    public void FreshApprovalFactRequiresCurrentNativeTargetAccess()
    {
        using var f = new Fixture(); f.Administrators.Add(f.Bob.Id);
        var state = f.Runtime.Read(); var p = QueueRules.Find(state, f.Request);
        Assert.False(f.Workflows.Context(state, p).Facts["approval.satisfied"].Boolean);
        p.AdministratorApproval = new(f.Bob.Id, QueueRules.AdministratorSnapshot(state, p), f.Time.Now);
        Assert.True(f.Workflows.Context(state, p).Facts["approval.satisfied"].Boolean);
        f.Hidden.Add(f.Bob.Id);
        Assert.False(f.Workflows.Context(state, p).Facts["approval.satisfied"].Boolean);
    }

    [Fact]
    public async Task UnavailableRecipientsCannotStarveIndependentIntentsAndRetrySchedulingDoesNotChangeAnswersOrLegacyNotices()
    {
        using var f = new Fixture(twoUsers: true, reminders: 20); f.Disabled.Add(f.Bob.Id);
        var notices = f.Runtime.Read().Notices.Count; var before = f.Proposal.Revision;
        for (var i = 0; i < 3; i++) await f.Dispatcher.DeliverAsync(default);
        Assert.Equal(21, f.Publishes); Assert.Equal(21, f.Recipient(f.Alice.Id).NotificationCount);
        Assert.Equal(0, f.Recipient(f.Bob.Id).NotificationCount); Assert.Null(f.Recipient(f.Bob.Id).Answer);
        Assert.Equal(notices, f.Runtime.Read().Notices.Count);
        Assert.Equal(before + 21, f.Proposal.Revision); // Only confirmed inbox creation advances visible state.
        Assert.All(f.Proposal.Workflow!.Runtime.Notifications.Values.Where(n => n.UserId == f.Bob.Id), n => Assert.NotNull(n.NextAttemptAt));
        await f.Dispatcher.DeliverAsync(default); Assert.Equal(21, f.Publishes);
        f.Restart(); f.Disabled.Clear(); f.Time.Now = f.Time.Now.AddMinutes(2);
        for (var i = 0; i < 3; i++) await f.Dispatcher.DeliverAsync(default);
        Assert.Equal(42, f.Publishes); Assert.Equal(21, f.Recipient(f.Bob.Id).NotificationCount);
    }
}
