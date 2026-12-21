using System.Security.Claims;
using System.Text.Json;
using AccountHub.Api;
using Jellyfin.Data.Enums;
using Jellyfin.Data;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using DeletionQueue.Core.Workflows;
using Jellyfin.Plugin.DeletionQueue;

namespace Jellyfin.Plugin.AutomaticDeletionRequests;

public static class AutomationOwnership
{
    public static bool LegacyRuntimeLoaded => AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Jellyfin.Plugin.AutomaticDeletionRequests" && a.GetType("Jellyfin.Plugin.AutomaticDeletionRequests.RuleRunner") is not null);
    public static void RequireSingleOwner() { if (LegacyRuntimeLoaded) throw new InvalidOperationException("A legacy automation runtime is still loaded. Disable it and restart Jellyfin before using integrated rules. Retain its storage and keys."); }
}
public static class NativeAccess
{
    public static void RequireLibraries(ILibraryManager library,IEnumerable<Guid> ids) {
        var selected=ids.Distinct().ToArray();if(selected.Length==0)return;
        var roots=library.GetVirtualFolders().Select(f=>Guid.TryParse(f.ItemId,out var id)?id:Guid.Empty).Where(id=>id!=Guid.Empty).ToHashSet();
        if(selected.Any(id=>id==Guid.Empty||!roots.Contains(id)))throw new InvalidOperationException("Library scope unavailable");
    }
    public static bool Administrator(IUserManager users, Guid id) {
        var user = users.GetUserById(id); if (user is null) return false;
        var policy = users.GetUserDto(user).Policy;
        return policy is { IsDisabled: false, IsAdministrator: true };
    }
    public static void Require(IUserManager users, ClaimsPrincipal principal) {
        if (principal.Identity?.IsAuthenticated != true || !bool.TryParse(principal.FindFirstValue("Jellyfin-IsApiKey"), out var apiKey) || apiKey ||
            !Guid.TryParse(principal.FindFirstValue("Jellyfin-UserId"), out var id) || !Administrator(users, id)) throw new UnauthorizedAccessException();
    }
}
public sealed record AutomaticSubmissionHistory(Func<global::DeletionQueue.Core.QueueState> Read);

public static class RuleTargets
{
    public static BaseItemKind[] Kinds(string? scope) => scope switch
    {
        null => [BaseItemKind.Movie, BaseItemKind.Series],
        "movie-season" => [BaseItemKind.Movie, BaseItemKind.Season],
        "movie" => [BaseItemKind.Movie],
        "series" => [BaseItemKind.Series],
        "season" => [BaseItemKind.Season],
        _ => throw new InvalidOperationException("Invalid rule target scope")
    };

    public static string Title(BaseItem item) =>
        item is Season season ? $"{season.SeriesName} · {season.Name}" : item.Name;
}

public sealed class RuleRunner(RuleStore store, ILibraryManager library, IUserManager users, DeletionRequestsClient queue, ArrMetadata? arr=null,JellyfinMetadata? native=null,
    global::Jellyfin.Plugin.DeletionQueue.WorkflowPlaybackMetadata? playback = null,
    AutomaticSubmissionHistory? submissionHistory = null,
    global::Jellyfin.Plugin.DeletionQueue.MediaPresentationService? presentation = null)
{
    private sealed record EvidencePlan(string[] Fields, string[] UserFields, bool NeedsSeerr)
    {
        public bool DependsOn(MetadataChange change) =>
            Fields.Any(field => JellyfinMetadata.ChangedBy(field, change)) ||
            UserFields.Length > 0 && (change & (MetadataChange.Playback | MetadataChange.EpisodeStructure)) != 0;

        public static EvidencePlan From(IEnumerable<Condition> conditions, RuleCircuit? circuit = null)
        {
            var selected = conditions.ToArray();
            var fields = MetadataEvidence.Fields(selected).Concat(circuit is null ? [] : CircuitRules.ArtworkMetadata(circuit))
                .Distinct(StringComparer.Ordinal).ToArray();
            return new(fields, selected.Select(c => c.UsersField).OfType<string>().Distinct().ToArray(),
                fields.Any(f => f.StartsWith("seerr.", StringComparison.Ordinal)));
        }
    }

    private static global::DeletionQueue.Core.RulePresentationAction[] PresentationActions(RuleCircuit circuit,
        IReadOnlyDictionary<string, JsonElement> evidence, IReadOnlyDictionary<string, bool?> trace, IEnumerable<CircuitNode>? blocks = null) =>
        (blocks ?? circuit.Nodes.Where(CircuitRules.Presentation)).Where(node => trace[node.Id] == true).Select(node => node.Kind switch
        {
            "artwork" => new global::DeletionQueue.Core.RulePresentationAction(WorkflowActionKind.UpdateArtwork, node.PresetId!,
                CircuitRules.ArtworkValues(node, circuit, evidence, trace)),
            "add-collection" => new(WorkflowActionKind.AddToCollection, node.PresetId) { CollectionId = node.CollectionId },
            _ => new(WorkflowActionKind.RemoveFromCollection, node.PresetId) { CollectionId = node.CollectionId }
        }).ToArray();

    private static CircuitNode RemovalOutput(RuleCircuit circuit) => circuit.Nodes.Single(node => node.Kind == "delete");

    private void AddScopedPlayback(BaseItem item, EvidencePlan plan, Dictionary<string, JsonElement> facts, DateTimeOffset now, CancellationToken ct)
    {
        if (playback is null || plan.UserFields.Length == 0) return;
        ct.ThrowIfCancellationRequested();
        var ids = plan.UserFields.SelectMany(field => MetadataEvidence.SelectedUsers(facts, field) ?? []);
        var dates = playback.Read(item.Id, ids, now).ToDictionary(pair => pair.Key,
            pair => pair.Value is { } played ? JsonSerializer.SerializeToElement(played) : MetadataEvidence.Absent);
        facts[MetadataEvidence.PlaybackDates] = JsonSerializer.SerializeToElement(dates);
        ct.ThrowIfCancellationRequested();
    }
    private async Task<Dictionary<string,JsonElement>> FactsAsync(BaseItem item,EvidencePlan plan,CancellationToken ct) {
        var parent = item is Season season && season.SeriesId != Guid.Empty ? library.GetItemById(season.SeriesId) as Series : null;
        var facts = NativeFacts(item, plan.Fields, parent);
        if(native is not null)try{foreach(var field in native.Read(item,plan.Fields,ct,parent))facts[field.Key]=field.Value;}
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch{/* Incomplete native aggregates remain unknown, independently of scalar facts. */}
        if(arr is not null)try{foreach(var field in await arr.ReadAsync(item,plan.Fields,ct,parent))facts[field.Key]=field.Value;}
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch{/* Unavailable external metadata remains unknown; native facts survive. */}
        return facts;
    }
    public async Task<object> TestableAsync(LibraryFilter filter,string search,CancellationToken ct,Guid? authorizer=null,Guid? collectionId=null,string? targetScope=null) {
        RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[]) {Filters=[filter with{Outputs=[]}]});
        NativeAccess.RequireLibraries(library,[filter.LibraryId]);
        if(search.Length>100)throw new InvalidOperationException("Search too long");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(20));
        if(collectionId is {} collection && library.GetItemById(collection) is not MediaBrowser.Controller.Entities.Movies.BoxSet)throw new InvalidOperationException("Collection unavailable");
        var query=new InternalItemsQuery{ParentId=collectionId is null?filter.LibraryId:Guid.Empty,AncestorIds=collectionId is null?[]:[filter.LibraryId],DescendantOfId=collectionId,Recursive=true,IncludeItemTypes=RuleTargets.Kinds(targetScope),SearchTerm=search,Limit=51};
        if(Guid.TryParse(search,out var itemId)){query.ItemIds=[itemId];query.SearchTerm=null;}
        var candidates=library.GetItemList(query);var result=new List<object>();var config=store.Read(s=>s.Configuration);var now=DateTimeOffset.UtcNow;
        var plan = EvidencePlan.From(RuleEngine.GetConditions(filter.Predicate));
        foreach(var item in candidates.Take(50)) {
            deadline.Token.ThrowIfCancellationRequested();var evidence=await FactsAsync(item,plan,deadline.Token);
            if(plan.NeedsSeerr) {
                try {var extra=await queue.SubmitAsync(new(Guid.NewGuid(),config.ActorId==Guid.Empty?authorizer??Guid.Empty:config.ActorId,item.Id,filter.Predicate.Id){PreviewOnly=true},deadline.Token);foreach(var fact in extra.EnumerateObject())evidence[fact.Name]=fact.Value.Clone();}
                catch(OperationCanceledException)when(deadline.IsCancellationRequested){throw;}
                catch { /* Unknown evidence cannot enter a test path. */ }
            }
            AddScopedPlayback(item, plan, evidence, now, deadline.Token);
            if(RuleEngine.Matches(filter.Predicate,evidence,now))result.Add(new{item.Id,title=RuleTargets.Title(item),year=item.ProductionYear});
        }
        return new{items=result,limited=candidates.Count>50,previewOnly=true};
    }
    private static LibraryFilter[] Routes(Configuration config, Rule rule) => config.Filters is null
        ? [new("legacy","Library",rule.LibraryId ?? config.LibraryId,new("scope","All items",false,"all",[new("title","contains",JsonSerializer.SerializeToElement(""))]),[rule.Id])]
        : config.Filters.Where(f=>f.Outputs.Contains(rule.Id)).ToArray();

    internal static bool DependsOnMetadata(Configuration configuration, Rule rule, MetadataChange change, bool presentation = false)
    {
        if (!configuration.Enabled || !rule.Enabled) return false;
        var conditions = ConnectedConditions(rule, configuration.Filters is null ? [] : Routes(configuration, rule), presentation);
        var plan = EvidencePlan.From(conditions, presentation ? rule.Circuit : null);
        return plan.DependsOn(change);
    }

    private static IEnumerable<Condition> ConnectedConditions(Rule rule, LibraryFilter[] routes, bool presentation) =>
        RuleEngine.ConnectedConditions(rule, presentation).Concat(routes.SelectMany(filter => RuleEngine.ConnectedConditions(filter.Predicate)));
    public async Task<object> TestAsync(Rule rule, Guid itemId, Guid libraryId, CancellationToken ct, LibraryFilter[]? filters=null,Guid? authorizer=null) {
        RuleEngine.Validate(new(0,false,Guid.Empty,Guid.Empty,24,[rule]) { Filters=filters?.Select(f=>f with{Outputs=f.Outputs.Where(id=>id==rule.Id).ToArray()}).ToArray() });
        if(itemId==Guid.Empty || libraryId==Guid.Empty)throw new InvalidOperationException("Select media and a library");
        NativeAccess.RequireLibraries(library,new[]{libraryId}.Concat((filters??[]).Select(f=>f.LibraryId)));
        var item=library.GetItemList(new InternalItemsQuery { ParentId=libraryId,Recursive=true,ItemIds=[itemId],IncludeItemTypes=RuleTargets.Kinds(rule.TargetScope),Limit=2 }).SingleOrDefault() ?? throw new InvalidOperationException("Media outside selected library or rule target");
        var conditions = RuleEngine.GetConditions(rule).ToArray();
        var plan = EvidencePlan.From(conditions.Concat((filters ?? []).SelectMany(f => RuleEngine.GetConditions(f.Predicate))), rule.Circuit);
        var evidence=await FactsAsync(item,plan,ct);
        if(plan.NeedsSeerr) {
            var config=store.Read(s=>s.Configuration);
            try { var extra=await queue.SubmitAsync(new(Guid.NewGuid(),config.ActorId==Guid.Empty?authorizer??Guid.Empty:config.ActorId,item.Id,rule.Id){PreviewOnly=true},ct);foreach(var fact in extra.EnumerateObject())evidence[fact.Name]=fact.Value.Clone(); }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch { /* Unavailable evidence stays unknown, including under NOT. */ }
        }
        var now=DateTimeOffset.UtcNow;
        AddScopedPlayback(item, plan, evidence, now, ct);
        var trace=rule.Circuit is not null?CircuitRules.Trace(rule.Circuit,c=>RuleEngine.TestCondition(c,evidence,now)):
            rule.Conditions.Select((c,i)=>(Key:"condition-"+i,Value:RuleEngine.TestCondition(c,evidence,now))).ToDictionary(p=>p.Key,p=>p.Value);
        bool? scoped=filters is null?true:false;
        var memberships = new Dictionary<Guid, bool>();
        foreach(var filter in filters??[]) {
            if (!memberships.TryGetValue(filter.LibraryId, out var member))
                memberships[filter.LibraryId] = member = library.GetItemList(new InternalItemsQuery{ParentId=filter.LibraryId,Recursive=true,ItemIds=[itemId],Limit=2}).Any(i=>i.Id==itemId);
            bool? result=!member?false:RuleEngine.Evaluate(filter.Predicate,evidence,now);
            trace["filter:"+filter.Id]=result;
            if(result==true)scoped=true;else if(result is null&&scoped!=true)scoped=null;
        }
        if (scoped != true && rule.Circuit is not null)
            foreach (var node in rule.Circuit.Nodes.Where(node => node.Kind is "start" or "delete" || CircuitRules.Presentation(node)))
                trace[node.Id] = scoped;
        var comparisons=conditions.Select(c=>new{c.Field,c.Operator,c.Value,result=RuleEngine.TestCondition(c,evidence,now)}).ToArray();
        var matches = scoped == true && (rule.Circuit is { } graph
            ? trace[graph.Nodes.Single(n => n.Kind == "delete").Id] == true
            : rule.Match == "all" ? comparisons.All(c => c.result == true) : comparisons.Any(c => c.result == true));
        var previewEvidence = MetadataEvidence.Preview(conditions, evidence,
            rule.Circuit?.Nodes.SelectMany(node => node.ArtworkFields ?? []).OfType<string>());
        var actions = scoped == true && rule.Circuit is { } circuit && PresentationMatch(circuit, trace) == true
            ? PresentationActions(circuit, evidence, trace) : [];
        var report = new { itemId=item.Id,title=RuleTargets.Title(item),trace,conditions=comparisons,matches,previewOnly=true,evaluatedAt=now,evidence=previewEvidence, presentationActions=actions };
        return new { report.itemId, report.title, report.trace, report.conditions, report.matches, report.previewOnly, report.evaluatedAt,
            report.evidence, report.presentationActions, yaml=global::DeletionQueue.Core.Workflows.WorkflowDocuments.Yaml(report) };
    }
    private readonly SemaphoreSlim gate = new(1);
    private static Dictionary<string, JsonElement> NativeFacts(BaseItem item, string[] fields, Series? parent)
    {
        var facts = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var showDetails = item is Season ? parent : item;
        foreach (var field in fields)
        {
            object? value;
            switch (field)
            {
                case "title": value = item.Name; break;
                case "year": value = showDetails?.ProductionYear; break;
                case "added": value = item.DateCreated == default ? null :
                    new DateTimeOffset(DateTime.SpecifyKind(item.DateCreated, DateTimeKind.Utc)); break;
                case "rating": value = showDetails?.CommunityRating; break;
                case "kind": value = item switch { Movie => "movie", Season => "season", _ => "series" }; break;
                case "jellyfin.seasonNumber": value = (item as Season)?.IndexNumber; break;
                case "jellyfin.seriesTitle": value = item is Season ? parent?.Name : (item as Series)?.Name; break;
                case "jellyfin.genres": value = showDetails?.Genres; break;
                case "jellyfin.tags": value = showDetails?.Tags; break;
                case "jellyfin.studios": value = showDetails?.Studios; break;
                case "jellyfin.officialRating": value = showDetails?.OfficialRating; break;
                case "jellyfin.criticRating": value = showDetails?.CriticRating; break;
                case "jellyfin.premiereDate": value = item.PremiereDate; break;
                case "jellyfin.endDate": value = showDetails?.EndDate; break;
                case "jellyfin.originalTitle": value = showDetails?.OriginalTitle; break;
                case "jellyfin.productionLocations": value = showDetails?.ProductionLocations; break;
                case "jellyfin.runtimeMinutes": value = item.RunTimeTicks is { } ticks ? TimeSpan.FromTicks(ticks).TotalMinutes : null; break;
                default: continue;
            }
            if (value is null && item is Season && parent is null && field is
                "jellyfin.seriesTitle" or "jellyfin.genres" or "jellyfin.tags" or "jellyfin.studios" or "jellyfin.officialRating" or
                "jellyfin.criticRating" or "jellyfin.endDate" or "jellyfin.originalTitle" or "jellyfin.productionLocations")
                continue;
            facts[field] = value is null && field.StartsWith("jellyfin.", StringComparison.Ordinal)
                ? MetadataEvidence.Absent : JsonSerializer.SerializeToElement(value);
        }
        return facts;
    }

    public async Task<string> ValidateAsync(string json, CancellationToken ct) {
        if (json.Length > 4096) throw new InvalidOperationException("Invalid rule verification request");
        var request = JsonSerializer.Deserialize<AutomaticRuleCheck>(json, Contract.Json) ?? throw new InvalidOperationException("Invalid rule verification request");
        var (evaluation, _) = await EvaluateItemAsync(request, null, ct);
        return Contract.Serialize(new { matches = evaluation == true, evaluation });
    }

    internal async Task<global::DeletionQueue.Core.RulePresentationAction[]?> RecheckPresentationAsync(
        global::DeletionQueue.Core.RulePresentationIntent intent, global::DeletionQueue.Core.MediaPresentationSettings settings,
        CancellationToken ct, MetadataChange change = MetadataChange.None)
    {
        var (evaluation, actions) = await EvaluateItemAsync(new(intent.ActorId, intent.ItemId, intent.RuleId)
        {
            ConfigurationRevision = intent.RuleRevision
        }, settings, ct, change);
        return evaluation == false ? [] : actions;
    }

    internal async Task<bool?> RecheckMatchAsync(AutomaticRuleCheck request, MetadataChange change, CancellationToken ct) =>
        (await EvaluateItemAsync(request, null, ct, change)).Evaluation;

    private async Task<(bool? Evaluation, global::DeletionQueue.Core.RulePresentationAction[]? Actions)> EvaluateItemAsync(
        AutomaticRuleCheck request, global::DeletionQueue.Core.MediaPresentationSettings? settings, CancellationToken ct,
        MetadataChange change = MetadataChange.None)
    {
        AutomationOwnership.RequireSingleOwner();
        if (!await gate.WaitAsync(0, ct)) throw new InvalidOperationException("Rule evaluation is already running; no duplicate work was queued");
        try {
            var snapshot = store.Read(s => s.Configuration);
            RuleEngine.Validate(snapshot);
            var rule = snapshot.Rules.SingleOrDefault(r => r.Id == request.RuleId && r.Enabled);
            if (!snapshot.Enabled || rule is null || snapshot.ActorId != request.ActorId ||
                request.ConfigurationRevision is { } revision && revision != snapshot.Revision || !NativeAccess.Administrator(users, snapshot.ActorId))
                return (null, null);
            var routes=Routes(snapshot,rule);
            if (settings is null && rule.ExcludedItems?.Contains(request.ItemId) == true)
                return (store.Current(snapshot.Revision) && NativeAccess.Administrator(users, snapshot.ActorId) ? false : null, null);
            NativeAccess.RequireLibraries(library,routes.Select(f=>f.LibraryId));
            var kinds = RuleTargets.Kinds(rule.TargetScope);
            var memberships=routes.Select(f=>f.LibraryId).Distinct().ToDictionary(id=>id,id=>library.GetItemList(new InternalItemsQuery { ParentId=id,Recursive=true,ItemIds=[request.ItemId],IncludeItemTypes=kinds,Limit=2 }).FirstOrDefault(i=>i.Id==request.ItemId));
            var item = memberships.Values.FirstOrDefault(i => i is not null);
             if (item is null)
             {
                 if (change != MetadataChange.None) return (null, null);
                 return (
                    store.Current(snapshot.Revision) &&
                    NativeAccess.Administrator(users, snapshot.ActorId) && (request.ConfigurationRevision is null || settings is not null)
                         ? false : null, null);
             }
             var applicableRoutes = routes.Where(route => memberships[route.LibraryId] is not null).ToArray();
             var plan = EvidencePlan.From(ConnectedConditions(rule, applicableRoutes, settings is not null),
                 settings is null ? null : rule.Circuit);
             if (change != MetadataChange.None && !EvidencePlan.From(
                 ConnectedConditions(rule, snapshot.Filters is null ? [] : applicableRoutes, settings is not null),
                 settings is null ? null : rule.Circuit).DependsOn(change)) return (null, null);
            var evidence = await FactsAsync(item,plan,ct);
            if (plan.NeedsSeerr) {
                try {
                    var extra = await queue.SubmitAsync(new(Guid.NewGuid(), snapshot.ActorId, item.Id, rule.Id) { PreviewOnly = true }, ct);
                    foreach (var field in extra.EnumerateObject()) evidence[field.Name] = field.Value.Clone();
                } catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* Preserve unknown evidence; an independent true OR path can still qualify. */ }
            }
            var now = DateTimeOffset.UtcNow;
            AddScopedPlayback(item, plan, evidence, now, ct);
            bool? scoped = false;
             foreach (var route in applicableRoutes)
            {
                 var result = RuleEngine.Evaluate(route.Predicate, evidence, now);
                if (result == true) { scoped = true; break; }
                if (result is null) scoped = null;
            }
            var circuit = rule.Circuit;
            var trace = settings is not null && circuit is not null && scoped == true
                ? CircuitRules.Trace(circuit, condition => RuleEngine.TestCondition(condition, evidence, now)) : null;
            var predicate = trace is null ? RuleEngine.Evaluate(rule, evidence, now) : PresentationMatch(circuit!, trace);
            bool? evaluation = scoped == false || predicate == false ? false :
                scoped == true && predicate == true ? true : null;
            // Awaited reads cannot turn an obsolete rule/native authority snapshot
            // into either a grant or a lifecycle-changing confirmed no-match.
            if (!store.Current(snapshot.Revision) ||
                !NativeAccess.Administrator(users, snapshot.ActorId)) return (null, null);
            if (settings is null || evaluation != true) return (evaluation, null);
            var actions = trace is null ? [] : PresentationActions(circuit!, evidence, trace,
                circuit!.Nodes.Where(node => CircuitRules.Presentation(node) && PresentationAvailable(node, settings)));
            return (evaluation, actions);
        } finally { gate.Release(); }
    }

    private bool PresentationAvailable(CircuitNode node, global::DeletionQueue.Core.MediaPresentationSettings settings) =>
        node.Kind == "artwork" ? settings.MatchesArtwork(node.PresetId, node.ArtworkInputs) :
        node.CollectionId is { } id ? library.GetItemById(id) is MediaBrowser.Controller.Entities.Movies.BoxSet : settings.MatchesCollection(node.PresetId);

    private static bool? PresentationMatch(RuleCircuit circuit, IReadOnlyDictionary<string, bool?> trace)
    {
        var removal = RemovalOutput(circuit);
        if (removal.Inputs[0] != "") return trace[removal.Id];
        // Presentation-only rules still own their effects even though no removal can be proposed.
        var results = circuit.Nodes.Where(CircuitRules.Presentation).Select(node => trace[node.Id]).ToArray();
        return results.Contains(true) ? true : results.Contains(null) ? null : false;
    }
    public async Task<object> RunAsync(bool preview, CancellationToken ct, string? ruleId=null,long? expectedRevision=null, int skipMatches=0) {
        if (skipMatches < 0 || !preview && skipMatches != 0) throw new InvalidOperationException("Invalid review page");
        AutomationOwnership.RequireSingleOwner();
        if (!await gate.WaitAsync(0, ct)) throw new InvalidOperationException("Rule evaluation is already running; no duplicate work was queued");
        try {
            var (snapshot, submittedReceipts) = store.Read(s => (s.Configuration, s.Submitted));
            RuleEngine.Validate(snapshot);
            if(expectedRevision is {} revision&&revision!=snapshot.Revision)throw new InvalidOperationException("Revision changed before run acquired ownership");
            if (snapshot.LibraryId == Guid.Empty && snapshot.Filters is null) throw new InvalidOperationException("Choose a library first");
            if (!preview && (!snapshot.Enabled || !NativeAccess.Administrator(users, snapshot.ActorId) || submissionHistory is null))
                throw new InvalidOperationException("Automation is disabled or dependencies are unavailable");
            var selected=snapshot.Rules.Where(r=>r.Enabled&&(ruleId is null||r.Id==ruleId)).ToArray();
            if (!preview && !queue.Available && !(presentation is not null && selected.Any(rule => rule.Circuit?.Nodes.Any(CircuitRules.Presentation) == true)))
                throw new InvalidOperationException("Request intake unavailable");
            if(ruleId is not null&&selected.Length==0)throw new InvalidOperationException("Select an enabled saved rule");
            NativeAccess.RequireLibraries(library,selected.SelectMany(r=>Routes(snapshot,r)).Select(f=>f.LibraryId));
            var now = DateTimeOffset.UtcNow; var matches = new List<object>(); var count = 0;var matched=0;var scanned=0;var awaitingReview=0;
            var queueState = selected.Length == 0 ? null : submissionHistory?.Read();
            var history = queueState?.Proposals ?? [];
            var latestByRule = new Dictionary<(string Rule, Guid Item), global::DeletionQueue.Core.Proposal>();
            foreach (var proposal in history)
                foreach (var origin in RequestContributions.SubmittedRules(proposal))
                    latestByRule[(origin, proposal.Target.JellyfinItemId)] = proposal;
            var settings = queueState?.Presentation.Settings;
            var presentationQueued = 0; var presentationBlocked = 0; var presentationChanged = false;
            foreach (var rule in selected) {
                var exclusions = rule.ExcludedItems?.ToHashSet();
                var routes = Routes(snapshot, rule);
                var kinds = RuleTargets.Kinds(rule.TargetScope);
                var circuit = rule.Circuit;
                 var presentationBlocks = circuit?.Nodes.Where(CircuitRules.Presentation).ToArray() ?? [];
                 var hasPresentation = presentationBlocks.Length > 0;
                 var usableBlocks = settings is null ? [] : presentationBlocks.Where(node => PresentationAvailable(node, settings)).ToArray();
                 var plan = EvidencePlan.From(preview
                     ? RuleEngine.GetConditions(rule).Concat(routes.SelectMany(f => RuleEngine.GetConditions(f.Predicate)))
                     : ConnectedConditions(rule, routes, presentation: true), circuit);
                var scopes = routes.Select(f => f.LibraryId).Distinct().Order().ToArray();
                 var legacyReceipts = submittedReceipts.GetValueOrDefault(rule.Id);
                for (var scopeIndex = 0; scopeIndex < scopes.Length; scopeIndex++) {
                    var scope = scopes[scopeIndex];
                    const int pageSize = 200;
                    var offset = 0;
                    Guid? anchor = null;
                    var previousPage = new HashSet<Guid>();
                    while(true) {
                        ct.ThrowIfCancellationRequested();
                        if(!store.Current(snapshot.Revision, requireEnabled: false))throw new InvalidOperationException("Configuration changed; run stopped");
                        var limit = anchor is null ? pageSize : pageSize + 1;
                         var rows=library.GetItemList(new InternalItemsQuery{ParentId=scope,Recursive=true,IncludeItemTypes=kinds,StartIndex=anchor is null ? offset : offset - 1,Limit=limit,
                            OrderBy=[(ItemSortBy.SortName,Jellyfin.Database.Implementations.Enums.SortOrder.Ascending),
                                (ItemSortBy.DateCreated,Jellyfin.Database.Implementations.Enums.SortOrder.Ascending)]});
                        if (rows.Count > limit || anchor is { } previous && (rows.Count == 0 || rows[0].Id != previous))
                            throw new InvalidOperationException("Library changed during the run; run again to scan from the beginning");
                        var page = rows.Skip(anchor is null ? 0 : 1).ToArray();
                        var pageIds = page.Select(i => i.Id).ToHashSet();
                        if (pageIds.Contains(Guid.Empty) || pageIds.Count != page.Length || pageIds.Overlaps(previousPage))
                            throw new InvalidOperationException("Library traversal returned duplicate or invalid media; run stopped");
                        foreach(var item in page) {
                             // A shared item belongs to the earliest connected scope
                             // for traversal, but all its routes participate in matching.
                             bool InScope(Guid libraryId) => libraryId == scope ||
                                 library.GetItemList(new InternalItemsQuery { ParentId = libraryId, Recursive = true, ItemIds = [item.Id],
                                      IncludeItemTypes = kinds, Limit = 2 }).Any(i => i.Id == item.Id);
                            if (scopes.Take(scopeIndex).Any(InScope)) continue;
                ct.ThrowIfCancellationRequested();
                scanned++;
                 var evidence = await FactsAsync(item,plan,ct);
                 if (plan.NeedsSeerr) {
                        try {
                            var response = await queue.SubmitAsync(new(Guid.NewGuid(), snapshot.ActorId, item.Id, rule.Id) { PreviewOnly = true }, ct);
                            foreach (var field in response.EnumerateObject()) evidence[field.Name] = field.Value.Clone();
                        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception) { /* Missing service/evidence is never a match. */ }
                }
                // Check all connected scopes before marking this item processed. An
                // overlapping later scope may independently qualify the same media.
                 AddScopedPlayback(item, plan, evidence, DateTimeOffset.UtcNow, ct);
                 // Deduplicate only within the current decision, not across awaited evidence reads.
                 var matchedScope = Guid.Empty;
                  var scopeUnknown = false;
                  Dictionary<Guid, bool>? membership = null;
                  foreach (var route in routes)
                  {
                      var match = RuleEngine.Evaluate(route.Predicate, evidence, now);
                      if (match == false) continue;
                      if (route.LibraryId != scope)
                      {
                          membership ??= [];
                          if (!membership.TryGetValue(route.LibraryId, out var member))
                              membership[route.LibraryId] = member = InScope(route.LibraryId);
                          if (!member) continue;
                      }
                     if (match is null) { scopeUnknown = true; continue; }
                     matchedScope = route.LibraryId;
                     break;
                 }
                 var scoped = matchedScope != Guid.Empty;
                 Dictionary<string, bool?>? trace = scoped && hasPresentation
                     ? CircuitRules.Trace(circuit!, condition => RuleEngine.TestCondition(condition, evidence, now)) : null;
                 var proposes = scoped && (trace is null ? RuleEngine.Matches(rule, evidence, now) :
                     trace[RemovalOutput(circuit!).Id] == true);
                 if (hasPresentation && !preview && presentation is not null && settings is not null)
                 {
                     var presentationMatch = trace is null ? scopeUnknown ? (bool?)null : false : PresentationMatch(circuit!, trace);
                     var actions = presentationMatch == true ? PresentationActions(circuit!, evidence, trace!, usableBlocks) : [];
                     if (presentationMatch == true && actions.Length != presentationBlocks.Count(node => trace![node.Id] == true)) presentationBlocked++;
                     try
                     {
                         if (presentationMatch is not null &&
                             (actions.Length > 0 || queueState?.Presentation.RulePresentation?.ContainsKey($"{rule.Id}:{item.Id:N}") == true) &&
                             presentation.QueueRulePresentation(rule.Id, item.Id, snapshot.ActorId, scoped ? matchedScope : scope,
                                 snapshot.Revision, settings.Revision, actions))
                         {
                             presentationChanged = true;
                             if (actions.Length > 0) presentationQueued++;
                         }
                     }
                     catch (global::DeletionQueue.Core.QueueException error) when (error.Code is "PresentationStorageLimit" or "PresentationChanged")
                     { presentationBlocked++; }
                 }
                 if (!proposes) continue;
                var latest = latestByRule.GetValueOrDefault((rule.Id, item.Id));
                 var prior = (latest is not null || legacyReceipts?.Contains(item.Id) == true) && !RequestContributions.CanReplaceReceipt(latest, rule.Id);
                 var excluded = exclusions?.Contains(item.Id) == true;
                 matched++;
                 if (matched > skipMatches && matches.Count < 100)
                     matches.Add(new { ruleId = rule.Id, itemId = item.Id, title = RuleTargets.Title(item), alreadySubmitted = prior,
                         excluded, requestId = latest?.Id, status = latest?.Status.ToString(), earliest = latest?.NotBefore,
                         approvalDeadline = latest?.Terminal == false ? latest.ApprovalDeadline : null,
                         nextDelay = latest is null ? null : RequestWorkflowRules.NextDelay(queueState!, latest, now) });
                 if (preview || excluded || prior || !queue.Available) continue;
                if (!store.Current(snapshot.Revision) || !NativeAccess.Administrator(users,snapshot.ActorId)) throw new InvalidOperationException("Configuration or native authorization changed; run stopped");
                JsonElement submitted;
                try { submitted = await queue.SubmitAsync(new(Guid.NewGuid(), snapshot.ActorId, item.Id, rule.Id) { ConfigurationRevision = snapshot.Revision }, ct); }
                catch (global::DeletionQueue.Core.QueueException e) when (e.Code is "PriorRemovalDeclined" or "AlreadyClaimed" or "HistoricalTargetReviewRequired" or "HistoricalKeepActive" or "ArrScopeConflict")
                { continue; }
                if (submitted.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String && status.GetString() == "already-submitted") continue;
                if (!submitted.TryGetProperty("proposalId", out var proposalId) || proposalId.ValueKind == JsonValueKind.Null) {
                    if (!submitted.TryGetProperty("reviewId", out var reviewId) || !reviewId.TryGetGuid(out var pendingReview) || pendingReview == Guid.Empty) throw new InvalidOperationException("Request submission was not acknowledged");
                    if (submitted.TryGetProperty("status", out var submissionStatus) && submissionStatus.ValueKind == JsonValueKind.String && submissionStatus.GetString() == "declined") continue;
                    awaitingReview++; continue;
                }
                if (!proposalId.TryGetGuid(out var createdProposal) || createdProposal == Guid.Empty) throw new InvalidOperationException("Request submission was not acknowledged");
                count++;
                        }
                        if(page.Length<pageSize)break;
                        previousPage = pageIds;
                        anchor = page[^1].Id;
                        offset=checked(offset+page.Length);
                    }
                }
            }
            // Jellyfin owns task history. A scan alone changes no rule or receipt.
            if (presentationChanged)
            {
                try { await presentation!.SyncAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception) { /* The durable presentation intents remain queued for the scheduled sync. */ }
            }
            if (preview && !store.Current(snapshot.Revision, requireEnabled:false)) throw new InvalidOperationException("Rule changed");
            return new { preview, submitted = count, awaitingReview, presentationQueued, presentationBlocked, scanned, matched, matches, limited=matched-skipMatches>matches.Count };
        } finally { gate.Release(); }
    }
}
public sealed record SaveRules(Configuration Configuration, bool ConfirmAutomation);
public sealed record TestCircuit(Rule Rule, Guid ItemId, Guid LibraryId) { public LibraryFilter[]? Filters {get;init;} }
public sealed record RuleDocument(Rule[] Rules, LibraryFilter[]? Filters, CanvasView? View, int Version = 1, string? Format = null);
public sealed record TestableMedia(LibraryFilter Filter,string Search) { public Guid? CollectionId { get; init; } public string? TargetScope { get; init; } }
public sealed record RunRule(long Revision,bool ConfirmSubmission);
public sealed class RuleApiFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context) {
        if (context.Exception is OperationCanceledException) return;
        context.Result = context.Exception is UnauthorizedAccessException ? new ForbidResult() :
            new ObjectResult(new { reason = "Rule operation unavailable. Review configuration, revision and dependencies." }) { StatusCode = context.Exception is InvalidOperationException ? 409 : 503 };
        context.ExceptionHandled = true;
    }
}
[ApiController, Authorize, RequestSizeLimit(262144), TypeFilter(typeof(RuleApiFilter))]
[Route("DeletionQueue/admin/rules"), TypeFilter(typeof(Jellyfin.Plugin.DeletionQueue.Api.QueueApiFilter), Arguments = new object[] { 262144 })]
public sealed class RuleController(RuleStore store, RuleRunner runner, IUserManager users, DeletionRequestsClient queue, ILibraryManager library,
    Jellyfin.Plugin.DeletionQueue.QueueRuntime? runtime = null) : ControllerBase
{
    [HttpPost("media/testable")] public async Task<IActionResult> Testable(TestableMedia body,CancellationToken ct) {NativeAccess.Require(users,User);Response.Headers.CacheControl="no-store";return Ok(await runner.TestableAsync(body.Filter,body.Search,ct,Guid.Parse(User.FindFirstValue("Jellyfin-UserId")!),body.CollectionId,body.TargetScope));}
    [HttpPost("test")] public async Task<IActionResult> Test(TestCircuit body,CancellationToken ct) { NativeAccess.Require(users,User);Response.Headers.CacheControl="no-store";return Ok(await runner.TestAsync(body.Rule,body.ItemId,body.LibraryId,ct,body.Filters,Guid.Parse(User.FindFirstValue("Jellyfin-UserId")!))); }
    [HttpGet("media")] public IActionResult Media([FromQuery]Guid libraryId,[FromQuery]string search="",[FromQuery]Guid? collectionId=null,[FromQuery]string? targetScope=null) {
        NativeAccess.Require(users,User);Response.Headers.CacheControl="no-store";
        if(libraryId==Guid.Empty||search.Length>100)return BadRequest();
        NativeAccess.RequireLibraries(library,[libraryId]);
        if(collectionId is {} collection && library.GetItemById(collection) is not MediaBrowser.Controller.Entities.Movies.BoxSet)throw new InvalidOperationException("Collection unavailable");
        return Ok(library.GetItemList(new InternalItemsQuery{ParentId=collectionId is null?libraryId:Guid.Empty,AncestorIds=collectionId is null?[]:[libraryId],DescendantOfId=collectionId,Recursive=true,SearchTerm=search,IncludeItemTypes=RuleTargets.Kinds(targetScope),Limit=50}).Select(i=>new{i.Id,title=RuleTargets.Title(i),year=i.ProductionYear}));
    }
    [HttpGet] public IActionResult Get() {
        NativeAccess.Require(users, User);
        var state = runtime?.Read();
        var saved = store.Read(s => s.Configuration);
        return Ok(new { configuration = saved, queueAvailable = queue.Available, fields = RuleEngine.Fields, metadata = MetadataCatalog.Fields,
              ruleWorkflows = state?.RuleWorkflows?.Automatic.Select(rule => new { rule.RuleId, rule.Enabled }),
              entryPoints = state?.RuleWorkflows?.Manual.Select(rule => new { rule.Id, rule.Kind, rule.Priority, rule.Enabled, rule.Name, rule.Description, rule.Authority }),
             artworkPresets = state?.Presentation.Settings.ArtworkPresets?.Select(p => new { p.Id, p.Name, p.Inputs }),
             collectionPresets = state?.Presentation.Settings.CollectionPresets,
             artworkFields = MetadataCatalog.Fields.Where(CircuitRules.ArtworkField).Select(field => field.Id),
            metadataUsers=users.GetUsers().Where(u=>!u.HasPermission(Jellyfin.Database.Implementations.Enums.PermissionKind.IsDisabled)).Take(500).Select(u=>new{u.Id,name=u.Username}),
            libraries = library.GetVirtualFolders().Where(f => Guid.TryParse(f.ItemId, out _)).Take(500)
                .Select(f => new { id = Guid.Parse(f.ItemId), f.Name, type = f.CollectionType.ToString() }),
             collections = library.GetItemList(new InternalItemsQuery { IncludeItemTypes=[BaseItemKind.BoxSet],Recursive=true,Limit=501 }).Take(500).Select(i=>new{i.Id,i.Name}),
             legacyRuntimeLoaded = AutomationOwnership.LegacyRuntimeLoaded });
    }
    [HttpPost("import")]
    public IActionResult Import(Jellyfin.Plugin.DeletionQueue.Api.ImportWorkflow body)
    {
        NativeAccess.Require(users, User);
        var json = global::DeletionQueue.Core.Workflows.WorkflowDocuments.Read(body.Document);
        var document = json.ValueKind == JsonValueKind.Array
            ? new RuleDocument(global::DeletionQueue.Core.Workflows.WorkflowDocuments.Decode<Rule[]>(json), null, null)
            : global::DeletionQueue.Core.Workflows.WorkflowDocuments.Decode<RuleDocument>(json);
        if (document.Rules is null || document.Version is not (1 or 2) || document.Format is not (null or "deletion-requests-rules") ||
            document.Version == 1 && document.Rules.Any(rule => rule?.TargetScope is not null))
            throw new InvalidOperationException("Unsupported rule document version");
        var configuration = new Configuration(0, false, Guid.Empty, Guid.Empty, 24, document.Rules)
        { Filters = document.Filters, View = document.View ?? new(1, 0, 0) };
        RuleEngine.Validate(configuration);
        return Ok(document with { Rules = document.Rules.Select(rule => rule with { Enabled = false }).ToArray() });
    }
    [HttpPost("import-circuit")]
    public IActionResult ImportCircuit(Jellyfin.Plugin.DeletionQueue.Api.ImportWorkflow body)
    {
        NativeAccess.Require(users, User);
        var circuit = global::DeletionQueue.Core.Workflows.WorkflowDocuments.Decode<RuleCircuit>(
            global::DeletionQueue.Core.Workflows.WorkflowDocuments.Read(body.Document));
        CircuitRules.Validate(circuit);
        return Ok(circuit);
    }
    [HttpPut] public IActionResult Save(SaveRules body) {
        NativeAccess.Require(users, User);
        if (body.Configuration?.Rules is null) throw new InvalidOperationException("Invalid rule configuration");
        // The authenticated administrator authorizes automation; this identity is
        // not Seerr requester metadata and cannot be supplied by the browser.
        var saved = store.Read(s => s.Configuration);
        var configuration = body.Configuration with {
            ActorId = saved.ActorId == Guid.Empty || !NativeAccess.Administrator(users,saved.ActorId) ? Guid.Parse(User.FindFirstValue("Jellyfin-UserId")!) : saved.ActorId,
            LibraryId = saved.LibraryId,
            Rules = runtime is null ? body.Configuration.Rules : body.Configuration.Rules.Select(rule => rule is null ? null! :
                rule with { HandlerId = saved.Rules.SingleOrDefault(old => old.Id == rule.Id)?.HandlerId ?? "default" }).ToArray()
        };
        try { RuleEngine.Validate(configuration); }
        catch (InvalidOperationException) { throw new global::DeletionQueue.Core.QueueException("InvalidRuleConfiguration"); }
        if (saved.Rules.Any(old => old.Enabled && configuration.Rules.Any(rule =>
                rule.Id == old.Id && rule.Enabled && rule.TargetScope != old.TargetScope)))
            throw new global::DeletionQueue.Core.QueueException("DisableRuleBeforeChangingTarget");
        if (runtime is not null) {
            var queueState = runtime.Read();
            var executable = configuration.Rules.Where(rule => rule.Enabled &&
                (rule.Circuit is null || rule.Circuit.Nodes.Single(node => node.Kind == "delete").Inputs[0] != ""));
             var owned = queueState.RuleWorkflows;
             if (executable.Any(rule => owned?.Automatic.Any(workflow => workflow.RuleId == rule.Id && workflow.Enabled) != true))
                 throw new global::DeletionQueue.Core.QueueException("RuleWorkflowUnavailable");
            var presets = queueState.Presentation.Settings;
            foreach (var node in configuration.Rules.Where(rule => rule.Enabled)
                         .SelectMany(rule => rule.Circuit?.Nodes ?? []).Where(CircuitRules.Presentation))
            {
                 if (node.Kind == "artwork" ? !presets.MatchesArtwork(node.PresetId, node.ArtworkInputs) :
                     node.CollectionId is { } id ? library.GetItemById(id) is not MediaBrowser.Controller.Entities.Movies.BoxSet : !presets.MatchesCollection(node.PresetId))
                    throw new global::DeletionQueue.Core.QueueException(node.Kind == "artwork" ? "ArtworkInputsChanged" : "CollectionUnavailable");
            }
        }
        global::Jellyfin.Plugin.DeletionQueue.LiveIdentity.RequireSameOrigin(Request);
        if (configuration.Enabled && (!body.ConfirmAutomation ||
            !queue.Available && !(runtime is not null && configuration.Rules.Any(rule => rule.Enabled && rule.Circuit?.Nodes.Any(CircuitRules.Presentation) == true)) ||
            !NativeAccess.Administrator(users, configuration.ActorId))) return BadRequest(new { reason = "Explicit confirmation, an authorized automation identity and Deletion Requests are required" });
        var updated = store.Write(s => { NativeAccess.Require(users, User); if (s.Configuration.Revision != body.Configuration.Revision || s.Configuration.Revision != saved.Revision) throw new global::DeletionQueue.Core.QueueException("RevisionChanged");
            if(s.Configuration.Rules.Any(old=>body.Configuration.Filters?.Any(f=>f.Id==old.Id)==true) || (s.Configuration.Filters??[]).Any(old=>body.Configuration.Rules.Any(r=>r.Id==old.Id)))throw new InvalidOperationException("Card type cannot change");
             s.Configuration = configuration with { Revision = checked(s.Configuration.Revision + 1) };
              return s.Configuration; });
        var removed = saved.Rules.Select(rule => rule.Id).Except(updated.Rules.Select(rule => rule.Id), StringComparer.Ordinal).ToHashSet();
        if (runtime is not null && removed.Count > 0)
        {
            try
            {
                // Rule deletion commits first. A leftover graph cannot create work
                // because intake also requires a current enabled rule in the rules store.
                runtime.Write(Guid.NewGuid(), "administrator", "RequestWorkflowsChanged", state =>
                {
                    var owned = state.RuleWorkflows;
                    if (owned is null) return false;
                    var liveIds = store.ReadForQueue(current => current.Configuration.Rules.Select(rule => rule.Id).ToHashSet(StringComparer.Ordinal));
                    var retained = owned.Automatic.Where(workflow => !removed.Contains(workflow.RuleId) || liveIds.Contains(workflow.RuleId)).ToArray();
                    if (retained.Length != owned.Automatic.Length)
                        state.RuleWorkflows = owned with { Revision = checked(owned.Revision + 1), Automatic = retained };
                    return true;
                });
            }
            catch (Exception error) when (error is global::DeletionQueue.Core.QueueException or global::DeletionQueue.Infrastructure.IntegrityException)
            {
                // The committed rule deletion remains effective. Do not replay the save.
            }
        }
        runtime?.RequestReevaluation();
        return Ok(updated);
    }
    [HttpGet("{id}/matches")]
    public async Task<IActionResult> Matches(string id, [FromQuery] long revision, [FromQuery] int skip, CancellationToken ct)
    {
        NativeAccess.Require(users, User);
        Response.Headers.CacheControl = "no-store";
        if (skip < 0 || skip % 100 != 0) return BadRequest();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(90));
        var result = await runner.RunAsync(true, budget.Token, id, revision, skip);
        NativeAccess.Require(users, User);
        return Ok(result);
    }
    [HttpPost("{id}/run")] public async Task<IActionResult> Run(string id,RunRule body,CancellationToken ct) {
        NativeAccess.Require(users,User);
        if (!body.ConfirmSubmission) throw new InvalidOperationException("Confirm the run first");
        return Ok(await runner.RunAsync(false,ct,id,body.Revision));
    }
}
