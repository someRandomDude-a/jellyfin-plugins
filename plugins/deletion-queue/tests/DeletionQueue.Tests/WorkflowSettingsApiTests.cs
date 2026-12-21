using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.DeletionQueue;
using Jellyfin.Plugin.DeletionQueue.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeletionQueue.Tests;

public sealed class WorkflowSettingsApiTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "dq-workflow-api-" + Guid.NewGuid().ToString("N"));
    private readonly User user = new("synthetic-admin", "synthetic-auth", "synthetic-reset") { Id = Guid.NewGuid() };
    private readonly QueueRuntime runtime;
    private readonly WorkflowSettingsController controller;
    private readonly MediaPresentationController presets;
    private readonly QueueController queue;
    private bool administrator = true;
    private bool enabled = true;
    private static T Fake<T>(Func<MethodInfo, object?[], object?> call) where T : class
    { var result = DispatchProxy.Create<T, ArrConnectionsApiTests.Proxy>(); ((ArrConnectionsApiTests.Proxy)(object)result).Call = call; return result; }

    public WorkflowSettingsApiTests()
    {
        var paths = Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? root : throw new NotSupportedException(m.Name));
        runtime = new(paths, NullLogger<QueueRuntime>.Instance, TimeProvider.System);
        var users = Fake<IUserManager>((m, _) => m.Name switch {
            "GetUserById" => user,
            "GetUsers" => new[] { user },
            "GetUserDto" => new UserDto { Id = user.Id, Policy = new UserPolicy { IsDisabled = !enabled, IsAdministrator = administrator } },
            _ => throw new NotSupportedException(m.Name)
        });
        var http = new DefaultHttpContext(); http.Request.Scheme = "http"; http.Request.Host = new("localhost", 8096);
        http.User = new(new ClaimsIdentity([new("Jellyfin-UserId", user.Id.ToString("D")), new("Jellyfin-IsApiKey", "false")], "synthetic"));
        controller = new(runtime, new(users), users, null!, TimeProvider.System) { ControllerContext = new() { HttpContext = http } };
        presets = new(runtime, new(users), null!, null!) { ControllerContext = controller.ControllerContext };
        var library = Fake<ILibraryManager>((_, _) => null);
        queue = new(runtime, new(users), new(library, users, runtime, null!, null!), users, null!, TimeProvider.System, null!)
            { ControllerContext = controller.ControllerContext };
    }

    [Fact]
    public async Task ImmediateActionsRequireConfirmationAndCurrentAdministrator()
    {
        var id = Guid.NewGuid();
        Task<IActionResult> Advance(bool confirmed) => queue.Advance(id, new(Guid.NewGuid(), 1, "fixture", confirmed), null!, null!, default);
        Task<IActionResult> Remove(bool confirmed) => queue.RemoveNow(id, new(Guid.NewGuid(), 1, "fixture", confirmed), null!, default);
        Assert.Equal("ConfirmationRequired", (await Assert.ThrowsAsync<QueueException>(() => Advance(false))).Code);
        Assert.Equal("ConfirmationRequired", (await Assert.ThrowsAsync<QueueException>(() => Remove(false))).Code);
        administrator = false;
        Assert.Equal("AccessDenied", (await Assert.ThrowsAsync<QueueException>(() => Advance(true))).Code);
        Assert.Equal("AccessDenied", (await Assert.ThrowsAsync<QueueException>(() => Remove(true))).Code);
    }

    [Fact]
    public void RequestPagesFilterBeforePagingSoClosedHistoryCannotHideActiveWork()
    {
        var activeId = runtime.Write(Guid.NewGuid(), "fixture", "Seed", state =>
        {
            var active = QueueRulesTests.Propose(state);
            for (var i = 0; i < 201; i++)
                state.Proposals.Add(new() { Id = Guid.NewGuid(), Target = QueueRulesTests.Target,
                    CreatedAt = active.CreatedAt.AddMinutes(i + 1), Status = ProposalStatus.Cancelled, ClosedAt = active.CreatedAt.AddDays(1) });
            return active.Id;
        });
        JsonElement Page(string view, int skip) => JsonSerializer.SerializeToElement(
            Assert.IsType<OkObjectResult>(queue.AdminRequests(view, skip, 25)).Value);
        var active = Page("active", 0);
        Assert.Equal(activeId, active.GetProperty("Proposals")[0].GetProperty("Id").GetGuid());
        Assert.False(active.GetProperty("More").GetBoolean());
        var automatic = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(queue.AdminRequests(source: "automatic")).Value);
        Assert.Equal(0, automatic.GetProperty("Proposals").GetArrayLength());
        Assert.Equal("InvalidPagination", Assert.Throws<QueueException>(() => queue.AdminRequests(source: "other")).Code);
        var history = Page("closed", 200);
        Assert.Equal(1, history.GetProperty("Proposals").GetArrayLength());
        Assert.False(history.GetProperty("More").GetBoolean());
        Assert.True(Page("closed", 0).GetProperty("More").GetBoolean());
        Assert.Equal("InvalidPagination", Assert.Throws<QueueException>(() => queue.AdminRequests(take: 501)).Code);
        administrator = false;
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => queue.AdminRequests()).Code);
    }

    [Fact]
    public void RemovalPauseAndSeerrRemovalRequireCurrentNativeAuthorityOriginAndRevision()
    {
        runtime.Write(Guid.NewGuid(), "fixture", "Seed", state =>
        {
            state.Seerr = new() { BaseUrl = "https://seerr.example.test", ApiKey = "fixture-key", Revision = 3 };
            return true;
        });
        var revision = runtime.Read().Policy.Revision;
        var pause = new RemovalPauseBody(Guid.NewGuid(), revision, true);
        var disconnect = new RevisionBody(Guid.NewGuid(), 3);
        administrator = false;
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => queue.RemovalPause(pause)).Code);
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => queue.RemoveSeerr(disconnect)).Code);
        administrator = true;
        queue.Request.Headers.Origin = "https://other.example.test";
        Assert.Equal("OriginRejected", Assert.Throws<QueueException>(() => queue.RemovalPause(pause)).Code);
        Assert.Equal("OriginRejected", Assert.Throws<QueueException>(() => queue.RemoveSeerr(disconnect)).Code);
        queue.Request.Headers.Remove("Origin");
        Assert.Equal("RevisionChanged", Assert.Throws<QueueException>(() => queue.RemoveSeerr(disconnect with { Revision = 2 })).Code);
        Assert.IsType<NoContentResult>(queue.RemovalPause(pause));
        Assert.True(runtime.Read().Policy.Suspended);
        Assert.Equal("RevisionChanged", Assert.Throws<QueueException>(() =>
            queue.RemovalPause(new(Guid.NewGuid(), revision, false))).Code);
        Assert.IsType<NoContentResult>(queue.RemoveSeerr(disconnect));
        var current = runtime.Read();
        Assert.Empty(current.Seerr.BaseUrl);
        Assert.Empty(current.Seerr.ApiKey);
        Assert.Equal(4, current.Seerr.Revision);
        Assert.False(current.Arr.Radarr.EffectsEnabled);
        Assert.False(current.Arr.Sonarr.EffectsEnabled);
    }

    [Fact]
    public void SavesRequireConfirmationRevisionAndLeaveLivePolicyUntouched()
    {
        var state = runtime.Read(); var policy = JsonSerializer.Serialize(state.Policy);
        var config = state.RuleWorkflows!.WithGraphs(state.RequestWorkflows);
        var change = new SaveRuleWorkflows(Guid.NewGuid(), config.Revision, config.Manual, [], [], [], false);
        Assert.Equal("WorkflowConfirmationRequired", Assert.Throws<QueueException>(() => controller.SaveRules(change)).Code);
        controller.SaveRules(change with { ConfirmChanges = true });
        Assert.Equal(1, runtime.Read().RuleWorkflows!.Revision);
        Assert.Equal(policy, JsonSerializer.Serialize(runtime.Read().Policy));
        Assert.Equal("RevisionChanged", Assert.Throws<QueueException>(() =>
            controller.SaveRules(change with { CommandId = Guid.NewGuid(), ConfirmChanges = true })).Code);
    }

    [Fact]
    public void ContributionPrioritiesHaveManualFirstDefaultsAndPersistOnlyValidConfirmedAdministratorChanges()
    {
        var state = runtime.Read();
        var config = state.RuleWorkflows!.WithGraphs(state.RequestWorkflows);
        Assert.Equal(100, config.Manual[0].RequestPriority);
        var automatic = new AutomaticRuleWorkflow("fixture", true, 200, WorkflowPresets.EmptyHandler());
        var change = new SaveRuleWorkflows(Guid.NewGuid(), config.Revision,
            [config.Manual[0] with { RequestPriority = 50 }], [automatic], [], [], false);
        Assert.Throws<QueueException>(() => controller.SaveRules(change));
        Assert.Equal(100, runtime.Read().RuleWorkflows!.Manual[0].RequestPriority);
        controller.SaveRules(change with { ConfirmChanges = true });
        var saved = runtime.Read().RuleWorkflows!;
        Assert.Equal(50, saved.Manual[0].RequestPriority); Assert.Equal(200, saved.Automatic[0].Priority);
        Assert.Null(saved.Manual[0].Graph); // A priority edit keeps the immutable published graph reference.
        var before = JsonSerializer.Serialize(saved);
        var invalid = change with { CommandId = Guid.NewGuid(), Revision = saved.Revision,
            Manual = [], Automatic = [automatic with { Priority = int.MaxValue }], ConfirmChanges = true };
        Assert.Throws<QueueException>(() => controller.SaveRules(invalid));
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read().RuleWorkflows));
        administrator = false;
        Assert.Throws<QueueException>(() => controller.SaveRules(invalid));
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read().RuleWorkflows));
    }

    [Fact]
    public void PreviewAndImportExportArePureAndDoNotCommitNotificationsOrState()
    {
        var before = JsonSerializer.Serialize(runtime.Read()); var history = runtime.History().Count;
        var graph = new WorkflowGraph(1,
            [new("start", WorkflowNodeKind.Start), new("users", WorkflowNodeKind.Users) { Users = [user.Id] }, new("consent", WorkflowNodeKind.Consent)],
            [new("start", "out", "consent", "request"), new("users", "users", "consent", "users")]);
        var preview = Assert.IsType<OkObjectResult>(controller.Preview(new(graph, null)));
        Assert.Contains("previewOnly", JsonSerializer.Serialize(preview.Value));
        var document = WorkflowDocuments.Export(new("test", "Test", true, graph), false);
        var import = Assert.IsType<OkObjectResult>(controller.Import(new(JsonSerializer.Serialize(document))));
        Assert.Contains("false", JsonSerializer.Serialize(import.Value));
        controller.Export(new(document.Handler, false));
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read())); Assert.Equal(history, runtime.History().Count);
    }

    [Fact]
    public void RuleSavesAndPreviewsNamedArtworkWireBeforeDesignReferencesIt()
    {
        runtime.Write(Guid.NewGuid(), "fixture", "Seed preset", state =>
        {
            state.Presentation.Settings = new() { ArtworkPresets = [new("fixture", "Fixture artwork", new(), new(), [])] };
            return true;
        });
        var graph = new WorkflowGraph(1,
            [new("start", WorkflowNodeKind.Start), new("score", WorkflowNodeKind.Literal) { FactType = WorkflowValueKind.Number, Number = 42 },
             new("art", WorkflowNodeKind.Action) { ActionKind = WorkflowActionKind.UpdateArtwork,
                 PresetId = "fixture", ArtworkInputs = [new("score", WorkflowValueKind.Number)] }],
            [new("start", "out", "art", "in"), new("score", "value", "art", "value-score")]);
        var config = runtime.Read().RuleWorkflows!;
        Assert.IsType<OkObjectResult>(controller.SaveRules(new(Guid.NewGuid(), config.Revision,
            [config.Manual[0] with { Graph = graph }], [], [], [], true)));
        var saved = runtime.Read().RuleWorkflows!.Manual[0].Graph!;
        var preview = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(controller.Preview(new(saved, null))).Value);
        Assert.Equal("42", preview.GetProperty("report").GetProperty("presentationActions")[0].GetProperty("ArtworkValues").GetProperty("score").GetString());
    }

    [Fact]
    public void WorkflowBundlesAndBlocksValidateWithoutActivatingRoutesOrChangingSavedState()
    {
        var before = JsonSerializer.Serialize(runtime.Read());
        var starter = WorkflowPresets.EmptyHandler();
        var original = new RequestHandler("fixture", "Fixture handler", true, starter);
        var handlers = new HandlerDocument(1, "deletion-requests-handlers", [original]);
        var handler = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(controller.ImportHandlers(
            new(JsonSerializer.Serialize(handlers)))).Value).GetProperty("handlers")[0];
        Assert.False(handler.GetProperty("Enabled").GetBoolean());
        Assert.NotEqual(original.Id, handler.GetProperty("Id").GetString());

        var entry = new ManualEntryPoint("fixture", original.Id, EntryPointKind.Property, 5)
        { Property = "non-administrator", Authority = ProposalAuthority.AnyAccessibleItem };
        var entries = new EntryDocument(1, "deletion-requests-manual", [entry]);
        var imported = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(controller.ImportEntries(
            new(JsonSerializer.Serialize(entries)))).Value).GetProperty("entryPoints")[0];
        Assert.False(imported.GetProperty("Enabled").GetBoolean());
        Assert.NotEqual(entry.Id, imported.GetProperty("Id").GetString());
        Assert.Equal(entry.HandlerId, imported.GetProperty("HandlerId").GetString());

        Assert.IsType<OkObjectResult>(controller.ImportBlocks(new(JsonSerializer.Serialize(starter))));
        var dangling = starter with { Nodes = [starter.Nodes[1]] };
        Assert.Equal("InvalidWorkflowWire", Assert.Throws<QueueException>(() => controller.ImportBlocks(
            new(JsonSerializer.Serialize(dangling)))).Code);
        Assert.Equal("AmbiguousWorkflowDocument", Assert.Throws<QueueException>(() => controller.ImportEntries(
            new("""{"version":1,"Version":2,"format":"deletion-requests-manual","entryPoints":[]}"""))).Code);
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read()));
    }

    [Theory]
    [InlineData("11111111-1111-4111-8111-111111111111")]
    [InlineData("11111111111141118111111111111111")]
    public void PresetImportValidatesBothLayoutsAndNativeCollectionIdentifiersWithoutSaving(string collectionId)
    {
        const string document = """
            {"version":1,"format":"deletion-requests-presets","artworkPresets":[
              {"id":"fixture-artwork","name":"Synthetic artwork",
               "portrait":{"text":"{title} · {score}","position":"bottom","bandHeight":0.16,"fontSize":0.055,
                           "foreground":"#FFFFFF","background":"#242424","opacity":220},
               "landscape":{"text":"{title} · {score}","position":"bottom","bandHeight":0.16,"fontSize":0.055,
                             "foreground":"#FFFFFF","background":"#242424","opacity":220},
               "inputs":[{"name":"score","type":"Number"}]}],
             "collectionPresets":[{"id":"fixture-collection","name":"Synthetic collection","collectionId":"COLLECTION_ID"}]}
            """;
        var before = JsonSerializer.Serialize(runtime.Read().Presentation);
        var source = document.Replace("COLLECTION_ID", collectionId, StringComparison.Ordinal);
        var imported = Assert.IsType<PresetDocument>(Assert.IsType<OkObjectResult>(presets.Import(new(source))).Value);
        Assert.Equal(WorkflowValueKind.Number, imported.ArtworkPresets!.Single().Inputs.Single().Type);
        Assert.Equal(Guid.Parse(collectionId), Assert.Single(imported.CollectionPresets!).CollectionId);
        var invalid = source.Replace("\"name\":\"score\"", "\"name\":\"other\"", StringComparison.Ordinal);
        Assert.Equal("ArtworkInputsChanged", Assert.Throws<QueueException>(() => presets.Import(new(invalid))).Code);
        Assert.Equal(before, JsonSerializer.Serialize(runtime.Read().Presentation));
    }

    [Fact]
    public void EveryOperationRechecksNativeRoleSessionAndMutationOrigin()
    {
        var config = runtime.Read().RequestWorkflows!;
        var change = new SaveRuleWorkflows(Guid.NewGuid(), 0, [], [], [], [], true);
        administrator = false;
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => controller.Get()).Code);
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => controller.SaveRules(change)).Code);
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => controller.Import(new("{}"))).Code);
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => controller.Export(new(config.Handlers[0], false))).Code);
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => controller.Preview(new(config.Handlers[0].Graph, null))).Code);
        administrator = true; enabled = false;
        Assert.Equal("AccessDenied", Assert.Throws<QueueException>(() => controller.Get()).Code);
        enabled = true; controller.Request.Headers.Origin = "https://other.example.test";
        Assert.Equal("OriginRejected", Assert.Throws<QueueException>(() => controller.SaveRules(change)).Code);
        Assert.Equal("OriginRejected", Assert.Throws<QueueException>(() => controller.Import(new("{}"))).Code);
        Assert.Equal("OriginRejected", Assert.Throws<QueueException>(() => controller.ImportHandlers(new("{}"))).Code);
        Assert.Equal("OriginRejected", Assert.Throws<QueueException>(() => controller.ImportEntries(new("{}"))).Code);
        Assert.Equal("OriginRejected", Assert.Throws<QueueException>(() => controller.ImportBlocks(new("{}"))).Code);
        Assert.Equal("OriginRejected", Assert.Throws<QueueException>(() => controller.Export(new(config.Handlers[0], false))).Code);
        Assert.Equal("OriginRejected", Assert.Throws<QueueException>(() => controller.Preview(new(config.Handlers[0].Graph, null))).Code);
        controller.Request.Headers.Remove("Origin");
        controller.HttpContext.User = new(new ClaimsIdentity([new("Jellyfin-UserId", user.Id.ToString("D")), new("Jellyfin-IsApiKey", "true")], "synthetic"));
        Assert.Equal("UserSessionRequired", Assert.Throws<QueueException>(() => controller.Get()).Code);
    }

    public void Dispose() { runtime.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}
