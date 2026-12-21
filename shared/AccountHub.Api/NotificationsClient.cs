using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AccountHub.Api;

/// <summary>Declarative producer contract. Only framework JSON delegates cross plugin load contexts.</summary>
public sealed record NotificationLayout(string Density = "compact", int SummaryLength = 140, bool Expandable = true)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MessageTemplate { get; init; }
    public int ToastSeconds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? ExpireAfterViewHours { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NotificationCanvas? Canvas { get; init; }
}
public sealed record NotificationCanvas(int Height = 180, NotificationLayer[]? Layers = null);
public sealed record NotificationLayer(string Id, string Kind, double X, double Y, double Width, double Height,
    string Text = "", int FontSize = 16, string FontFamily = "inherit", int FontWeight = 400, string Align = "start", string Tone = "inherit", string Fit = "cover");
public sealed record NotificationDefaults(bool InApp = true, bool Discord = false, string Importance = "normal")
{
    public bool Available { get; init; } = true;
}
public sealed record NotificationExample(string Title, string Body, string Severity = "info", bool Image = false);
public sealed record NotificationGrouping(string MetadataKey, string Name, string? LabelKey = null, bool DefaultEnabled = true);
public sealed record NotificationGroup(string Key, string Label)
{
    public string? Source { get; init; }
}
public sealed record NotificationGroupingUpdate(string Source, long Revision, bool Enabled);
// Internal, read-only per-producer/per-recipient receipt. No message content,
// audience directory, delivery receipt or native session is returned.
public sealed record NotificationReceiptQuery(int Version, string Source, Guid EventId, Guid UserId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? ActiveInboxRowId { get; init; }
}
public sealed record NotificationInboxReceipt(int Version, string Status, DateTimeOffset? InboxCreatedAt = null, DateTimeOffset? SeenAt = null);
public sealed record NotificationGroupingPreference(string Source, bool? Enabled);
public sealed record NotificationCategoryGroupingPreference(string Source, string Type, bool? Enabled);
public sealed record NotificationPreferenceCategory(string Type, string Name, bool DefaultEnabled = true)
{
    public string[] DisabledBy { get; init; } = [];
    public string? ParentType { get; init; }
    public bool AggregateChildren { get; init; }
    public bool Groupable { get; init; }
    public string[] AppliesTo { get; init; } = [];
    public string? MatchMetadataKey { get; init; }
    public string? MatchMetadataValue { get; init; }
    public string[] Channels { get; init; } = ["in-app"];
}
public sealed record NotificationActionDefinition(string Label, string Size = "compact");
public sealed record NotificationTypeDefinition(string Type, string Name, string Trigger, string Recipients,
    NotificationLayout Layout, NotificationActionDefinition[] Actions)
{
    public string[] Commands { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool KeepNavigationActions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NotificationDefaults? Defaults { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NotificationExample? Example { get; init; }
    // Null/default opens the authorized inbox item. "link" explicitly opts a
    // producer's type into following that event's validated Link after access checks.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PushNavigation { get; init; }
}
public sealed record NotificationRegistration(string Source, string Version, NotificationTypeDefinition[] Types)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NotificationPreferenceCategory[]? PreferenceCategories { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NotificationGrouping? Grouping { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool RequireAccess { get; init; }
}
public sealed record NotificationCatalogEntry(string Source, long Revision, string Version, NotificationTypeDefinition[] Types)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NotificationPreferenceCategory[]? PreferenceCategories { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NotificationGrouping? Grouping { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool RequireAccess { get; init; }
}
public sealed record NotificationLayoutUpdate(string Source, string Type, long Revision, NotificationLayout Layout);
public sealed record NotificationDefaultsUpdate(string Source, string Type, long Revision, NotificationDefaults Defaults);

public static class NotificationIntegration
{
    public const string ServiceKey = "Notifications.Api.1";
    public const string OwnerKey = "Notifications.Owner.1";
    public const string HubAuditKey = "Notifications.HubAudit.1";
    public const string RegistrationPrefix = "Notifications.Types.1.";
    public const string AccessPrefix = "Notifications.Access.1.";
    public const string CommandsPrefix = "Notifications.Commands.1.";
    public const string InboxReceiptKey = "Notifications.InboxReceipt.1";
    // Discovery is not a runtime health check, and Hub's legacy adapter is not
    // the standalone owner required by current consumers.
    public static bool IsStandaloneInstalled(IServiceProvider services)
    {
        try { return services.GetKeyedService<Func<bool>>(OwnerKey)?.Invoke() == true && services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(ServiceKey) is not null; }
        catch { return false; }
    }
    // Null request projects live per-recipient controls; a JSON request invokes one declared command.
    public static IServiceCollection RegisterNotificationCommands(this IServiceCollection services, string source,
        Func<IServiceProvider, Func<Guid, string, string?, CancellationToken, Task<string>>> factory)
    {
        services.AddKeyedSingleton<Func<Guid, string, string?, CancellationToken, Task<string>>>(CommandsPrefix + source, (provider, _) => factory(provider));
        return services;
    }
    public static IServiceCollection RegisterNotificationAccess(this IServiceCollection services, string source,
        Func<IServiceProvider, Func<Guid, string, CancellationToken, Task<bool>>> factory)
    {
        services.AddKeyedSingleton<Func<Guid, string, CancellationToken, Task<bool>>>(AccessPrefix + source, (provider, _) => factory(provider));
        return services;
    }
    public static IServiceCollection RegisterNotificationTypes(this IServiceCollection services, NotificationRegistration registration)
    {
        var json = Contract.Serialize(registration);
        services.TryAddSingleton<NotificationsClient>();
        services.AddKeyedSingleton<Func<string>>(RegistrationPrefix + registration.Source, (_, _) => () => json);
        services.AddSingleton(Tuple.Create(RegistrationPrefix + registration.Source, (Func<string>)(() => json)));
        return services;
    }
}

public sealed class NotificationsClient(IServiceProvider services)
{
    private readonly SemaphoreSlim receiptGate = new(1, 1);
    private Task<string>? receiptInflight;
    public bool Installed => NotificationIntegration.IsStandaloneInstalled(services);

    public bool InboxReceiptsAvailable => Installed &&
        services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(NotificationIntegration.InboxReceiptKey) is not null;
    public async Task<NotificationInboxReceipt?> InboxReceiptAsync(NotificationReceiptQuery query, CancellationToken ct = default)
    {
        if (!InboxReceiptsAvailable) return null;
        if (!await receiptGate.WaitAsync(0, ct)) return null;
        try
        {
            // A provider ignoring cancellation cannot accumulate abandoned tasks
            // when the owner polls again. There is no fallback to another inbox.
            if (receiptInflight is { IsCompleted: false }) return null;
            var handler = services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(NotificationIntegration.InboxReceiptKey)!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(2));
            receiptInflight = handler(Contract.Serialize(query), timeout.Token);
            _ = receiptInflight.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var json = await receiptInflight.WaitAsync(timeout.Token);
            if (json.Length > 4096) return null;
            var receipt = JsonSerializer.Deserialize<NotificationInboxReceipt>(json, Contract.Json);
            if (receipt is null || receipt.Version != 1 || receipt.Status is not ("created" or "unavailable") ||
                (receipt.Status == "created" ? receipt.InboxCreatedAt is null : receipt.InboxCreatedAt is not null || receipt.SeenAt is not null)) return null;
            return receipt;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
        finally { receiptGate.Release(); }
    }
    private sealed class Capabilities { public string[]? Operations; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Func<string, CancellationToken, Task<string>>, Capabilities> capabilityCache = new();
    private readonly AccountHubClient client = new(services);
    private async Task<bool> SupportsAsync(string operation,CancellationToken ct)
    {
        Func<string,CancellationToken,Task<string>>? handler;
        try { handler=services.GetKeyedService<Func<string,CancellationToken,Task<string>>>(NotificationIntegration.ServiceKey); }
        catch { return false; }
        if(handler is null)return false;
        var cache=capabilityCache.GetValue(handler,_=>new Capabilities());
        var operations=Volatile.Read(ref cache.Operations);
        if(operations is null){
            var hello=await client.CallAsync("hello",new{},ct);
            try {
                if(hello is not {} response||!response.GetProperty("ok").GetBoolean())return false;
                var data=response.GetProperty("data");if(data.GetProperty("apiVersion").GetString()!="1")return false;
                operations=data.GetProperty("operations").EnumerateArray().Select(value=>value.GetString()??"").ToArray();
                if(operations.Length>100)return false;
                Interlocked.CompareExchange(ref cache.Operations,operations,null);
            }catch(Exception ex)when(ex is not OperationCanceledException){return false;}
        }
        return operations.Contains(operation,StringComparer.Ordinal);
    }
    public Task<JsonElement?> RegisterAsync(NotificationRegistration registration, CancellationToken ct = default)
    {
        if (services.GetKeyedService<Func<Guid, string, CancellationToken, Task<bool>>>(NotificationIntegration.AccessPrefix + registration.Source) is not null)
            registration = registration with { RequireAccess = true };
        return client.CallAsync("notifications.register", registration, ct);
    }
    public Task<JsonElement?> PublishAsync(NotificationEvent entry, CancellationToken ct = default) => client.CallAsync("notifications.publish", entry, ct);
    /// <summary>Update one source/key notification per recipient, restoring unread state and inbox position. Use a new EventId per change; retries reuse it.</summary>
    public Task<JsonElement?> UpsertAsync(NotificationEvent entry, CancellationToken ct = default) => client.CallAsync("notifications.upsert", entry, ct);
    public async Task<bool> ReadyForUpsertAsync(CancellationToken ct = default)
    {
        if(!await SupportsAsync("notifications.upsert",ct))return false;
        var health=await client.CallAsync("health",new{},ct);
        try{return health is {} reply&&reply.GetProperty("ok").GetBoolean()&&reply.GetProperty("data").GetProperty("ready").GetBoolean();}
        catch(Exception ex)when(ex is not OperationCanceledException){return false;}
    }
    public Task<JsonElement?> AlertAdministratorsAsync(string source, string type, string title, string body, string? link = null,
        NotificationAction[]? actions = null, string? dedupeKey = null, CancellationToken ct = default) =>
        PublishAsync(new(1, Guid.NewGuid(), source, type, "warning", title, body, [], true, DateTimeOffset.UtcNow,
            Link: link, DedupeKey: dedupeKey, Actions: actions), ct);
    public Task<bool> ReadyAsync(CancellationToken ct = default) => client.ReadyAsync(ct);
    public Task<bool> ReadyForRegisteredTypesAsync(CancellationToken ct = default) => ReadyForRegisteredTypesAsync(false, ct);
    public async Task<bool> ReadyForRegisteredTypesAsync(bool requireUpsert, CancellationToken ct)
    {
        if (!NotificationIntegration.IsStandaloneInstalled(services)) return false;
        if (!await SupportsAsync("notifications.publish",ct)) return false;
        if (requireUpsert && !await SupportsAsync("notifications.upsert",ct)) return false;
        try {
            var health = await client.CallAsync("health", new { }, ct);
            if (health is not { } envelope || !envelope.GetProperty("ok").GetBoolean()) return false;
            var data = envelope.GetProperty("data");
            return data.GetProperty("ready").GetBoolean() && data.TryGetProperty("features", out var features) && features.ValueKind == JsonValueKind.Array &&
                new[] { "registered-types", "scoped-access", "commands" }.All(required => features.EnumerateArray().Any(feature => feature.ValueKind == JsonValueKind.String && feature.GetString() == required));
        } catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }
    public async Task PublishRequiredAsync(NotificationEvent entry, CancellationToken ct = default)
    {
        var response = await PublishAsync(entry, ct);
        if (response is not { } json || !json.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            throw new InvalidOperationException("Notification publication was not acknowledged");
    }
}
