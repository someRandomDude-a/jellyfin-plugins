using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AccountHub.Api;
using Microsoft.Data.Sqlite;

namespace AccountHub.Notifications;

public sealed partial class NotificationService(NotificationStore store, INotificationHost host, NotificationOptions options)
{
    public async Task<string> InboxReceiptAsync(string json, CancellationToken ct)
    {
        if (Encoding.UTF8.GetByteCount(json) > 4096) throw new NotificationException("invalid_request", "Receipt request too large", 413);
        var query = JsonSerializer.Deserialize<NotificationReceiptQuery>(json, Contract.Json);
        if (query is null || query.Version != 1 || query.Source is not { Length: > 0 and <= 100 } ||
            !options.Sources.Contains(query.Source) || query.EventId == Guid.Empty || query.UserId == Guid.Empty ||
            query.ActiveInboxRowId == Guid.Empty)
            throw new NotificationException("invalid_request", "Invalid receipt request");
        ct.ThrowIfCancellationRequested();
        var found = store.ProducerInboxReceipt(query);
        if (found is not { } row || !await host.UserExistsAsync(query.UserId, ct) ||
            row.Event.AdminOnly && !await host.IsAdministratorAsync(query.UserId, ct) ||
            query.ActiveInboxRowId is { } id &&
                !(store.InboxItemForOpen(query.UserId, id, includeAdmin: true) is { Row.Dismissed: false, Row.Event.EventId: var current, Blocked: false } && current == query.EventId) ||
            !await host.CanAccessNotificationAsync(query.UserId, row.Event, ct))
            return Contract.Serialize(new NotificationInboxReceipt(1, "unavailable"));
        // Current scope is rechecked by the producer access provider. Stored native
        // read state is observational, never consent, login proof or device display.
        return Contract.Serialize(new NotificationInboxReceipt(1, "created", row.CreatedAt, row.Event.FirstViewedAt));
    }
    public static readonly string[] Operations = ["hello", "health", "notifications.register", "notifications.publish", "notifications.upsert", "notifications.publishBatch", "audit.publish"];
    public NotificationCatalogEntry[] Catalog()
    {
        foreach (var registration in host.NotificationRegistrations) {
            try { Register(registration); }
            catch (NotificationException) { /* An invalid optional descriptor must not hide other producers' inboxes. Publication for that producer still fails validation. */ }
        }
        return store.NotificationTypes();
    }
    public NotificationCatalogEntry[] CatalogForOpen()
    {
        var catalogs=store.NotificationTypes().ToDictionary(value=>value.Source,StringComparer.Ordinal);
        foreach(var registration in host.NotificationRegistrations){
            try{
                Validation.Registration(registration,options);
                if(catalogs.Count>=100&&!catalogs.ContainsKey(registration.Source))continue;
                catalogs.TryGetValue(registration.Source,out var previous);
                catalogs[registration.Source]=store.ProjectRegistration(registration,previous);
            }catch(NotificationException){ }
        }
        return catalogs.Values.ToArray();
    }
    public bool EligibleBlockedOpen(Guid user,NotificationEvent entry,NotificationCatalogEntry[] catalogs){
        var preferences=store.Preferences(user);
        return InboxEnabled(preferences, entry, DefaultsFor(entry, catalogs));
    }
    public void Register(NotificationRegistration registration) {
        Validation.Registration(registration, options);
        var catalogs = store.NotificationTypes();
        Validation.Require(catalogs.Length < 100 || catalogs.Any(catalog => catalog.Source == registration.Source), "Producer registry capacity reached");
        if (catalogs.Any(catalog => catalog.Source == registration.Source && catalog.RequireAccess)) registration = registration with { RequireAccess = true };
        store.RegisterTypes(registration);
    }
    public void SaveLayout(NotificationLayoutUpdate update) { Validation.Layout(update.Layout); store.SaveNotificationLayout(update); }
    public void SaveDefaults(NotificationDefaultsUpdate update) { Validation.Defaults(update.Defaults); store.SaveNotificationDefaults(update); }
    public void SaveGrouping(NotificationGroupingUpdate update) => store.SaveNotificationGrouping(update);
    private static string CatalogSource(NotificationEvent entry) =>
        entry.Source == "account-hub" && entry.Type.StartsWith("library.", StringComparison.Ordinal) ? "notifications" : entry.Source;
    private static NotificationTypeDefinition? Definition(NotificationEvent entry, IEnumerable<NotificationCatalogEntry> catalogs) => catalogs.FirstOrDefault(catalog => catalog.Source == CatalogSource(entry))?.Types
        .Where(type => type.Type == entry.Type || type.Type == "*" || type.Type.EndsWith(".*", StringComparison.Ordinal) && entry.Type.StartsWith(type.Type[..^1], StringComparison.Ordinal))
        .OrderByDescending(type => type.Type == entry.Type ? int.MaxValue : type.Type.Length).FirstOrDefault();
    internal static NotificationDefaults? DefaultsFor(NotificationEvent entry, IEnumerable<NotificationCatalogEntry> catalogs) => Definition(entry, catalogs)?.Defaults;
    internal static NotificationSettingsScope SettingsScope(NotificationEvent entry, NotificationCatalogEntry[] catalogs, bool administrator)
    {
        var definition = Definition(entry, catalogs);
        return new(CatalogSource(entry), definition is not null && (administrator || definition.Recipients != "administrators") ? definition.Type : "*");
    }
    public string? PushDestination(NotificationEvent entry,IEnumerable<NotificationCatalogEntry> catalogs)=>Definition(entry,catalogs)?.PushNavigation=="link"&&Validation.SafeLink(entry.Link,options)?entry.Link:null;
    internal static string SharedSummary(NotificationEvent entry,IEnumerable<NotificationCatalogEntry> catalogs)
    {
        var definition=Definition(entry,catalogs);
        // Shared channels receive only static registered descriptions, never
        // personal message text, media names, audience IDs or action credentials.
        return definition is null?"A plugin reported an update. Open Jellyfin to review.":definition.Name+" — "+definition.Trigger+". Open Jellyfin to review.";
    }
    [GeneratedRegex(@"^(.+?) · Season ([0-9]+), episode ([0-9]+)\s*\n(.+)$", RegexOptions.NonBacktracking)]
    private static partial Regex EpisodeSummary();

    public static NotificationEvent Present(NotificationEvent entry, IEnumerable<NotificationCatalogEntry> catalogs)
    {
        var definition = Definition(entry, catalogs);
        var presented = entry;
        if (entry.Source is "notifications" or "account-hub" && entry.Type is "library.movie.added" or "library.episode.added")
        {
            if (entry.Type == "library.movie.added" && entry.Title == "New movie available" && entry.Body is { Length: > 0 and <= 200 } && !entry.Body.Contains('\n'))
                presented = entry with { Title = entry.Body, Body = "" };
            else if (entry.Type == "library.episode.added" && EpisodeSummary().Match(entry.Body) is { Success: true } episode)
            {
                var series = episode.Groups[1].Value;
                var code = $"S{episode.Groups[2].Value.PadLeft(2, '0')}E{episode.Groups[3].Value.PadLeft(2, '0')}";
                var name = episode.Groups[4].Value;
                presented = entry with
                {
                    Title = $"{series} · {code}",
                    Body = name == series || name == code || name == $"{series} {code}" ? "" : name
                };
            }
        }
        if (definition is null) return presented;
        return presented with
        {
            Layout = definition.Layout with { ExpireAfterViewHours = entry.Layout?.ExpireAfterViewHours },
            Body = string.IsNullOrWhiteSpace(definition.Layout.MessageTemplate) ? presented.Body :
                definition.Layout.MessageTemplate.Replace("{media}", presented.Title, StringComparison.Ordinal)
                    .Replace("{days}", entry.Metadata?.GetValueOrDefault("days") ?? "", StringComparison.Ordinal)
        };
    }
    public async Task<NotificationEvent> PresentAsync(Guid user, NotificationEvent entry, NotificationCatalogEntry[] catalogs, CancellationToken ct,
        bool includeCommands = true)
    {
        var presented = Present(entry, catalogs);
        var definition = Definition(entry, catalogs);
        if (!includeCommands) presented = presented with { Commands = [] };
        else if (definition?.Commands.Length > 0) {
            try {
                var commands = await host.NotificationCommandsAsync(user, entry, null, ct);
                Validation.Require(commands.Length <= 5 && commands.All(command => command is not null && definition.Commands.Contains(command.Id) && command.Label is { Length: > 0 and <= 60 } && command.Snapshot is { Length: <= 200 }) && commands.Select(command => command.Id).Distinct().Count() == commands.Length, "Invalid projected commands");
                presented = presented with { Commands = commands, Actions = definition.KeepNavigationActions || commands.Length == 0 ? entry.Actions : [] };
            } catch (Exception error) when (error is not OperationCanceledException) {
                // An unavailable optional action provider must not hide other inbox entries.
                presented = presented with { Commands = [] };
            }
        }
        var preferences = store.Preferences(user);
        var defaults = definition?.Defaults;
        var enabled = InboxEnabled(preferences, entry, defaults);
        // A previously delivered row can stay in history, but turning its category
        // off must also stop queued/recent popups, not promote it via a fallback.
        var catalog=catalogs.FirstOrDefault(value=>value.Source==(entry.Source=="account-hub"&&entry.Type.StartsWith("library.",StringComparison.Ordinal)?"notifications":entry.Source));
        NotificationGroup? group=null;
        if(entry.Severity!="critical" && catalog?.Grouping is {} grouping && CategoryGroupingEnabled(user,entry,catalog,preferences)
            && entry.Metadata?.GetValueOrDefault(grouping.MetadataKey) is {Length:>0 and <=500} key) {
            var label=grouping.LabelKey is null?null:entry.Metadata.GetValueOrDefault(grouping.LabelKey);
            var text=label is null?"":new string(label.Where(c=>!char.IsControl(c)).Take(200).ToArray());
            group=new(Validation.Hash(catalog.Source+"\0"+key),string.IsNullOrWhiteSpace(text)?grouping.Name:text){Source=catalog.Source};
        }
        return presented with { Importance = enabled ? Importance(preferences, entry, defaults?.Importance) : "silent", Group=group };
    }
    private bool CategoryGroupingEnabled(Guid user, NotificationEvent entry, NotificationCatalogEntry catalog, Preference[] preferences)
    {
        var definitions = catalog.PreferenceCategories ?? [];
        var exactDefinition = definitions.FirstOrDefault(category => category.Type == entry.Type);
        if(exactDefinition is { Groupable: false })return false;
        var choices = store.CategoryGroupingPreferences(user).Where(value => value.Source == catalog.Source).ToArray();
        var exact = choices.Where(value => Matches(value.Type,entry.Type) && catalog.Types.Any(type => type.Type==value.Type) && definitions.FirstOrDefault(category=>category.Type==value.Type)?.Groupable!=false)
            .OrderByDescending(value=>value.Type==entry.Type).ThenByDescending(value=>value.Type.Length).FirstOrDefault();
        if (exact?.Enabled is { } selected) return selected;
        var applicable = definitions.Where(category => category.Groupable && category.AppliesTo.Any(type => Matches(type, entry.Type)) && Enabled(preferences,entry with{Source=catalog.Source,Type=category.Type},"in-app",category.DefaultEnabled) &&
            (category.MatchMetadataKey is null || (entry.Metadata?.GetValueOrDefault(category.MatchMetadataKey) ?? "").Split(',').Contains(category.MatchMetadataValue)) &&
            !category.DisabledBy.Any(parent => Enabled(preferences, entry with { Source = catalog.Source, Type = parent }, "in-app", definitions.Single(other => other.Type == parent).DefaultEnabled)))
            .Select(category => choices.FirstOrDefault(value => value.Type == category.Type)?.Enabled).Where(value => value.HasValue).ToArray();
        if (applicable.Length > 0) return applicable.All(value => value == true);
        return store.GroupingPreferences(user).FirstOrDefault(value => value.Source == catalog.Source)?.Enabled ?? catalog.Grouping!.DefaultEnabled;
    }
    public async Task InvokeCommandAsync(Guid user, NotificationEvent entry, NotificationCommandRequest request, CancellationToken ct)
    {
        var catalogs = Catalog();
        Validation.Require(request.CommandId != Guid.Empty && request.Snapshot is { Length: <= 200 }, "Invalid action request");
        var projected = await PresentAsync(user, entry, catalogs, ct);
        if (projected.Commands?.Any(command => command.Id == request.Id && command.Enabled && !command.Interactive && command.Revision == request.Revision && command.Snapshot == request.Snapshot) != true)
            throw new NotificationException("action_changed", "Request changed. Refresh and try again.", 409);
        await host.NotificationCommandsAsync(user, entry, request, ct);
    }

    // The internal Hub endpoint must be able to validate and commit an audit
    // without initializing Notifications storage or its protection provider.
    public static Task<string> DispatchHubAsync(string json, CancellationToken ct, INotificationHost auditOwner,
        Func<NotificationService> notifications) =>
        DispatchCoreAsync(json, ct, notifications, auditOwner, null, null);

    public Task<string> DispatchAsync(string json, CancellationToken ct, ProducerIdentity? producer = null, string? requiredOperation = null) =>
        DispatchCoreAsync(json, ct, () => this, null, producer, requiredOperation);

    private static readonly NotificationOptions HubAuditOptions = new() { DatabasePath = string.Empty };

    private static async Task<string> DispatchCoreAsync(string json, CancellationToken ct, Func<NotificationService> notifications,
        INotificationHost? auditOwner, ProducerIdentity? producer, string? requiredOperation)
    {
        try
        {
            if (Encoding.UTF8.GetByteCount(json) > Contract.BatchLimit) throw new NotificationException("invalid_request", "Request too large", 413);
            var request = JsonSerializer.Deserialize<Request>(json, Contract.Json);
            if (request is null || request.ApiVersion != "1" || request.RequestId == Guid.Empty || request.Payload.ValueKind != JsonValueKind.Object)
                throw new NotificationException("invalid_request", "Invalid v1 envelope");
            if (requiredOperation is not null && request.Operation != requiredOperation && !(requiredOperation == "notifications.publish" && request.Operation is "notifications.publishBatch" or "notifications.upsert"))
                throw new NotificationException("unauthorized", "Operation not permitted", 403);
            if (request.Operation == "audit.publish" && auditOwner is not null)
                return Contract.Serialize(Contract.Success(await PublishAuditAsync(request.Payload, auditOwner, HubAuditOptions, producer, ct)));
            return await notifications().DispatchValidatedAsync(request, producer, ct);
        }
        catch (NotificationException ex) { return Contract.Serialize(Contract.Failure(ex.Code, ex.Message, ex.Status >= 500)); }
        catch (JsonException) { return Contract.Serialize(Contract.Failure("invalid_request", "Invalid JSON")); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return Contract.Serialize(Contract.Failure("unavailable", "Host unavailable", true)); }
    }

    private static async Task<object> PublishAuditAsync(JsonElement payload, INotificationHost owner, NotificationOptions policy,
        ProducerIdentity? producer, CancellationToken ct)
    {
        if (Encoding.UTF8.GetByteCount(payload.GetRawText()) > Contract.EventLimit) throw new NotificationException("rejected", "Audit too large");
        var audit = payload.Deserialize<AuditEvent>(Contract.Json) ?? throw new NotificationException("invalid_request", "Missing audit");
        Validation.Audit(audit, policy, producer);
        return await owner.AppendAuditAsync(audit, ct);
    }

    private async Task<string> DispatchValidatedAsync(Request request, ProducerIdentity? producer, CancellationToken ct)
    {
            object data;
            switch (request.Operation)
            {
                case "hello": data = new { hostVersion = "0.1.0", apiVersion = "1", operations = Operations }; break;
                case "health": data = new { ready = store.Healthy(), hostVersion = "0.1.0", schemaVersion = 1, storageSchemaVersion = 2, features = new[] { "inbox", "discord", "webhook", "registered-types", "layouts", "admin-alerts", "scoped-access", "commands", "upsert", "push-claims", "category-controls", "category-grouping" } }; break;
                case "notifications.register":
                    if (producer is not null) throw new NotificationException("unauthorized", "Only internal plugins can register types", 403);
                    Register(request.Payload.Deserialize<NotificationRegistration>(Contract.Json) ?? throw new NotificationException("invalid_request", "Missing registration"));
                    data = new { status = "registered" }; break;
                case "notifications.publish": data = await PublishAsync(request.Payload, ct, producer); break;
                case "notifications.upsert": data = await PublishAsync(request.Payload, ct, producer, true); break;
                case "notifications.publishBatch":
                    if (!request.Payload.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array || events.GetArrayLength() is < 1 or > 50)
                        throw new NotificationException("invalid_request", "Batch requires 1-50 events");
                    var results = new List<object>();
                    foreach (var element in events.EnumerateArray())
                    {
                        var eventId = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("eventId", out var id) ? id.ToString() : null;
                        try { results.Add(new { eventId, result = Contract.Success(await PublishAsync(element, ct, producer)) }); }
                        catch (NotificationException ex) { results.Add(new { eventId, result = Contract.Failure(ex.Code, ex.Message, ex.Status >= 500) }); }
                        catch (JsonException) { results.Add(new { eventId, result = Contract.Failure("invalid_request", "Invalid event JSON") }); }
                        catch (SqliteException) { results.Add(new { eventId, result = Contract.Failure("unavailable", "Storage unavailable", true) }); }
                    }
                    data = new { results }; break;
                case "audit.publish":
                    data = await PublishAuditAsync(request.Payload, host, options, producer, ct); break;
                default: return Contract.Serialize(Contract.Failure("unsupported_operation", "Unknown operation"));
            }
            return Contract.Serialize(Contract.Success(data));
    }

    private async Task<PublishResult> PublishAsync(JsonElement payload, CancellationToken ct, ProducerIdentity? producer, bool upsert = false)
    {
        Validation.Require(Encoding.UTF8.GetByteCount(payload.GetRawText()) <= Contract.EventLimit, "Event too large");
        var entry = payload.Deserialize<NotificationEvent>(Contract.Json) ?? throw new NotificationException("invalid_request", "Missing event");
        return await PublishAsync(entry, Validation.Hash(payload.GetRawText()), ct, producer, upsert);
    }

    public Task<PublishResult> PublishLibraryAsync(NotificationEvent entry, CancellationToken ct) {
        Validation.Require(entry.Source is "notifications" or "account-hub" && entry.Type is "library.movie.added" or "library.episode.added" && !entry.AdminOnly && entry.Severity=="info" && entry.Metadata?.ContainsKey("itemId")==true,"Invalid owned library event");
        return PublishAsync(entry,Validation.Hash(Contract.Serialize(entry)),ct,legacyLibrary:entry.Source=="account-hub");
    }
    public async Task<PublishResult> PublishAsync(NotificationEvent entry, string hash, CancellationToken ct, ProducerIdentity? producer = null, bool upsert = false, bool legacyLibrary = false)
    {
        var registrations = host.NotificationRegistrations.Where(registration => registration.Source == entry.Source).ToArray();
        var catalogs = store.NotificationTypes();
        var registered = catalogs.FirstOrDefault(catalog => catalog.Source == entry.Source);
        Validation.Event(entry, options, producer, registered is not null || registrations.Length > 0);
        // Acknowledged events do not depend on today's directory/link/preferences availability.
        if (upsert) Validation.Require(!string.IsNullOrWhiteSpace(entry.DedupeKey), "Upsert requires a stable dedupe key");
        if (store.TryDuplicate(entry, hash, upsert) is { } duplicate) return duplicate;
        foreach (var registration in registrations) Register(registration);
        if (registrations.Length != 0)
        {
            catalogs = store.NotificationTypes();
            registered = catalogs.FirstOrDefault(catalog => catalog.Source == entry.Source);
        }
        var definition = Definition(entry, catalogs);
        Validation.Require(legacyLibrary || (registered is null ? options.Sources.Contains(entry.Source) : registered.Types.Any(type=>Matches(type.Type,entry.Type))), "Unregistered notification type");
        if (definition is not null) {
            Validation.Require(definition.Recipients == "event" || entry.AdminOnly == (definition.Recipients == "administrators"), "Registered recipient policy denied");
            Validation.Require(entry.Actions is null || entry.Actions.All(action => definition.Actions.Any(allowed => allowed.Label == action.Label)), "Undeclared notification action");
            entry = entry with { Layout = definition.Layout, Actions = entry.Actions?.Select(action => action with { Size = definition.Actions.First(allowed => allowed.Label == action.Label).Size }).ToArray() };
        }
        if (registered?.RequireAccess == true && !entry.AdminOnly && !legacyLibrary) {
            if (!host.NotificationAccessAvailable(entry.Source)) throw new NotificationException("unavailable", "Producer permission provider unavailable", 503);
            var metadata = new Dictionary<string, string>(entry.Metadata ?? []) { ["notificationAccess"] = "required" };
            entry = entry with { Metadata = metadata };
        }
        var audience = (entry.AdminOnly ? await host.AdministratorsAsync(ct) : entry.Audience).Distinct().ToArray();
        Validation.Require(audience.Length <= options.MaxAudience, "Audience exceeds host limit");
        var settings = store.Settings(false);
        if (entry.Layout?.ExpireAfterViewHours is { } hours && hours > settings.NotificationDays * 24)
            entry = entry with { Layout = entry.Layout with { ExpireAfterViewHours = settings.NotificationDays * 24 } };
        var routes = settings.Routes.Where(r => (entry.Severity == "critical" || definition?.Defaults?.Available != false) && entry.Type != "notifications.delivery.failed" &&
            (!r.AdminOnly || entry.AdminOnly) && Matches(r.Source, entry.Source) && Matches(r.Type, entry.Type)).ToArray();
        var hasDirect = routes.Any(r => r.DirectMessage);
        var mandatory = entry.Severity == "critical";
        var fanout = new List<(Guid, bool, Route[], string?)>();
        var publicRoutes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var user in audience)
        {
            ct.ThrowIfCancellationRequested();
            if (!await host.UserExistsAsync(user, ct)) { if (entry.Type.StartsWith("library.", StringComparison.Ordinal)) continue; Validation.Require(false, "Unknown recipient"); }
            if (!await host.CanAccessNotificationAsync(user, entry, ct)) continue;
            if (entry.AdminOnly && !await host.IsAdministratorAsync(user, ct)) continue;
            var prefs = mandatory ? Array.Empty<Preference>() : store.Preferences(user);
            var inbox = InboxEnabled(prefs, entry, definition?.Defaults);
            var link = hasDirect && (mandatory || Enabled(prefs, entry, "discord", definition?.Defaults?.Discord ?? false)
                && CategoryEnabled(prefs, entry, "discord")) ? await host.DiscordLinkAsync(user, ct) : null;
            var selected = new List<Route>();
            foreach (var route in routes)
            {
                if (route.DirectMessage)
                {
                    if (link is null) continue;
                    selected.Add(route with { Destination = link });
                }
                // Private user events NEVER enter shared channels or webhooks.
                else if (entry.AdminOnly && route.AdminOnly && publicRoutes.Add(route.Id)) selected.Add(route);
            }
            fanout.Add((user, inbox, selected.ToArray(), link));
        }
        return store.Accept(entry, hash, fanout, upsert);
    }
    internal static bool Matches(string rule, string value) => rule == "*" || rule == value || rule.EndsWith(".*",StringComparison.Ordinal)&&value.StartsWith(rule[..^1],StringComparison.Ordinal);
    internal static bool InboxEnabled(Preference[] prefs, NotificationEvent entry, NotificationDefaults? defaults) =>
        entry.Severity == "critical" || defaults?.Available != false &&
        Enabled(prefs, entry, "in-app", defaults?.InApp ?? true) && CategoryEnabled(prefs, entry, "in-app");
    internal static bool Enabled(Preference[] prefs, NotificationEvent e, string channel, bool fallback) {
        if(prefs.Any(p=>p.Channel==channel&&!p.Enabled&&Matches(p.Source,e.Source)&&(p.Type=="*"||p.Type.EndsWith(".*",StringComparison.Ordinal)&&Matches(p.Type,e.Type))))return false;
        return prefs.Where(p => p.Channel == channel && Matches(p.Source, e.Source) && Matches(p.Type, e.Type))
            .OrderByDescending(p => (p.Source != "*" ? 1 : 0) + (p.Type != "*" ? 1 : 0)).ThenByDescending(p=>p.Type.Length).Select(p => (bool?)p.Enabled).FirstOrDefault() ?? fallback;
    }
    internal static bool CategoryEnabled(Preference[] prefs,NotificationEvent e,string channel){
        if(e.Source is not ("account-hub" or "notifications")||!e.Type.StartsWith("library.",StringComparison.Ordinal))return true;
        if(!Enabled(prefs,e with{Type="category.library.*"},channel,true))return false;
        return LibraryCategories(e).Any(c=>LibraryInterestEnabled(prefs,e,c,channel));
    }
    private static bool LibraryInterestEnabled(Preference[] prefs,NotificationEvent e,string category,string channel) =>
        Enabled(prefs.Where(p=>p.Type=="category.library."+category||!p.Enabled).ToArray(),e with{Type="category.library."+category},channel,false);
    private static IEnumerable<string> LibraryCategories(NotificationEvent entry) => (entry.Metadata?.GetValueOrDefault("libraryCategories") ?? "all")
        .Split(',').Where(category => category is "requested" or "favourite" or "watchlisted").Distinct();
    public static string Importance(Preference[] prefs, NotificationEvent e, string? fallback = null) {
        if (e.Severity == "critical") return "high";
        var categories = e.Source is "account-hub" or "notifications" && e.Type.StartsWith("library.", StringComparison.Ordinal)
            ? LibraryCategories(e).Where(category => LibraryInterestEnabled(prefs,e,category,"in-app"))
                .Select(category => "category.library." + category).ToArray() : [];
        // Exact event overrides, then media categories, then narrower type
        // families, then plugin/global defaults. Overlapping media filters choose
        // the highest selected importance, never an arbitrary category-name length.
        int Specificity(Preference p) => p.Type == e.Type ? 4 : categories.Contains(p.Type) ? 3 : p.Type == "*" ? 1 : 2;
        return prefs.Where(p => p.Channel == "in-app" && p.Importance is not null && Matches(p.Source, e.Source)
                && (Matches(p.Type, e.Type) || categories.Any(category => Matches(p.Type, category))))
            .OrderByDescending(Specificity).ThenByDescending(p => p.Source == e.Source)
            .ThenByDescending(p => Specificity(p) == 2 ? p.Type.Length : 0).ThenByDescending(p => NotificationDeliveryModes.Priority(p.Importance))
            .Select(p => p.Importance).FirstOrDefault() ?? fallback ?? (e.AdminOnly || e.Severity is "warning" or "high" ? "high" : "normal");
    }
    public async Task RestoreBlockedAsync(Guid user,CancellationToken ct){
        if(!await host.UserExistsAsync(user,ct))return;
        var prefs=store.Preferences(user);var admin=await host.IsAdministratorAsync(user,ct);var catalogs=Catalog();
        foreach(var row in store.Inbox(user,0,1000,null,false,admin,blocked:true)){
            ct.ThrowIfCancellationRequested();if(!await host.CanAccessNotificationAsync(user,row.Event,ct))continue;
            if(InboxEnabled(prefs, row.Event, DefaultsFor(row.Event,catalogs)))store.RestoreBlocked(user,row.Id,row.Event.EventId);
        }
    }

    public async Task SaveSettingsAsync(Settings settings, Guid actor, CancellationToken ct)
    {
        if (settings.Routes is null || settings.Routes.Any(r => r is null || r.Id is null || r.Source is null || r.Type is null || r.Destination is null))
            throw new NotificationException("invalid_request", "Missing route fields");
        Validation.Require(settings.NotificationDays is >= 7 and <= 365 && settings.BlockedNotificationLimit is >=0 and <=1000 && settings.Routes.Length <= 50, "Invalid settings limits");
        Validation.Require(settings.Routes.Select(r => r.Id).Distinct().Count() == settings.Routes.Length, "Duplicate route ID");
        var previous = store.Settings(false);
        var routes = settings.Routes.Select(r =>
        {
            Validation.Require(r.Id.Length is > 0 and <= 100 && r.Channel is "discord" or "webhook" && (r.Channel != "webhook" || !r.DirectMessage), "Invalid route");
            Validation.Require(r.AdminOnly || r.DirectMessage, "Shared routes must be admin-only");
            var old = previous.Routes.FirstOrDefault(x => x.Id == r.Id);
            var route = r with { Secret = r.Secret ?? old?.Secret, Destination = r.Destination == "[configured]" ? old?.Destination ?? "" : r.Destination };
            if (route.Channel == "webhook")
            {
                Validation.Require(route.Secret?.Length is >= 32 and <= 1024, "Webhook secret must be at least 32 characters");
                WebhookSender.ValidateUri(new Uri(route.Destination, UriKind.Absolute), route);
            }
            else Validation.Require(route.DirectMessage || (route.Destination.Length is >= 1 and <= 30 && route.Destination.All(char.IsAsciiDigit)), "Invalid Discord channel");
            return route;
        }).ToArray();
        if (settings.Revision != previous.Revision) throw new NotificationException("revision_changed", "Reload settings", 409);
        // A durable audit intent precedes mutation. Core command gate can additionally record completion.
        await host.AppendAuditAsync(new(1, Guid.NewGuid(), "account-hub", "notifications.settings.changing", "success", DateTimeOffset.UtcNow, actor), ct);
        store.SaveSettings(settings with { Routes = routes });
    }
}
