using AccountHub.Api;
using Jellyfin.Data;
using AccountHub.Notifications;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.PluginSupport;
using Jellyfin.LibraryNotifications;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.DataProtection;

namespace Jellyfin.Plugin.Notifications;

public sealed class NativeHost(IServiceProvider services, Storage storage) : INotificationHost
{
    // Plugin service registrations are fixed for this server lifetime. Dynamic
    // producer registrations and administrator overrides remain in the store.
    private readonly Lazy<IReadOnlyList<NotificationRegistration>> registrations = new(() => ReadRegistrations(services));
    public string? PublicServerUrl(HttpContext context) => services.GetService<MediaBrowser.Controller.IServerApplicationHost>()?.GetSmartApiUrl(context.Request);
    public IReadOnlyList<NotificationRegistration> NotificationRegistrations => registrations.Value;
    private static IReadOnlyList<NotificationRegistration> ReadRegistrations(IServiceProvider services) {
            var found = new Dictionary<string, NotificationRegistration>(StringComparer.Ordinal);
            foreach (var descriptor in services.GetServices<Tuple<string, Func<string>>>()) {
                if (!descriptor.Item1.StartsWith(NotificationIntegration.RegistrationPrefix, StringComparison.Ordinal)) continue;
                try {
                    var registration = System.Text.Json.JsonSerializer.Deserialize<NotificationRegistration>(descriptor.Item2(), Contract.Json);
                    if (registration is not null && descriptor.Item1 == NotificationIntegration.RegistrationPrefix + registration.Source)
                        found[registration.Source] = registration with { RequireAccess = registration.RequireAccess || services.GetKeyedService<Func<Guid, string, CancellationToken, Task<bool>>>(NotificationIntegration.AccessPrefix + registration.Source) is not null };
                } catch { /* A malformed optional descriptor cannot break other producers. */ }
            }
            return found.Values.ToArray();
    }
    private IUserManager Users => services.GetRequiredService<IUserManager>();
    private static readonly SemaphoreSlim PushImages = new(2);
    public async Task<string?> PushImageAsync(Guid userId, NotificationEvent entry, CancellationToken ct)
    {
        // Artwork is a native library item, never a producer-controlled URL/path.
        // Visibility is required even for administrator-only plugin alerts.
        if(!Guid.TryParse(entry.Metadata?.GetValueOrDefault("imageItemId"),out var id)||id==Guid.Empty)return null;
        if(!await PushImages.WaitAsync(0,ct))return null;
        try {
            var user=Users.GetUserById(userId);var item=services.GetRequiredService<ILibraryManager>().GetItemById(id);
            if(user is null||user.HasPermission(PermissionKind.IsDisabled)||item?.IsVisibleStandalone(user)!=true)return null;
            var image=item.GetImageInfo(MediaBrowser.Model.Entities.ImageType.Primary,0);if(image is null||!image.IsLocalFile)return null;
            if(new FileInfo(image.Path).Length is <=0 or >8388608)return null;
            var processor=services.GetRequiredService<MediaBrowser.Controller.Drawing.IImageProcessor>();
            var dimensions=processor.GetImageDimensions(item,image);
            if(dimensions.Width<=0||dimensions.Height<=0||dimensions.Width>8192||dimensions.Height>8192||(long)dimensions.Width*dimensions.Height>16000000)return null;
            // ProcessImage has no cancellation API: retain the permit until it
            // completes rather than spawning unbounded timed-out encoder work.
            var rendered=await processor.ProcessImage(new(){Item=item,ItemId=id,Image=image,ImageIndex=0,MaxWidth=640,MaxHeight=360,Quality=80,SupportedOutputFormats=[MediaBrowser.Model.Drawing.ImageFormat.Jpg]});
            ct.ThrowIfCancellationRequested();
            if(rendered.MimeType!="image/jpeg")return null;
            await using var stream=new FileStream(rendered.Path,FileMode.Open,FileAccess.Read,FileShare.Read,8192,true);
            if(stream.Length is <=0 or >250000)return null;
            var bytes=new byte[(int)stream.Length];await stream.ReadExactlyAsync(bytes,ct);
            if(bytes.Length<3||bytes[0]!=0xff||bytes[1]!=0xd8||bytes[2]!=0xff)return null;
            return "data:image/jpeg;base64,"+Convert.ToBase64String(bytes);
        } finally { PushImages.Release(); }
    }
    public async Task<NotificationCommand[]> NotificationCommandsAsync(Guid user, NotificationEvent entry, NotificationCommandRequest? request, CancellationToken ct)
    {
        var callback = services.GetKeyedService<Func<Guid, string, string?, CancellationToken, Task<string>>>(NotificationIntegration.CommandsPrefix + entry.Source);
        if (callback is null) {
            if (request is not null) throw new NotificationException("unavailable", "Action provider unavailable", 503);
            return [];
        }
        try {
            var json = await callback(user, Contract.Serialize(entry), request is null ? null : Contract.Serialize(request), ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
            if (json.Length > 8192) throw new InvalidOperationException();
            return System.Text.Json.JsonSerializer.Deserialize<NotificationCommand[]>(json, Contract.Json) ?? [];
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { throw new NotificationException("action_changed", "Request changed or action unavailable. Refresh and try again.", 409); }
    }
    public bool NotificationAccessAvailable(string source)
    {
        try { return services.GetKeyedService<Func<Guid, string, CancellationToken, Task<bool>>>(NotificationIntegration.AccessPrefix + source) is not null; }
        catch { return false; }
    }
    public async Task<Guid?> CurrentUserAsync(HttpContext context, CancellationToken ct)
    {
        try { return (await NativeAuthorization.RequireAsync(context, services, administrator:false, elevated:false)).UserId; }
        catch (NativeAuthorizationFailure) { return null; }
    }
    public Task<bool> UserExistsAsync(Guid id, CancellationToken ct) => Task.FromResult(Users.GetUserById(id) is { } u && !u.HasPermission(PermissionKind.IsDisabled));
    public Task<bool> IsAdministratorAsync(Guid id, CancellationToken ct) => Task.FromResult(Users.GetUserById(id) is { } u && !u.HasPermission(PermissionKind.IsDisabled) && u.HasPermission(PermissionKind.IsAdministrator));
    public Task<IReadOnlyList<Guid>> AdministratorsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>(Users.GetUsers().Where(u=>u.HasPermission(PermissionKind.IsAdministrator)&&!u.HasPermission(PermissionKind.IsDisabled)).Select(u=>u.Id).Take(1001).ToArray());
    public Task<bool> CanAccessNotificationAsync(Guid id, NotificationEvent entry, CancellationToken ct)
    {
        if (entry.Source is "notifications" or "account-hub" && entry.Type is "library.movie.added" or "library.episode.added") {
            return Task.FromResult(CanAccessLibraryItem(id, entry));
        }
        var scopedAccess = services.GetKeyedService<Func<Guid, string, CancellationToken, Task<bool>>>(NotificationIntegration.AccessPrefix + entry.Source);
        if (scopedAccess is not null && !entry.AdminOnly) return CheckAccess(scopedAccess, id, entry, ct);
        if (!entry.AdminOnly && entry.Metadata?.GetValueOrDefault("notificationAccess") == "required") return Task.FromResult(false);
        if (entry.Source == "deletion-queue" && !entry.AdminOnly && entry.Metadata?.ContainsKey("proposalId") == true)
        {
            var access = services.GetKeyedService<Func<Guid, string, CancellationToken, Task<bool>>>("Notifications.Access.deletion-queue.1");
            return access?.Invoke(id, Contract.Serialize(entry), ct) ?? Task.FromResult(false);
        }
        if (!entry.Type.StartsWith("library.", StringComparison.Ordinal)) return UserExistsAsync(id,ct);
        return Task.FromResult(CanAccessLibraryItem(id, entry));
    }
    private bool CanAccessLibraryItem(Guid id, NotificationEvent entry)
    {
        if (!Guid.TryParse(entry.Metadata?.GetValueOrDefault("itemId"), out var itemId) || itemId == Guid.Empty) return false;
        try
        {
            var user = Users.GetUserById(id);
            var library = services.GetRequiredService<ILibraryManager>();
            var item = library.GetItemById(itemId);
            return user is not null && item is not null &&
                LibraryVisibility.Allows(user, item, library.GetCollectionFolders(item).Select(folder => folder.Id).ToArray());
        }
        catch { return false; }
    }
    private static async Task<bool> CheckAccess(Func<Guid, string, CancellationToken, Task<bool>> access, Guid id, NotificationEvent entry, CancellationToken ct)
    {
        try { return await access(id, Contract.Serialize(entry), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }
    public async Task AuthorizeManagementAsync(HttpContext context, bool configurationWrite, CancellationToken ct)
    {
        try { await NativeAuthorization.RequireAsync(context,services,administrator:true,elevated:true); }
        catch (NativeAuthorizationFailure) { throw new NotificationException("unauthorized","Administrator required",403); }
    }
    public Task AuthorizeAuditAsync(HttpContext context,CancellationToken ct) => AuthorizeManagementAsync(context,false,ct);
    public bool DiscordAvailable => services.GetKeyedService<Func<string,CancellationToken,Task<string>>>(DiscordBridge.Api.DiscordBridgeClient.ServiceKey) is not null;
    public Task<string?> DiscordLinkAsync(Guid id,CancellationToken ct) => services.GetKeyedService<Func<Guid,CancellationToken,Task<string?>>>("Notifications.DiscordLink.1")?.Invoke(id,ct) ?? Task.FromResult<string?>(null);
    public async Task<object> AppendAuditAsync(AuditEvent entry,CancellationToken ct)
    {
        var upstream=services.GetKeyedService<Func<string,CancellationToken,Task<string>>>(NotificationIntegration.HubAuditKey);
        if(upstream is not null && !entry.EventType.StartsWith("notifications.",StringComparison.Ordinal)) {
            // Only framework JSON crosses the optional plugin boundary. A failed
            // configured owner is not replaced by a second local audit ledger.
            var reply=await upstream(Contract.Serialize(entry),ct);
            if(System.Text.Encoding.UTF8.GetByteCount(reply)>8192)throw new NotificationException("unavailable","Audit owner unavailable",503);
            using var result=System.Text.Json.JsonDocument.Parse(reply,new(){MaxDepth=8});
            if(result.RootElement.ValueKind!=System.Text.Json.JsonValueKind.Object || !result.RootElement.TryGetProperty("status",out var status) || status.ValueKind!=System.Text.Json.JsonValueKind.String || status.GetString() is not ("accepted" or "duplicate"))
                throw new NotificationException("unavailable","Audit owner did not acknowledge the event",503);
            return result.RootElement.Clone();
        }
        Directory.CreateDirectory(storage.DirectoryPath);
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=Path.Combine(storage.DirectoryPath,"audit.db") }.ToString());
        await db.OpenAsync(ct);
        using var command=db.CreateCommand();
        command.CommandText="CREATE TABLE IF NOT EXISTS notification_audit(id TEXT PRIMARY KEY,hash TEXT NOT NULL,payload TEXT NOT NULL);";
        await command.ExecuteNonQueryAsync(ct);
        using var transaction=db.BeginTransaction(deferred:false);command.Transaction=transaction;
        var json=Contract.Serialize(entry);
        var hash=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));
        command.CommandText="SELECT hash FROM notification_audit WHERE id=$id";command.Parameters.AddWithValue("$id",entry.EventId.ToString("D"));
        var prior=await command.ExecuteScalarAsync(ct) as string;
        if(prior is not null && prior!=hash)throw new NotificationException("rejected","Audit event identity conflict",409);
        if(prior is null){
            command.CommandText="INSERT INTO notification_audit VALUES($id,$hash,$body)";
            command.Parameters.AddWithValue("$hash",hash);
            command.Parameters.AddWithValue("$body",storage.Protection().CreateProtector("Notifications.Audit.1").Protect(json));
            await command.ExecuteNonQueryAsync(ct);
        }
        transaction.Commit();return new { status=prior is null?"accepted":"duplicate" };
    }
    public Task<object> ExportAuditAsync(string format,CancellationToken ct) => Task.FromException<object>(new NotificationException("unsupported_operation","Use the owning audit provider",409));
}
public sealed class BridgeTransport(DiscordBridge.Api.DiscordBridgeClient bridge) : IDiscordTransport
{
    public async Task<SendResult> SendAsync(string destination,bool directMessage,string text,string deliveryId,CancellationToken ct)
    {
        var result=await bridge.CallDeliveryAsync(new { destination,directMessage,text,deliveryId },ct);
        if(result is not {} value)return new(false,true,"discord_bridge_unavailable");
        if(value.ValueKind==System.Text.Json.JsonValueKind.Object && value.TryGetProperty("ok",out var ok)) {
            if(ok.ValueKind==System.Text.Json.JsonValueKind.True && value.TryGetProperty("data",out var data) && data.ValueKind==System.Text.Json.JsonValueKind.Object && data.TryGetProperty("delivered",out var delivered) && delivered.ValueKind==System.Text.Json.JsonValueKind.True)return new(true);
            if(ok.ValueKind==System.Text.Json.JsonValueKind.False && value.TryGetProperty("error",out var error) && error.ValueKind==System.Text.Json.JsonValueKind.Object && error.TryGetProperty("code",out var code) && code.ValueKind==System.Text.Json.JsonValueKind.String && error.TryGetProperty("retryable",out var retry)) {
                // Only the Bridge's explicit pre-effect unavailable response is
                // retryable. Unknown/malformed outcomes are not proof of rejection.
                if(code.GetString()=="unavailable" && retry.ValueKind==System.Text.Json.JsonValueKind.True)return new(false,true,"discord_bridge_unavailable");
                if(code.GetString() is "denied" or "invalid_request" && retry.ValueKind==System.Text.Json.JsonValueKind.False)return new(false,false,"discord_bridge_denied");
            }
        }
        return new(false,false,"delivery_uncertain");
    }
}
