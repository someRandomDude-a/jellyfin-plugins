using System.Reflection;
using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.DeletionQueue;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Users;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace DeletionQueue.Tests;

public sealed class MediaPresentationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "dq-art-test-" + Guid.NewGuid().ToString("N"));
    private readonly QueueRuntime runtime;
    private readonly Movie movie;
    private readonly BoxSet collection = new() { Id = Guid.NewGuid(), Name = "Existing collection" };
    private IEnumerable<Guid> members => collection.LinkedChildren.Select(child => child.ItemId!.Value);
    private readonly Guid proposal;
    private readonly string original;
    private readonly byte[] bytes;
    private readonly MediaPresentationService service;
    private bool collectionAvailable = true;
    private bool ownerDisabled;
    private int failImageSaves;
    private int imageSaves;
    private static T Fake<T>(Func<MethodInfo, object?[], object?> call) where T : class {
        var proxy = DispatchProxy.Create<T, ProductionGatewayTests.Proxy>(); ((ProductionGatewayTests.Proxy)(object)proxy).Call = call; return proxy;
    }
    public MediaPresentationTests() {
        Directory.CreateDirectory(root);
        var paths = Fake<IApplicationPaths>((m, _) => m.Name == "get_DataPath" ? root : throw new NotSupportedException());
        runtime = new(paths, NullLogger<QueueRuntime>.Instance, TimeProvider.System);
        var p = runtime.Write(Guid.NewGuid(), "fixture", "Seed", s => QueueRulesTests.Propose(s)); proposal = p.Id;
        original = Path.Combine(root, "poster.png");
        using (var bitmap = new SKBitmap(240, 360)) { using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.Navy); using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png, 100); bytes = data.ToArray(); }
        File.WriteAllBytes(original, bytes);
        movie = new() { Id = p.Target.JellyfinItemId, Name = p.Target.Title, ImageInfos = [new() { Path = original, Type = ImageType.Primary, DateModified = File.GetLastWriteTimeUtc(original) }] };
        var library = Fake<ILibraryManager>((m, a) => m.Name == "GetItemById" ? (Guid)a[0]! == movie.Id ? movie : (Guid)a[0]! == collection.Id && collectionAvailable ? collection : null : throw new NotSupportedException(m.Name));
        var manager = Fake<ICollectionManager>((m, a) => m.Name switch {
            "AddToCollectionAsync" => Add((IEnumerable<Guid>)a[1]!),
            "RemoveFromCollectionAsync" => Remove((IEnumerable<Guid>)a[1]!),
            _ => throw new NotSupportedException(m.Name)
        });
        var persistence = Fake<IItemPersistenceService>((m, _) => {
            if (m.Name != "SaveImagesAsync") throw new NotSupportedException(m.Name);
            imageSaves++;
            return failImageSaves-- > 0 ? Task.FromException(new IOException("Disposable save failure")) : Task.CompletedTask;
        });
        var owner = new User("fixture-owner", "auth", "reset") { Id = p.OwnerId };
        var users = Fake<IUserManager>((method, arguments) => method.Name switch {
            "GetUserById" => (Guid)arguments[0]! == owner.Id ? owner : null,
            "GetUserDto" => new UserDto { Policy = new UserPolicy { IsDisabled = ownerDisabled } },
            _ => throw new NotSupportedException(method.Name)
        });
        var targets = new TargetResolver(library, users, runtime, null!, null!);
        var identity = new LiveIdentity(users);
        service = new(runtime, library, manager, persistence, paths, new ArtworkRenderer(), TimeProvider.System,
            targets, identity, workflows: new(identity, targets, TimeProvider.System));
    }
    private Task Add(IEnumerable<Guid> ids)
    {
        collection.LinkedChildren = [.. collection.LinkedChildren, .. ids.Except(members).Select(id => new LinkedChild
            { ItemId = id, Type = MediaBrowser.Controller.Entities.LinkedChildType.Manual })];
        return Task.CompletedTask;
    }
    private Task Remove(IEnumerable<Guid> ids)
    {
        var removed = ids.ToHashSet();
        collection.LinkedChildren = collection.LinkedChildren.Where(child => !removed.Contains(child.ItemId!.Value)).ToArray();
        return Task.CompletedTask;
    }
    private void Undo() => runtime.Write(Guid.NewGuid(), "fixture", "Undo", s => { var p = QueueRules.Find(s, proposal); QueueRules.Undo(s, p.Id, p.OwnerId, p.Revision, DateTimeOffset.UtcNow); return true; });
    [Fact] public async Task OverlayAndCollectionAreReversibleWithoutTouchingOriginalBytesOrUnrelatedMembers() {
        var unrelated = Guid.NewGuid(); await Add([unrelated]);
        await service.SaveAsync(new(CollectionEnabled: true, CollectionId: collection.Id, OverlaysEnabled: true), () => {}, default);
        await service.SyncAsync(default);
        Assert.NotEqual(original, movie.PrimaryImagePath); Assert.Equal(bytes, File.ReadAllBytes(original)); Assert.Contains(movie.Id, members);
        var first = movie.PrimaryImagePath; await service.SyncAsync(default); Assert.Equal(first, movie.PrimaryImagePath);
        Undo(); await service.SyncAsync(default);
        Assert.Equal(original, movie.PrimaryImagePath); Assert.Equal(bytes, File.ReadAllBytes(original)); Assert.DoesNotContain(movie.Id, members); Assert.Contains(unrelated, members);
        Assert.Equal("restored", Assert.Single(runtime.Read().Presentation.Artwork).Value.Status);
    }
    [Fact] public async Task ExistingMembershipIsNotRemovedAndAdministratorArtworkIsNotOverwritten() {
        await Add([movie.Id]);
        await service.SaveAsync(new(CollectionEnabled: true, CollectionId: collection.Id, OverlaysEnabled: true), () => {}, default); await service.SyncAsync(default);
        var edited = Path.Combine(root, "admin.png"); File.WriteAllBytes(edited, bytes); movie.GetImageInfo(ImageType.Primary, 0).Path = edited;
        Undo(); await service.SyncAsync(default);
        Assert.Equal(edited, movie.PrimaryImagePath); Assert.Contains(movie.Id, members); Assert.Equal("conflict", Assert.Single(runtime.Read().Presentation.Artwork).Value.Status);
    }
    [Fact]
    public async Task LosingAnAutomaticMatchImmediatelyRestoresOwnedPresentationWhileTheRequestWaits()
    {
        var unrelated = Guid.NewGuid();
        await Add([unrelated]);
        await service.SaveAsync(new(CollectionEnabled: true, CollectionId: collection.Id, OverlaysEnabled: true), () => {}, default);
        runtime.Write(Guid.NewGuid(), "fixture", "AutomaticMatch", state =>
        {
            var request = QueueRules.Find(state, proposal);
            var now = DateTimeOffset.UtcNow;
            state.RuleWorkflows = state.RuleWorkflows! with { Automatic = [new("inactive", true, 0, WorkflowPresets.EmptyHandler())] };
            var binding = RuleWorkflows.BindingId(RequestContributionKind.Automatic, "inactive");
            var origin = new RequestContribution("automatic-inactive", RequestContributionKind.Automatic,
                request.OwnerId, binding, now) { RuleId = "inactive" };
            RequestWorkflowRules.Bind(state, request, binding, null, now, origin);
            RequestContributions.Add(state, request, origin);
            return true;
        });
        await service.SyncAsync(default);
        Assert.NotEqual(original, movie.PrimaryImagePath);
        Assert.Contains(movie.Id, members);

        runtime.Write(Guid.NewGuid(), "fixture", "RuleNoLongerMatches", state =>
        {
            var request = QueueRules.Find(state, proposal);
            state.ClockHealthy = true;
            RequestContributions.ObserveRules(state, request, request.Revision, 1,
                new Dictionary<string, (bool, int)> { ["inactive"] = (false, 30) }, DateTimeOffset.UtcNow);
            return true;
        });
        await service.SyncAsync(default);
        Assert.False(QueueRules.Find(runtime.Read(), proposal).Terminal);
        Assert.Equal(original, movie.PrimaryImagePath);
        Assert.Equal(bytes, File.ReadAllBytes(original));
        Assert.DoesNotContain(movie.Id, members);
        Assert.Contains(unrelated, members);
    }
    [Fact] public async Task PausingRestoresOwnedPresentationWithoutChangingTheOriginal()
    {
        await service.SaveAsync(new(CollectionEnabled: true, CollectionId: collection.Id, OverlaysEnabled: true), () => {}, default);
        await service.SyncAsync(default);
        Assert.NotEqual(original, movie.PrimaryImagePath);
        Assert.Contains(movie.Id, members);
        runtime.Write(Guid.NewGuid(), "fixture", "Pause", state =>
        {
            QueueRules.SetRemovalPaused(state, true, state.Policy.Revision);
            return true;
        });
        await service.SyncAsync(default);
        Assert.Equal(original, movie.PrimaryImagePath);
        Assert.Equal(bytes, File.ReadAllBytes(original));
        Assert.DoesNotContain(movie.Id, members);
    }

    [Fact] public async Task LargeArtworkCatalogPersistsAndDuplicateIdentifiersCannotReplaceIt()
    {
        var presets = Enumerable.Range(0, 75).Select(i => new ArtworkPreset("design"+i, "Design", new(), new(), [])).ToArray();
        var saved = await service.SaveAsync(new() { ArtworkPresets = presets }, () => {}, default);
        var invalid = saved with { ArtworkPresets = [..presets, presets[0]] };
        await Assert.ThrowsAsync<QueueException>(() => service.SaveAsync(invalid, () => {}, default));
        var retained = runtime.Read().Presentation.Settings;
        Assert.Equal(saved.Revision, retained.Revision);
        Assert.Equal(presets.Select(p=>p.Id), retained.ArtworkPresets!.Select(p=>p.Id));
    }

    [Fact] public async Task UnrelatedPresetEditsPreserveRuleIntentsButChangedTypesDoNot()
    {
        var template = new OverlayTemplate(Text: "{score}");
        var artwork = new ArtworkPreset("fixture", "Fixture design", template, template, [new("score", WorkflowValueKind.Number)]);
        var settings = await service.SaveAsync(new() { ArtworkPresets = [artwork] }, () => {}, default);
        var key = $"fixture:{movie.Id:N}";
        runtime.Write(Guid.NewGuid(), "fixture", "Seed rule selection", state =>
        {
            state.Presentation.RulePresentation = new() { [key] = new("fixture", movie.Id, Guid.NewGuid(), Guid.NewGuid(),
                1, settings.Revision, [new(WorkflowActionKind.UpdateArtwork, artwork.Id, new() { ["score"] = "42" })]) };
            return true;
        });
        settings = await service.SaveAsync(settings with { ArtworkPresets = [artwork, artwork with { Id = "other" }] }, () => {}, default);
        var retained = runtime.Read().Presentation.RulePresentation![key];
        Assert.Equal(settings.Revision, retained.PresetRevision);
        Assert.Equal("42", retained.Actions[0].Values!["score"]);
        var revised = await service.SaveAsync(settings with { ArtworkPresets = [artwork with { Inputs = [new("score", WorkflowValueKind.Text)] }] },
            () => {}, default);
        Assert.NotEqual(revised.Revision, runtime.Read().Presentation.RulePresentation![key].PresetRevision);
    }
    [Fact] public async Task MissingOriginalCanBeRestoredFromThePreservedBackup() {
        await service.SaveAsync(new(OverlaysEnabled: true), () => {}, default); await service.SyncAsync(default); File.Delete(original);
        Undo(); await service.SyncAsync(default);
        Assert.EndsWith(".png", movie.PrimaryImagePath); Assert.Equal(bytes, File.ReadAllBytes(movie.PrimaryImagePath));
    }
    [Fact] public async Task PreparedReceiptRecoversWithoutPaintingOverAnOverlay() {
        await service.SaveAsync(new(OverlaysEnabled: true), () => {}, default); await service.SyncAsync(default);
        var output = movie.PrimaryImagePath;
        runtime.Write(Guid.NewGuid(), "fixture", "Interrupted", s => { foreach (var r in s.Presentation.Artwork.Values) r.Status = "prepared"; return true; });
        movie.GetImageInfo(ImageType.Primary, 0).Path = original;
        await service.SyncAsync(default); Assert.Equal(output, movie.PrimaryImagePath); Assert.Equal(bytes, File.ReadAllBytes(original));
    }
    [Fact] public void TemplatesAreBoundedAndPendingDatesAreNeverInvented() {
        var template = new OverlayTemplate(); Assert.Contains("pending", template.Format(null, false));
        Assert.Throws<QueueException>(() => (template with { Text = "{path}" }).Validate());
        Assert.Throws<QueueException>(() => (template with { BandHeight = float.NaN }).Validate());
        var renderer = new ArtworkRenderer(); var preview = renderer.Preview(template, false, "Earliest 2026-10-30");
        using var bitmap = SKBitmap.Decode(preview); Assert.NotNull(bitmap);
    }
    [Fact] public void LayeredTemplatesValidateGeometryAndRenderWithoutInventingDates() {
        var layer = new OverlayLayer("shape", Kind: "rectangle", X: 0, Y: 0, Width: 1, Height: 1, Color: "#123456");
        var template = new OverlayTemplate { Layers = [layer] }; template.Validate();
        var renderer = new ArtworkRenderer(); using var rendered = SKBitmap.Decode(renderer.Render(bytes, template, "sample"));
        Assert.NotNull(rendered);
        Assert.Contains("pending", new OverlayLayer("text").Format(null, false));
        using var unchanged = SKBitmap.Decode(renderer.Render(bytes, template with { Layers = [] }, "sample"));
        Assert.NotNull(unchanged);
        Assert.Throws<QueueException>(() => (template with { Layers = [layer, layer] }).Validate());
        Assert.Throws<QueueException>(() => (layer with { X = float.NaN }).Validate());
        Assert.Throws<QueueException>(() => (layer with { X = .5f }).Validate());
        Assert.Throws<QueueException>(() => (layer with { Text = "{path}" }).Validate());
        Assert.Throws<QueueException>(() => (template with { Layers = Enumerable.Range(0, 13).Select(i => layer with { Id = i.ToString() }).ToArray() }).Validate());
    }
    [Fact] public void RuleArtworkDoesNotDependOnAProposalAndMissingValuesStillRender()
    {
        var condition = new Jellyfin.Plugin.AutomaticDeletionRequests.Condition("year", "greater",
            System.Text.Json.JsonSerializer.SerializeToElement(2000));
        var rule = new Jellyfin.Plugin.AutomaticDeletionRequests.RuleCircuit(3,
        [
            new("native", "metadata", 20, 20, []) { Source = "jellyfin" },
            new("match", "condition", 300, 20, ["native"]) { Condition = condition },
            new("remove", "delete", 600, 20, [""]),
            new("art", "artwork", 600, 240, ["match", "native", ""])
            {
                PresetId = "preset", ArtworkInputs = [new("releaseYear", WorkflowValueKind.Number), new("releaseDate", WorkflowValueKind.Date)],
                ArtworkFields = ["year", null]
            }
        ]);
        Jellyfin.Plugin.AutomaticDeletionRequests.CircuitRules.Validate(rule);
        var evidence = new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["year"] = System.Text.Json.JsonSerializer.SerializeToElement(2020)
        };
        var trace = Jellyfin.Plugin.AutomaticDeletionRequests.CircuitRules.Trace(rule,
            comparison => Jellyfin.Plugin.AutomaticDeletionRequests.RuleEngine.TestCondition(comparison, evidence, DateTimeOffset.UnixEpoch));
        Assert.False(trace["remove"]);
        Assert.True(trace["art"]);
        var values = Jellyfin.Plugin.AutomaticDeletionRequests.CircuitRules.ArtworkValues(rule.Nodes[^1], rule, evidence, trace);
        var template = new OverlayTemplate(Text: "{releaseYear} · {releaseDate}");
        // releaseYear is declared on the artwork block, not the design.
        var preset = new ArtworkPreset("preset", "Fixture", template, template, [new("releaseDate", WorkflowValueKind.Date)]);
        preset.Validate();
        var settings = new MediaPresentationSettings { ArtworkPresets = [preset] };
        Assert.True(settings.MatchesArtwork(preset.Id, rule.Nodes[^1].ArtworkInputs));
        Assert.False(settings.MatchesArtwork(preset.Id, [new("releaseDate", WorkflowValueKind.Text)]));
        Assert.Equal("2020 · Unavailable", template.Format(null, false,
            variables: new("Fixture movie", "Fixture", "Matched") { Inputs = values }));
        Assert.Throws<QueueException>(() => (preset with { Inputs = [new("unused", WorkflowValueKind.Number)] }).Validate());
    }
    [Fact] public void CountdownTokensAndRoundedRectanglesAreBoundedAndNeverInventSchedules() {
        var now=DateTimeOffset.Parse("2026-10-26T12:00:00Z");
        var layer=new OverlayLayer("countdown",Text:"{days} days / {hours} hours / {quality}");layer.Validate();
        Assert.Equal("2 days / 25 hours / 4K",layer.Format(now.AddHours(25),true,now));
        Assert.Equal("0 days / 0 hours / Standard",layer.Format(now.AddHours(-1),false,now));
        Assert.Contains("pending",layer.Format(null,false,now));
        var template=new OverlayTemplate(Text:"Removal in {days} days");template.Validate();Assert.Equal("Removal in 2 days",template.Format(now.AddHours(25),false,now));
        var shape=new OverlayLayer("shape",Kind:"rectangle",X:0,Y:0,Width:1,Height:1,Color:"#123456"){CornerRadius=.25f};
        using var rendered=SKBitmap.Decode(new ArtworkRenderer().Render(bytes,new OverlayTemplate{Layers=[shape]},"sample"));
        Assert.NotNull(rendered);
        Assert.Throws<QueueException>(()=>(shape with{CornerRadius=float.NaN}).Validate());
        Assert.Throws<QueueException>(()=>(shape with{CornerRadius=.51f}).Validate());
    }
    [Fact] public async Task FreePositionLayeredOverlaysStillRestoreTheOriginalNativePointerAndBytes() {
        var template = new OverlayTemplate { Layers = [new("date", Text: "Removal {date}", X: .1f, Y: .2f, Width: .8f, Height: .2f, Rotation: 12)] };
        await service.SaveAsync(new MediaPresentationSettings(OverlaysEnabled: true) { Portrait = template }, () => {}, default);
        await service.SyncAsync(default); Assert.NotEqual(original, movie.PrimaryImagePath); Assert.Equal(bytes, File.ReadAllBytes(original));
        Undo(); await service.SyncAsync(default); Assert.Equal(original, movie.PrimaryImagePath); Assert.Equal(bytes, File.ReadAllBytes(original));
    }
    [Fact] public async Task FailedNativeSaveRestoresOriginalAndCanRetry() {
        await service.SaveAsync(new(OverlaysEnabled: true), () => {}, default); failImageSaves = 1;
        await service.SyncAsync(default);
        Assert.Equal(original, movie.PrimaryImagePath); Assert.Equal(2, imageSaves);
        Assert.Equal("restored", Assert.Single(runtime.Read().Presentation.Artwork).Value.Status);
        await service.SyncAsync(default); Assert.NotEqual(original, movie.PrimaryImagePath);
        Assert.Equal(bytes, File.ReadAllBytes(original));
    }
    [Fact] public async Task PreparedCachedPointerIsPersistedAgainBeforeRecoveryIsAcknowledged() {
        await service.SaveAsync(new(OverlaysEnabled: true), () => {}, default); await service.SyncAsync(default);
        runtime.Write(Guid.NewGuid(), "fixture", "Interrupted", s => { foreach (var r in s.Presentation.Artwork.Values) r.Status = "prepared"; return true; });
        var before = imageSaves; await service.SyncAsync(default);
        Assert.Equal(before + 1, imageSaves); Assert.Equal("applied", Assert.Single(runtime.Read().Presentation.Artwork).Value.Status);
    }
    [Fact] public async Task DeletedSelectedCollectionDoesNotPreventDisablingOrRestoringArtwork() {
        await service.SaveAsync(new(CollectionEnabled: true, CollectionId: collection.Id, OverlaysEnabled: true), () => {}, default); await service.SyncAsync(default);
        collectionAvailable = false;
        await service.SaveAsync(new(Revision: 1, CollectionId: collection.Id), () => {}, default); await service.SyncAsync(default);
        Assert.Equal(original, movie.PrimaryImagePath); Assert.Empty(runtime.Read().Presentation.AddedMembers[collection.Id]);
    }
    [Fact] public async Task OriginalFileEditsArePreservedAndReportedAsConflicts() {
        await service.SaveAsync(new(OverlaysEnabled: true), () => {}, default); await service.SyncAsync(default);
        var edited = bytes.Concat(new byte[] { 1 }).ToArray(); File.WriteAllBytes(original, edited);
        Undo(); await service.SyncAsync(default);
        Assert.Equal(edited, File.ReadAllBytes(original)); Assert.Equal("conflict", Assert.Single(runtime.Read().Presentation.Artwork).Value.Status);
    }
    [Fact] public async Task TemplateChangeRendersFromOriginalAndRejectsStaleSettings() {
        var saved = await service.SaveAsync(new(OverlaysEnabled: true), () => {}, default); await service.SyncAsync(default); var first = movie.PrimaryImagePath;
        await Assert.ThrowsAsync<QueueException>(() => service.SaveAsync(new(), () => {}, default));
        await service.SaveAsync(saved with { Portrait = new(Background: "#123456") }, () => {}, default); await service.SyncAsync(default);
        Assert.NotEqual(first, movie.PrimaryImagePath); Assert.Equal(bytes, File.ReadAllBytes(original));
        Undo(); await service.SyncAsync(default); Assert.Equal(original, movie.PrimaryImagePath);
    }
    [Fact] public async Task HandlerActionsOnlyChangeOwnedMembershipsAndScopedArtwork()
    {
        void Evaluate(WorkflowActionKind mode, bool verified = true) =>
            runtime.Write(Guid.NewGuid(), "fixture", "Evaluate", state => {
                var request = QueueRules.Find(state, proposal);
                var graph = new WorkflowGraph(1,
                    [new("start", WorkflowNodeKind.Start),
                     new("collection", WorkflowNodeKind.Action) { ActionKind = mode, CollectionId = collection.Id },
                     new("artwork", WorkflowNodeKind.Action) { ActionKind = mode == WorkflowActionKind.AddToCollection ? WorkflowActionKind.ApplyArtwork : WorkflowActionKind.RestoreArtwork }],
                    [new("start", "out", "collection", "in"), new("start", "out", "artwork", "in")]);
                var published = state.RequestWorkflows!;
                published.Handlers = [.. published.Handlers.Where(handler => handler.Id != "fixture"), new("fixture", "Fixture rule", true, graph)];
                var now = DateTimeOffset.UtcNow;
                if (request.Workflow is null) RequestWorkflowRules.Bind(state, request, "fixture", null, now);
                QueueRulesTests.Evaluate(state, request, now, QueueRulesTests.Good with { TargetVerified = verified });
                RequestWorkflowRules.Evaluate(state, request, new(request.Id, request.Target.Fingerprint, now));
                return true;
            });

        Evaluate(WorkflowActionKind.AddToCollection, verified: false);
        var artwork = new OverlayTemplate(Text: "{title} · {handler} · {status} · {date}");
        runtime.Write(Guid.NewGuid(), "fixture", "PublishedArtwork", state =>
        {
            state.Presentation.UpdateSettings(state.Presentation.Settings with
            {
                Revision = 1, HandlerArtwork = new() { ["fixture"] = new(true, artwork, artwork) }
            });
            return true;
        });
        await service.SyncAsync(default);
        Assert.DoesNotContain(movie.Id, members);
        Assert.Equal(original, movie.PrimaryImagePath);

        Evaluate(WorkflowActionKind.AddToCollection);
        await service.SyncAsync(default);
        Assert.Contains(movie.Id, members);
        Assert.NotEqual(original, movie.PrimaryImagePath);
        Assert.Equal(WorkflowOutcome.Pending, QueueRules.Find(runtime.Read(), proposal).Workflow!.Outcome);

        Evaluate(WorkflowActionKind.RemoveFromCollection);
        await service.SyncAsync(default);
        Assert.DoesNotContain(movie.Id, members);
        Assert.Equal(original, movie.PrimaryImagePath);

        await Add([movie.Id]); // An administrator added it independently.
        await service.SyncAsync(default);
        Assert.Contains(movie.Id, members);

        Evaluate(WorkflowActionKind.AddToCollection);
        ownerDisabled = true;
        await service.SyncAsync(default);
        Assert.Equal(original, movie.PrimaryImagePath);
        Assert.Contains(movie.Id, members);
        Assert.Equal("A {date} title · Fixture · Pending · pending", artwork.Format(null, false,
            variables: new OverlayVariables("A {date} title", "Fixture", "Pending")));
    }
    [Fact] public async Task TrueHandlerArtworkUsesTypedValuesWithoutARemovalOutcome()
    {
        ArtworkInput[] inputs = [new("score", WorkflowValueKind.Number), new("decisionDate", WorkflowValueKind.Date)];
        var template = new OverlayTemplate(Text: "{score} · {decisionDate}");
        await service.SaveAsync(new() { ArtworkPresets = [new("fixture", "Fixture design", template, template, inputs)] },
            () => {}, default);
        var graph = new WorkflowGraph(1,
            [new("start", WorkflowNodeKind.Start), new("value", WorkflowNodeKind.Literal) { FactType = WorkflowValueKind.Number, Number = 42 },
                new("update", WorkflowNodeKind.Action) { ActionKind = WorkflowActionKind.UpdateArtwork, PresetId = "fixture", ArtworkInputs = inputs }],
            [new("start", "out", "update", "in"), new("value", "value", "update", "value-score")]);
        runtime.Write(Guid.NewGuid(), "fixture", "Evaluate", state =>
        {
            var request = QueueRules.Find(state, proposal);
            var now = DateTimeOffset.UtcNow;
            const string ruleId = "fixture";
            state.RuleWorkflows = state.RuleWorkflows! with
            {
                Manual = [new(ruleId, "Fixture rule", true, EntryPointKind.Default, 0, ProposalAuthority.AnyAccessibleItem, graph)]
            };
            var workflowId = RuleWorkflows.BindingId(RequestContributionKind.Manual, ruleId);
            var origin = new RequestContribution("manual-" + request.OwnerId.ToString("N"), RequestContributionKind.Manual,
                request.OwnerId, workflowId, now) { EntryPointId = ruleId };
            RequestWorkflowRules.Bind(state, request, workflowId, ruleId, now, origin);
            RequestContributions.Add(state, request, origin);
            QueueRulesTests.Evaluate(state, request, now, QueueRulesTests.Good with { WorkflowContributionId = RequestContributions.AuthorityKey(origin) });
            RequestWorkflowRules.Evaluate(state, request, new(request.Id, request.Target.Fingerprint, now));
            return true;
        });
        var binding = QueueRules.Find(runtime.Read(), proposal).Workflow!;
        Assert.Equal(WorkflowOutcome.Pending, binding.Outcome);
        Assert.Equal("42", binding.ArtworkValues!["update"]["score"]);
        Assert.Equal("Unavailable", binding.ArtworkValues["update"]["decisionDate"]);
        await service.SyncAsync(default);
        Assert.NotEqual(original, movie.PrimaryImagePath);
        Assert.Equal(bytes, File.ReadAllBytes(original));
    }

    [Fact] public async Task ArtworkDiskCapacityStopsNewGenerationButNeverRestoration() {
        await service.SaveAsync(new(OverlaysEnabled: true), () => {}, default); await service.SyncAsync(default); var first = movie.PrimaryImagePath;
        var occupied = Path.Combine(root, "deletion-queue", "artwork", "capacity-fixture");
        using (var file = File.Create(occupied)) file.SetLength(512L * 1024 * 1024);
        var settings = runtime.Read().Presentation.Settings;
        await service.SaveAsync(settings with { Portrait = new(Background: "#123456") }, () => {}, default); await service.SyncAsync(default);
        Assert.Equal(first, movie.PrimaryImagePath); Assert.Contains("storage exceeds", service.Status); Assert.True(runtime.Available);
        Undo(); await service.SyncAsync(default); Assert.Equal(original, movie.PrimaryImagePath); Assert.True(runtime.Available);
    }
    [Fact] public async Task FailedRestoreRemainsRetryableWithoutFreezingAuthorization() {
        await service.SaveAsync(new(OverlaysEnabled: true), () => {}, default); await service.SyncAsync(default);
        Undo(); failImageSaves = 1; await service.SyncAsync(default);
        Assert.Equal("restoring", Assert.Single(runtime.Read().Presentation.Artwork).Value.Status);
        Assert.Contains("restoration pending", service.Status); Assert.True(runtime.Available);
        await service.SyncAsync(default); Assert.Equal(original, movie.PrimaryImagePath);
        Assert.Equal("restored", Assert.Single(runtime.Read().Presentation.Artwork).Value.Status);
    }
    [Fact] public async Task ExcessiveArtworkInventoryStopsGenerationWithoutFreezingQueueOrRestoration() {
        await service.SaveAsync(new(OverlaysEnabled: true), () => {}, default); await service.SyncAsync(default);
        var first = movie.PrimaryImagePath;
        var inventory = Path.Combine(root, "deletion-queue", "artwork", "inventory"); Directory.CreateDirectory(inventory);
        for (var i = 0; i < 10001; i++) File.WriteAllBytes(Path.Combine(inventory, i.ToString()), []);
        var settings = runtime.Read().Presentation.Settings;
        await service.SaveAsync(settings with { Portrait = new(Background: "#123456") }, () => {}, default); await service.SyncAsync(default);
        Assert.Equal(first, movie.PrimaryImagePath); Assert.Contains("storage exceeds", service.Status); Assert.True(runtime.Available);
        Undo(); await service.SyncAsync(default); Assert.Equal(original, movie.PrimaryImagePath);
    }
    public void Dispose() { runtime.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}
