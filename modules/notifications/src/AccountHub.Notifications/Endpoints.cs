using System.Text;
using System.Text.Json;
using AccountHub.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AccountHub.Notifications;

public static class Endpoints
{
    public static IServiceCollection AddAccountHubNotifications(this IServiceCollection services, NotificationOptions options)
    {
        services.TryAddSingleton(options);
        return Register(services, true, true);
    }

    public static IServiceCollection AddAccountHubNotifications(this IServiceCollection services, Func<IServiceProvider, NotificationOptions> options, bool startWorker, bool registerProducer)
    {
        services.TryAddSingleton(options);
        return Register(services, startWorker, registerProducer);
    }
    private static IServiceCollection Register(IServiceCollection services, bool startWorker, bool registerProducer)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddDataProtection(); // Host MUST configure a persistent, protected key ring.
        services.TryAddSingleton<NotificationStore>();
        services.TryAddSingleton<NotificationService>();
        services.TryAddSingleton<LiveNotifications>();
        services.TryAddSingleton<WebPush>();
        services.TryAddSingleton<PushPresentation>();
        services.TryAddSingleton<IngressLimiter>();
        services.TryAddSingleton<WebhookSender>();
        if (startWorker) services.AddHostedService<DeliveryWorker>();
        if (registerProducer) services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(Contract.ServiceKey,
            (sp, _) => (json, ct) => sp.GetRequiredService<NotificationService>().DispatchAsync(json, ct));
        return services;
    }

    public static IEndpointRouteBuilder MapAccountHubNotifications(this IEndpointRouteBuilder endpoints, string prefix = "/AccountHub/api/v1", string assets = "/AccountHub/assets/notifications")
    {
        endpoints.MapGet(assets + "/bell.css", () =>
        {
            var stream = typeof(Endpoints).Assembly.GetManifestResourceStream("AccountHub.Notifications.Web.bell.css")!;
            return Results.Stream(stream, "text/css");
        }).AllowAnonymous();
        endpoints.MapGet(assets + "/bell.js", () =>
        {
            var stream = typeof(Endpoints).Assembly.GetManifestResourceStream("AccountHub.Notifications.Web.bell.js")!;
            return Results.Stream(stream, "text/javascript");
        }).AllowAnonymous();
        endpoints.MapGet(assets + "/settings.js", () =>
        {
            var stream = typeof(Endpoints).Assembly.GetManifestResourceStream("AccountHub.Notifications.Web.settings.js")!;
            return Results.Stream(stream, "text/javascript");
        }).AllowAnonymous();
        foreach (var file in new[] { "notification-card.js", "notification-studio.js", "notification-studio.css" }) {
            var asset = file;
            endpoints.MapGet(assets + "/" + asset, () => Results.Stream(typeof(Endpoints).Assembly.GetManifestResourceStream("AccountHub.Notifications.Web." + asset)!, asset.EndsWith(".css",StringComparison.Ordinal) ? "text/css" : "text/javascript")).AllowAnonymous();
        }
        var user = endpoints.MapGroup(prefix + "/notifications").RequireAuthorization();
        endpoints.MapGet(prefix+"/notifications/push/sw.js",(HttpContext c)=>{
            c.Response.Headers.CacheControl="no-cache";
            return Results.Stream(typeof(Endpoints).Assembly.GetManifestResourceStream("AccountHub.Notifications.Web.push-worker.js")!,"text/javascript");
        }).AllowAnonymous();
        user.MapGet("/push",(HttpContext c,INotificationHost h,NotificationStore s)=>Guard(async()=>{var id=await User(c,h);var config=s.PushSettings();return Json(Contract.Success(new{config.Enabled,config.DefaultOn,config.ConsentMessage,config.PublicKey,devices=s.PushTargets(id).Select(t=>t.Id)}));}));
        endpoints.MapPost(prefix+"/notifications/push/content",(HttpContext c,PushPresentation presentation,IngressLimiter limiter)=>Guard(async()=>{
            c.Response.Headers.CacheControl="private, no-store";
            if(c.Request.Headers.TryGetValue("Origin",out var origin)&&origin!=$"{c.Request.Scheme}://{c.Request.Host}")throw new NotificationException("unauthorized","Same origin required",403);
            if(!limiter.Allow("push-content-global",600)||!limiter.Allow("push-content:"+c.Connection.RemoteIpAddress,60))throw new NotificationException("rate_limited","Push content rate limit",429);
            var request=JsonSerializer.Deserialize<PushContentRequest>(await Body(c,1024),Contract.Json)??throw new NotificationException("invalid_request","Missing request");
            return Json(Contract.Success(await presentation.ReadAsync(request,c.RequestAborted)));
        })).AllowAnonymous();
        user.MapPost("/push",(HttpContext c,INotificationHost h,NotificationStore s)=>Guard(async()=>{
            var id=await User(c,h);var subscription=JsonSerializer.Deserialize<PushSubscription>(await Body(c,4096),Contract.Json)??throw new NotificationException("invalid_request","Missing subscription");
            return Json(Contract.Success(new{id=s.SavePush(id,subscription)}));
        }));
        user.MapDelete("/push/{id}",(string id,HttpContext c,INotificationHost h,NotificationStore s)=>Guard(async()=>{s.RemovePush(await User(c,h),id);return Json(Contract.Success(new{status="disabled"}));}));
        user.MapPost("/live-ticket",(HttpContext c,INotificationHost h,LiveNotifications live)=>Guard(async()=>Json(Contract.Success(new{ticket=live.Issue(c,await User(c,h)),expiresInSeconds=30}))));
        endpoints.MapGet(prefix+"/notifications/live",(HttpContext c,INotificationHost h,NotificationStore s,LiveNotifications live)=>live.ConnectAsync(c,h,s)).AllowAnonymous();
        user.MapGet("", (HttpContext c, NotificationStore s, INotificationHost h, NotificationService service) => Guard(async () =>
        {
            var id = await User(c, h);
            var limit = Math.Clamp(Number(c, "limit", 25), 1, 100);var skip=Math.Clamp(Number(c,"skip",0),0,100000);
            var history=c.Request.Query["history"]=="true";
            var blocked=c.Request.Query["blocked"]=="true";Validation.Require(!history||!blocked,"Choose one notification view");
            var query = c.Request.Query["search"];
            var search = query.Count == 1 ? query[0]?.Trim() : null;
            Validation.Require(query.Count == 0 || history && query.Count == 1 && search is { Length: <= 100 } &&
                !search.Any(char.IsControl), "Search History with up to 100 characters");
            if (!history) await service.RestoreBlockedAsync(id,c.RequestAborted);
            var administrator = await h.IsAdministratorAsync(id, c.RequestAborted);
            var stored = s.Inbox(id, skip, limit, c.Request.Query["source"], c.Request.Query["unread"] == "true", administrator,history,blocked);
            var catalogs = service.Catalog();
            var rows = new List<InboxRow>();
            foreach (var row in stored) if (await h.CanAccessNotificationAsync(id, row.Event, c.RequestAborted)) {
                var presented = await service.PresentAsync(id, row.Event, catalogs, c.RequestAborted, includeCommands: !history && !blocked);
                // Match only after checking current access. Pagination cannot reveal
                // whether an inaccessible notice would have matched the search.
                if (!string.IsNullOrEmpty(search) && !presented.Title.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                    !presented.Body.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                // Fanout identities are server-owned, not notification content.
                rows.Add(row with { Event = presented with { Audience = presented.AdminOnly ? [] : [id] }, SettingsScope = NotificationService.SettingsScope(row.Event, catalogs, administrator) });
            }
            var retention=s.Settings();var data = new { notifications = rows, hasMore = stored.Count == limit && skip < 100000,blockedLimit=retention.BlockedNotificationLimit,retentionDays=retention.NotificationDays };
            var tag = "\"" + Validation.Hash(Contract.Serialize(data)) + "\"";
            c.Response.Headers.ETag = tag;
            c.Response.Headers.CacheControl = "private, no-cache";
            return c.Request.Headers.IfNoneMatch == tag ? Results.StatusCode(304) : Json(Contract.Success(data));
        }));
        user.MapGet("/{id:guid}/open",(Guid id,HttpContext c,NotificationStore s,INotificationHost h,NotificationService service)=>Guard(async()=>{
            var userId=await User(c,h);var administrator=await h.IsAdministratorAsync(userId,c.RequestAborted);var found=s.InboxItemForOpen(userId,id,administrator);
            if(found is not {} item||!await h.CanAccessNotificationAsync(userId,item.Row.Event,c.RequestAborted))throw new NotificationException("not_found","Notification not found",404);
            var catalogs=service.CatalogForOpen();var row=item.Row;
            if(item.Blocked&&!service.EligibleBlockedOpen(userId,row.Event,catalogs))throw new NotificationException("not_found","Notification not found",404);
            var entry=item.Blocked?row.Event with{Retroactive=true}:row.Event;
            var presented=await service.PresentAsync(userId,entry,catalogs,c.RequestAborted);
            if(row.Dismissed)presented=presented with{Commands=[]};
            c.Response.Headers.CacheControl="private, no-store";
            return Json(Contract.Success(new{notification=row with{Event=presented with{Audience=presented.AdminOnly?[]:[userId]},SettingsScope=NotificationService.SettingsScope(entry,catalogs,administrator)},destination=service.PushDestination(presented,catalogs)}));
        }));
        user.MapPost("/{id:guid}/actions", (Guid id, HttpContext c, NotificationStore s, INotificationHost h, NotificationService service) => Guard(async () =>
        {
            var userId = await User(c, h);
            var entry = s.InboxEvent(userId, id, await h.IsAdministratorAsync(userId, c.RequestAborted));
            if (entry is null || !await h.CanAccessNotificationAsync(userId, entry, c.RequestAborted)) throw new NotificationException("not_found", "Notification not found", 404);
            var command = JsonSerializer.Deserialize<NotificationCommandRequest>(await Body(c, 4096), Contract.Json) ?? throw new NotificationException("invalid_request", "Missing action");
            await service.InvokeCommandAsync(userId, entry, command, c.RequestAborted);
            return Json(Contract.Success(new { status = "updated" }));
        }));
        user.MapGet("/unread-count", (HttpContext c, NotificationStore s, INotificationHost h) => Guard(async () =>
        {
            var id = await User(c, h); var administrator = await h.IsAdministratorAsync(id, c.RequestAborted); var count = 0;
            // Bound native permission checks; a capped count never exposes inaccessible media.
            for (var offset = 0; offset < 1000; offset += 100)
            {
                var rows = s.Inbox(id, offset, 100, null, unread: true, includeAdmin: administrator);
                foreach (var row in rows) if (await h.CanAccessNotificationAsync(id, row.Event, c.RequestAborted)) count++;
                if (rows.Count < 100) break;
            }
            return Json(Contract.Success(new { count, capped = s.Unread(id, administrator) > 1000 }));
        }));
        user.MapPut("/preferences/rule", (HttpContext c, NotificationStore s, INotificationHost h) => Guard(async () =>
        {
            var id = await User(c, h);
            var rule = JsonSerializer.Deserialize<Preference>(await Body(c, 4096), Contract.Json) ?? throw new NotificationException("invalid_request", "Missing preference");
            s.SetPreference(id, rule); return Json(Contract.Success(new { status = "updated" }));
        }));
        foreach (var action in new[] { "read", "viewed", "dismiss" })
        {
            var dismiss = action == "dismiss";
            user.MapPost("/{id:guid}/" + action, (Guid id, HttpContext c, NotificationStore s, INotificationHost h) => Guard(async () =>
            {
                var userId = await User(c, h);
                var found = s.InboxItemForOpen(userId, id, await h.IsAdministratorAsync(userId, c.RequestAborted));
                if (found is not { Blocked: false } item || !await h.CanAccessNotificationAsync(userId, item.Row.Event, c.RequestAborted))
                    throw new NotificationException("not_found", "Notification not found", 404);
                var current = item.Row.Event.EventId;
                if (c.Request.Query.TryGetValue("eventId", out var expected) && (!Guid.TryParse(expected, out var eventId) || eventId != current))
                    throw new NotificationException("notification_changed", "Notification changed. Open it again.", 409);
                if (!s.Mark(userId, id, dismiss, current))
                    throw new NotificationException("not_found", "Notification not found", 404);
                return Json(Contract.Success(new { status = "updated" }));
            }));
        }
        user.MapDelete("/{id:guid}", (Guid id, HttpContext c, NotificationStore s, INotificationHost h) => Guard(async () =>
        {
            var user = await User(c, h);
            var admin = await h.IsAdministratorAsync(user, c.RequestAborted);
            var view = c.Request.Query["view"].ToString();
            Validation.Require(view is "history" or "blocked", "Choose History or Blocked");
            if (!Guid.TryParse(c.Request.Query["eventId"], out var expected))
                throw new NotificationException("invalid_request", "Missing notification revision");
            var found = s.InboxItemForOpen(user, id, admin);
            if (found is not { } item || (view == "blocked" ? !item.Blocked : !item.Row.Dismissed || item.Blocked) ||
                !await h.CanAccessNotificationAsync(user, item.Row.Event, c.RequestAborted))
                throw new NotificationException("not_found", "Notification not found", 404);
            if (item.Row.Event.EventId != expected || !s.DeleteArchived(user, id, expected, view == "blocked", admin))
                throw new NotificationException("notification_changed", "Notification changed. Open it again.", 409);
            return Json(Contract.Success(new { status = "deleted" }));
        }));
        user.MapPost("/read-all", (HttpContext c, NotificationStore s, INotificationHost h) => Guard(async () =>
        {
            const int batchLimit = 1000;
            var userId = await User(c, h);
            var administrator = await h.IsAdministratorAsync(userId, c.RequestAborted);
            var accessible = new List<InboxRow>();
            for (var offset = 0; offset < batchLimit; offset += 100)
            {
                var unread = s.Inbox(userId, offset, 100, null, unread: true, includeAdmin: administrator);
                foreach (var row in unread)
                    if (await h.CanAccessNotificationAsync(userId, row.Event, c.RequestAborted)) accessible.Add(row);
                if (unread.Count < 100) break;
            }
            return Json(Contract.Success(new { status = "updated", batchLimit, marked = s.ReadAll(userId, accessible) }));
        }));
        user.MapGet("/preferences", (HttpContext c, NotificationStore s, INotificationHost h) => Guard(async () =>
        {
            var id = await User(c,h);
            return Json(Contract.Success(new { preferences = s.Preferences(id), viewedExpiryDays = s.ViewedExpiryDays(id),
                discordAvailable = h.DiscordAvailable && !string.IsNullOrWhiteSpace(await h.DiscordLinkAsync(id,c.RequestAborted)) }));
        }));
        user.MapPut("/preferences/viewed-expiry", (HttpContext c, NotificationStore s, INotificationHost h) => Guard(async () =>
        {
            var id = await User(c,h);
            using var body = JsonDocument.Parse(await Body(c,1024));
            if (body.RootElement.ValueKind != JsonValueKind.Object || !body.RootElement.TryGetProperty("days", out var value))
                throw new NotificationException("invalid_request", "Choose an archive interval or use the default");
            int? days = value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.Number when value.TryGetInt32(out var number) => number,
                _ => throw new NotificationException("invalid_request", "Choose one to seven days or use the default")
            };
            s.SetViewedExpiryDays(id, days);
            return Json(Contract.Success(new { viewedExpiryDays = days }));
        }));
        user.MapPut("/grouping",(HttpContext c,NotificationStore s,INotificationHost h,NotificationService service)=>Guard(async()=>{
            var id=await User(c,h);var preference=JsonSerializer.Deserialize<NotificationGroupingPreference>(await Body(c,4096),Contract.Json)??throw new NotificationException("invalid_request","Missing grouping preference");
            var administrator=await h.IsAdministratorAsync(id,c.RequestAborted);
            if(!service.Catalog().Any(catalog=>catalog.Source==preference.Source&&catalog.Grouping is not null&&catalog.Types.Any(type=>administrator||type.Recipients!="administrators")))throw new NotificationException("not_found","Grouping unavailable",404);
            s.SetGroupingPreference(id,preference);return Json(Contract.Success(new{status="updated"}));
        }));
        user.MapPut("/grouping/category",(HttpContext c,NotificationStore s,INotificationHost h,NotificationService service)=>Guard(async()=>{
            var id=await User(c,h);var preference=JsonSerializer.Deserialize<NotificationCategoryGroupingPreference>(await Body(c,4096),Contract.Json)??throw new NotificationException("invalid_request","Missing category grouping preference");
            var administrator=await h.IsAdministratorAsync(id,c.RequestAborted);
            var catalog=service.Catalog().FirstOrDefault(value=>value.Source==preference.Source);
            if(catalog is null || !CanGroupCategory(catalog,preference.Type,administrator))throw new NotificationException("not_found","Category grouping unavailable",404);
            s.SetCategoryGroupingPreference(id,preference);return Json(Contract.Success(new{status="updated"}));
        }));
        user.MapGet("/categories", (HttpContext c, INotificationHost h, NotificationService service, NotificationStore s) => Guard(async () => {
            var id = await User(c, h); var administrator = await h.IsAdministratorAsync(id, c.RequestAborted);
            // Personal controls disclose category names, not server-wide layouts,
            // action projections, message templates or administrator-only types.
            var categoryChoices = s.CategoryGroupingPreferences(id); var sourceChoices = s.GroupingPreferences(id);
            object GroupChoice(NotificationCatalogEntry catalog,string type) => new { available=CanGroupCategory(catalog,type,administrator),enabled=categoryChoices.FirstOrDefault(value=>value.Source==catalog.Source&&value.Type==type)?.Enabled??sourceChoices.FirstOrDefault(value=>value.Source==catalog.Source)?.Enabled??catalog.Grouping?.DefaultEnabled??false };
            var catalogs = service.Catalog().Select(catalog => new {
                catalog.Source,
                preferenceCategories = (catalog.PreferenceCategories??[]).Where(category=>catalog.Types.Any(type=>(administrator||type.Recipients!="administrators")&&(type.Type==category.Type||category.Type.StartsWith("category.",StringComparison.Ordinal)&&(category.AppliesTo.Length==0||category.AppliesTo.Contains(type.Type)))))
                    .Select(category=>new{category.Type,category.Name,category.DefaultEnabled,category.DisabledBy,category.ParentType,category.AggregateChildren,category.Channels,grouping=GroupChoice(catalog,category.Type)}).ToArray(),
                grouping = catalog.Grouping is {} grouping ? new { grouping.Name, grouping.DefaultEnabled, enabled=s.GroupingPreferences(id).FirstOrDefault(value=>value.Source==catalog.Source)?.Enabled } : null,
                types = catalog.Types.Where(type => administrator || type.Recipients != "administrators")
                    .Select(type => new { type.Type, type.Name, description = type.Trigger, defaults = type.Defaults ?? new NotificationDefaults(Importance:type.Recipients == "administrators" ? "high" : "normal"), automaticPriority = type.Defaults is null, grouping=GroupChoice(catalog,type.Type) }).ToArray()
            }).Where(catalog => catalog.types.Length > 0).ToArray();
            return Json(Contract.Success(new { isAdministrator = administrator, deliveryModes = NotificationDeliveryModes.Choices, catalogs }));
        }));
        user.MapPut("/preferences", (HttpContext c, NotificationStore s, INotificationHost h) => Guard(async () =>
        {
            var id = await User(c, h);
            var preferences = JsonSerializer.Deserialize<Preference[]>(await Body(c, Contract.EventLimit), Contract.Json) ?? throw new NotificationException("invalid_request", "Missing preferences");
            s.Preferences(id, preferences, requirePushDevice: true); return Json(Contract.Success(new { status = "updated" }));
        }));

        var admin = endpoints.MapGroup(prefix + "/settings/notifications").RequireAuthorization();
        admin.MapGet("/push",(HttpContext c,INotificationHost h,NotificationStore s)=>Guard(async()=>{await Admin(c,h,false);var config=s.PushSettings();return Json(Contract.Success(new{config.Revision,config.Enabled,config.DefaultOn,config.ConsentMessage,config.PublicKey,automaticSetup=true,deliveryHealth=s.PushHealth()}));}));
        admin.MapPut("/push",(HttpContext c,INotificationHost h,NotificationStore s)=>Guard(async()=>{
            await Admin(c,h,true);using var body=JsonDocument.Parse(await Body(c,4096));var revision=body.RootElement.GetProperty("revision").GetInt64();var enabled=body.RootElement.GetProperty("enabled").GetBoolean();
            var subject=WebPush.AutomaticSubject(h.PublicServerUrl(c),c.Request);
            bool? defaultOn=body.RootElement.TryGetProperty("defaultOn",out var initial)?initial.GetBoolean():null;
            string? consentMessage=body.RootElement.TryGetProperty("consentMessage",out var message)?message.GetString():null;
            await h.AppendAuditAsync(new(1,Guid.NewGuid(),"notifications","notifications.push.changing","success",DateTimeOffset.UtcNow,await User(c,h)),c.RequestAborted);s.ConfigurePush(revision,enabled,subject,defaultOn,consentMessage);return Json(Contract.Success(new{status="updated"}));
        }));
        admin.MapGet("", (HttpContext c, INotificationHost h, NotificationStore s) => Guard(async () =>
        { await Admin(c, h, false);var settings=s.Settings();return Json(Contract.Success(new{settings.Revision,settings.Routes,settings.NotificationDays,settings.BlockedNotificationLimit,discordAvailable=h.DiscordAvailable})); }));
        admin.MapPut("", (HttpContext c, INotificationHost h, NotificationService s) => Guard(async () =>
        {
            await Admin(c, h, true);
            var settings = JsonSerializer.Deserialize<Settings>(await Body(c, Contract.EventLimit), Contract.Json) ?? throw new NotificationException("invalid_request", "Missing settings");
            await s.SaveSettingsAsync(settings, await User(c, h), c.RequestAborted);
            return Json(Contract.Success(new { status = "updated", revision = settings.Revision + 1 }));
        }));
        admin.MapGet("/types", (HttpContext c, INotificationHost h, NotificationService s) => Guard(async () =>
        { await Admin(c, h, false); return Json(Contract.Success(new { deliveryModes = NotificationDeliveryModes.Choices, catalogs = s.Catalog() })); }));
        admin.MapPut("/grouping",(HttpContext c,INotificationHost h,NotificationService service)=>Guard(async()=>{
            await Admin(c,h,true);
            var update=JsonSerializer.Deserialize<NotificationGroupingUpdate>(await Body(c,4096),Contract.Json)??throw new NotificationException("invalid_request","Missing grouping default");
            await h.AppendAuditAsync(new(1,Guid.NewGuid(),"notifications","notifications.grouping.changing","success",DateTimeOffset.UtcNow,await User(c,h)),c.RequestAborted);
            service.SaveGrouping(update);return Json(Contract.Success(new{status="updated"}));
        }));
        admin.MapGet("/library",(HttpContext c,INotificationHost h,IServiceProvider services)=>Guard(async()=> {
            await Admin(c,h,false); var provider=services.GetKeyedService<Func<string,CancellationToken,Task<string>>>("Notifications.LibrarySettings.1")??throw new NotificationException("unavailable","Library owner unavailable",503);
            using var data=JsonDocument.Parse(await provider("read",c.RequestAborted)); return Json(Contract.Success(data.RootElement.Clone()));
        }));
        admin.MapPut("/library",(HttpContext c,INotificationHost h,IServiceProvider services)=>Guard(async()=> {
            await Admin(c,h,true); var provider=services.GetKeyedService<Func<string,CancellationToken,Task<string>>>("Notifications.LibrarySettings.1")??throw new NotificationException("unavailable","Library owner unavailable",503);
            var body=await Body(c,8192); await h.AppendAuditAsync(new(1,Guid.NewGuid(),"notifications","notifications.library.changing","success",DateTimeOffset.UtcNow,await User(c,h)),c.RequestAborted);
            try{using var data=JsonDocument.Parse(await provider(Encoding.UTF8.GetString(body),c.RequestAborted)); return Json(Contract.Success(data.RootElement.Clone()));}catch(InvalidOperationException){throw new NotificationException("revision_changed","Reload library settings",409);}
        }));
        admin.MapPut("/types/layout", (HttpContext c, INotificationHost h, NotificationService s) => Guard(async () =>
        {
            await Admin(c, h, true);
            var update = JsonSerializer.Deserialize<NotificationLayoutUpdate>(await Body(c, 16384), Contract.Json) ?? throw new NotificationException("invalid_request", "Missing layout");
            await h.AppendAuditAsync(new(1, Guid.NewGuid(), "notifications", "notifications.layout.changing", "success", DateTimeOffset.UtcNow, await User(c, h)), c.RequestAborted);
            s.SaveLayout(update); return Json(Contract.Success(new { status = "updated" }));
        }));
        admin.MapPut("/types/defaults", (HttpContext c, INotificationHost h, NotificationService s) => Guard(async () => {
            await Admin(c,h,true);
            var update = JsonSerializer.Deserialize<NotificationDefaultsUpdate>(await Body(c,4096),Contract.Json) ?? throw new NotificationException("invalid_request","Missing defaults");
            await h.AppendAuditAsync(new(1,Guid.NewGuid(),"notifications","notifications.defaults.changing","success",DateTimeOffset.UtcNow,await User(c,h)),c.RequestAborted);
            s.SaveDefaults(update); return Json(Contract.Success(new { status="updated" }));
        }));
        admin.MapGet("/deliveries", (HttpContext c, INotificationHost h, NotificationStore s) => Guard(async () =>
        { await Admin(c, h, false); return Json(Contract.Success(new { deliveries = s.Deliveries(Number(c, "skip", 0), Number(c, "limit", 25)) })); }));
        admin.MapPost("/deliveries/{id:guid}/retry", (Guid id, HttpContext c, INotificationHost h, NotificationStore s) => Guard(async () =>
        {
            await Admin(c, h, true);
            await h.AppendAuditAsync(new(1, Guid.NewGuid(), "account-hub", "notifications.delivery.retry", "success", DateTimeOffset.UtcNow, await User(c, h), "delivery", id.ToString()), c.RequestAborted);
            s.Retry(id); return Json(Contract.Success(new { status = "pending_or_unchanged" }));
        }));
        admin.MapPost("/test", (HttpContext c, INotificationHost h, NotificationService s) => Guard(async () =>
        {
            await Admin(c, h, true);
            var entry = new NotificationEvent(1, Guid.NewGuid(), "account-hub", "notifications.test", "info", "Account Hub delivery test", "Sanitized notification transport test.", [], true, DateTimeOffset.UtcNow);
            return Json(Contract.Success(await s.PublishAsync(entry, Validation.Hash(Contract.Serialize(entry)), c.RequestAborted)));
        }));
        admin.MapPost("/producer-tokens", (HttpContext c, INotificationHost h, NotificationStore s, NotificationOptions options, NotificationService service) => Guard(async () =>
        {
            await Admin(c, h, true);
            var issue = JsonSerializer.Deserialize<ProducerIdentity>(await Body(c, 4096), Contract.Json) ?? throw new NotificationException("invalid_request", "Missing credential parameters");
            Validation.Require((options.Sources.Contains(issue.Source) || service.Catalog().Any(catalog => catalog.Source == issue.Source)) && issue.Source != "jellyfin-security" && issue.Scopes is not null, "Invalid source/scopes");
            await h.AppendAuditAsync(new(1, Guid.NewGuid(), "account-hub", "notifications.producer.issuing", "success", DateTimeOffset.UtcNow, await User(c, h)), c.RequestAborted);
            var token = s.IssueToken(issue.Source, issue.Scopes!);
            return Json(Contract.Success(new { token, credentialId = Validation.Hash(token) }), 201);
        }));
        admin.MapDelete("/producer-tokens/{id}", (string id, HttpContext c, INotificationHost h, NotificationStore s) => Guard(async () =>
        {
            await Admin(c, h, true);
            Validation.Require(id.Length == 64 && id.All(char.IsAsciiHexDigit), "Invalid credential ID");
            await h.AppendAuditAsync(new(1, Guid.NewGuid(), "account-hub", "notifications.producer.revoking", "success", DateTimeOffset.UtcNow, await User(c, h)), c.RequestAborted);
            s.RevokeToken(id.ToLowerInvariant()); return Json(Contract.Success(new { status = "revoked" }));
        }));

        foreach (var kind in new[] { "notifications", "audit" })
        {
            var operation = kind == "audit" ? "audit.publish" : "notifications.publish";
            endpoints.MapPost(prefix + "/producer/" + kind, (HttpContext c, NotificationStore s, NotificationService service, IngressLimiter limiter) => Guard(async () =>
            {
                if (!limiter.Allow("producer-global", 600)) throw new NotificationException("rate_limited", "Ingress rate limit", 429);
                var authorization = c.Request.Headers.Authorization.ToString();
                var token = authorization.StartsWith("Bearer ", StringComparison.Ordinal) ? authorization[7..] : "";
                if (token.Length != 64) throw new NotificationException("unauthorized", "Invalid producer credential", 401);
                var producer = s.Authenticate(token) ?? throw new NotificationException("unauthorized", "Invalid producer credential", 401);
                if (!limiter.Allow("producer:" + Validation.Hash(token), 120) || !limiter.Allow("source:" + producer.Source, 240)) throw new NotificationException("rate_limited", "Source rate limit", 429);
                var reply = await service.DispatchAsync(Encoding.UTF8.GetString(await Body(c, Contract.BatchLimit)), c.RequestAborted, producer, operation);
                using var parsed = JsonDocument.Parse(reply);
                var status = 200;
                if (!parsed.RootElement.GetProperty("ok").GetBoolean())
                    status = parsed.RootElement.GetProperty("error").GetProperty("code").GetString() switch { "unavailable" => 503, "unauthorized" => 403, _ => 400 };
                return Results.Text(reply, "application/json", statusCode: status);
            })).AllowAnonymous(); // ONLY this exact route; never exempt the whole API from Security.
        }
        return endpoints;
    }
    private static bool CanGroupCategory(NotificationCatalogEntry catalog,string type,bool administrator)
    {
        if(catalog.Grouping is null)return false;
        var category=catalog.PreferenceCategories?.FirstOrDefault(value=>value.Type==type);
        if(category is not null)return category.Groupable&&(catalog.Types.Any(value=>value.Type==type&&(administrator||value.Recipients!="administrators"))||category.AppliesTo.Any(scope=>catalog.Types.Any(value=>value.Type==scope&&(administrator||value.Recipients!="administrators"))));
        return catalog.Types.Any(value=>value.Type==type&&(administrator||value.Recipients!="administrators"));
    }
    // Optional: core owns /audit routes. Call only if the core has not already mapped this endpoint.
    public static IEndpointRouteBuilder MapNotificationAuditExport(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/AccountHub/api/v1/audit/export", (HttpContext c, INotificationHost h) => Guard(async () =>
        {
            await Admin(c, h, false);
            await h.AuthorizeAuditAsync(c, c.RequestAborted); // fresh proof in body, never URL
            var format = c.Request.Query["format"].ToString();
            Validation.Require(format is "json" or "csv", "Invalid export format");
            return Json(Contract.Success(await h.ExportAuditAsync(format, c.RequestAborted)));
        })).RequireAuthorization();
        return endpoints;
    }
    private static async Task<Guid> User(HttpContext c, INotificationHost h)
    {
        c.Response.Headers.CacheControl = "no-store";
        var id = await h.CurrentUserAsync(c, c.RequestAborted);
        if (id is null || !await h.UserExistsAsync(id.Value, c.RequestAborted)) throw new NotificationException("unauthorized", "A current Jellyfin user is required", 401);
        // No cookies-only mutation auth; the host verifies this header with Jellyfin, not merely its presence.
        if (!HttpMethods.IsGet(c.Request.Method) && string.IsNullOrEmpty(c.Request.Headers.Authorization))
            throw new NotificationException("unauthorized", "Authorization header required", 401);
        if (c.Request.Headers.TryGetValue("Origin", out var origin) && origin != $"{c.Request.Scheme}://{c.Request.Host}")
            throw new NotificationException("unauthorized", "Cross-origin requests denied", 403);
        return id.Value;
    }
    private static async Task Admin(HttpContext c, INotificationHost h, bool write)
    {
        if (!await h.IsAdministratorAsync(await User(c, h), c.RequestAborted)) throw new NotificationException("unauthorized", "Administrator required", 403);
        await h.AuthorizeManagementAsync(c, write, c.RequestAborted);
    }
    private static int Number(HttpContext c, string key, int fallback) => int.TryParse(c.Request.Query[key], out var n) ? n : fallback;
    private static IResult Json(object value, int status = 200) => status>=400?new SafeFailureResult(value,status):Results.Text(Contract.Serialize(value), "application/json", statusCode: status);
    private sealed class SafeFailureResult(object value,int status):IResult
    {
        public async Task ExecuteAsync(HttpContext context)
        {
            var original=JsonSerializer.SerializeToElement(value,Contract.Json);var error=original.TryGetProperty("error",out var failure)?failure:default;
            var code=error.ValueKind==JsonValueKind.Object&&error.TryGetProperty("code",out var kind)?kind.GetString()??"request_failed":"request_failed";
            var retryable=error.ValueKind==JsonValueKind.Object&&error.TryGetProperty("retryable",out var retry)&&retry.ValueKind==JsonValueKind.True;
            var id=Guid.NewGuid().ToString("D");context.Items["Suite.Diagnostics.1"]=id;
            var source=context.Request.Path.StartsWithSegments("/AccountHub")?"account-hub":"notifications";
            try{context.RequestServices.GetKeyedService<Func<string,string>>("Suite.Diagnostics.1")?.Invoke(Contract.Serialize(new{id,source,level=status>=500?"error":"warning",code,operation=context.GetEndpoint()?.DisplayName??"Notifications request",createdAt=DateTimeOffset.UtcNow,statusCode=status,isFailure=true,pluginVersion=context.RequestServices.GetKeyedService<Func<string>>("Suite.Diagnostics.1.Version."+source)?.Invoke()}));}catch{ /* No application effects are retried if diagnostics are unavailable. */ }
            context.Response.Headers["X-Suite-Error-Id"]=id;
            await Results.Text(Contract.Serialize(new{apiVersion="1",ok=false,error=new{code,nature=UserErrors.Nature(code,status),message=UserErrors.Message(code,status),errorId=id,retryable}}),"application/json",statusCode:status).ExecuteAsync(context);
        }
    }
    private static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (NotificationException ex) { return Json(Contract.Failure(ex.Code, ex.Message, ex.Status >= 500), ex.Status); }
        catch (JsonException) { return Json(Contract.Failure("invalid_request", "Invalid JSON"), 400); }
        catch (ArgumentException) { return Json(Contract.Failure("invalid_request", "Invalid input"), 400); }
        catch (FormatException) { return Json(Contract.Failure("invalid_request", "Invalid input"), 400); }
        catch (SqliteException) { return Json(Contract.Failure("unavailable", "Storage unavailable", true), 503); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return Json(Contract.Failure("unavailable", "Host unavailable", true), 503); }
    }
    private static async Task<byte[]> Body(HttpContext c, int limit)
    {
        if (c.Request.ContentLength > limit) throw new NotificationException("invalid_request", "Body too large", 413);
        using var output = new MemoryStream();
        var buffer = new byte[8192]; int count;
        while ((count = await c.Request.Body.ReadAsync(buffer, c.RequestAborted)) > 0)
        {
            if (output.Length + count > limit) throw new NotificationException("invalid_request", "Body too large", 413);
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
}
