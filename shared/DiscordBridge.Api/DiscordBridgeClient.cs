using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace DiscordBridge.Api;

/// <summary>Optional bridge. Only framework strings/delegates cross plugin load contexts.</summary>
public sealed class DiscordBridgeClient(IServiceProvider services)
{
    private readonly TimeProvider time = TimeProvider.System;
    public DiscordBridgeClient(IServiceProvider services, TimeProvider time) : this(services) { this.time=time; }
    public const string ServiceKey = "Jellyfin.DiscordBridge.Api.1";
    public const string IdentityKey = "AccountHub.DiscordIdentity.1";
    public const string LibraryCaptureKey = "Jellyfin.DiscordBridge.LibraryCapture.1";
    public const string PublicUrlKey = "Jellyfin.DiscordBridge.PublicUrl.1";
    public const string PermissionKey = "Jellyfin.DiscordBridge.Permission.1";
    public const string InvitePolicyKey = "Jellyfin.DiscordBridge.InvitePolicy.1";
    public const string AvailabilityKey = "Jellyfin.DiscordBridge.Availability.1";
    public bool InviteOptionsPermitted(Guid nativeUser,int uses,int expiryMinutes)
    {
        try { return services.GetKeyedService<Func<Guid,int,int,bool>>(InvitePolicyKey)?.Invoke(nativeUser,uses,expiryMinutes)??true; }
        catch { return false; }
    }
    public bool Permitted(Guid nativeUser, string action)
    {
        try { return services.GetKeyedService<Func<Guid, string, bool>>(PermissionKey)?.Invoke(nativeUser, action) ?? true; }
        catch { return false; } // Present but unreadable policy never grants permission.
    }
    private readonly SemaphoreSlim gate = new(1, 1);
    private Task<string>? inflight;
    public async Task<string?> UsernameAsync(string discordId,CancellationToken ct=default)
    {
        try {
        var result=await CallAsync("identity.profile",new{discordId},ct);
        if(result is not {} reply||!reply.TryGetProperty("ok",out var ok)||ok.ValueKind!=JsonValueKind.True||!reply.TryGetProperty("data",out var data)||!data.TryGetProperty("discordId",out var id)||id.ValueKind!=JsonValueKind.String||id.GetString()!=discordId||!data.TryGetProperty("username",out var name)||name.ValueKind!=JsonValueKind.String)return null;
        return DiscordIdentityLabel.Username(name.GetString());
        }catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}catch{return null;}
    }
    public Task<JsonElement?> CallAsync(string operation, object payload, CancellationToken ct = default) => CallCoreAsync(operation,payload,false,ct);
    // Null proves this client did not invoke the handler. Once invoked, a lost or
    // unreadable response cannot prove that the external effect was rejected.
    public Task<JsonElement?> CallDeliveryAsync(object payload, CancellationToken ct = default) => CallCoreAsync("send",payload,true,ct);
    public Task<JsonElement?> CallSecretDeliveryAsync(object payload, CancellationToken ct = default) => CallCoreAsync("send.secret",payload,true,ct);
    private static JsonElement UncertainDelivery() => JsonSerializer.SerializeToElement(new { apiVersion="1",ok=false,error=new { code="outcome_uncertain",retryable=false } });
    private async Task<JsonElement?> CallCoreAsync(string operation, object payload, bool preserveUncertainty, CancellationToken ct)
    {
        if (!await gate.WaitAsync(0, ct).ConfigureAwait(false)) return null;
        var invoked=false;
        try
        {
            if (inflight is { IsCompleted: false }) return null;
            var handler = services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(ServiceKey);
            if (handler is null) return null;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25),time);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct,deadline.Token);
            var request=JsonSerializer.Serialize(new { apiVersion = "1", operation, payload });
            ct.ThrowIfCancellationRequested();
            invoked=true;
            inflight = handler(request, timeout.Token);
            _ = inflight.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var reply = await inflight.WaitAsync(timeout.Token).ConfigureAwait(false);
            if (System.Text.Encoding.UTF8.GetByteCount(reply) > 65536) return preserveUncertainty ? UncertainDelivery() : null;
            using var doc = JsonDocument.Parse(reply);
            return doc.RootElement.GetProperty("apiVersion").GetString() == "1" ? doc.RootElement.Clone() : preserveUncertainty ? UncertainDelivery() : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return preserveUncertainty && invoked ? UncertainDelivery() : null; }
        finally { gate.Release(); }
    }
}
