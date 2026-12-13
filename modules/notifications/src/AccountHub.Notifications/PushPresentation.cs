using System.Security.Cryptography;
using System.Text;
using AccountHub.Api;

namespace AccountHub.Notifications;

public sealed record PushContentRequest(string DeviceId, Guid NotificationId, long Timestamp, string Proof);
public sealed record PushContent(string Title, string Body, string? Image);

// Possession of this device's push auth key grants a read of one currently
// accessible inbox row, never native login, navigation or command authority.
public sealed class PushPresentation(NotificationStore store, INotificationHost host, NotificationService service, TimeProvider clock)
{
    private static readonly SemaphoreSlim Capacity = new(4);
    public static string Proof(PushSubscription subscription, Guid id, long timestamp) => WebPush.Encode(HMACSHA256.HashData(
        Convert.FromBase64String(subscription.Auth.Replace('-','+').Replace('_','/')+"=="),
        Encoding.UTF8.GetBytes($"jellyfin-push-content-v1\n{id:D}\n{timestamp}")));
    private static NotificationException Missing() => new("not_found", "Notification unavailable", 404);
    public async Task<PushContent> ReadAsync(PushContentRequest request, CancellationToken ct)
    {
        if(request.DeviceId is not {Length:64} || !request.DeviceId.All(char.IsAsciiHexDigit) || request.NotificationId==Guid.Empty ||
            request.Proof is not {Length:43} || request.Timestamp < clock.GetUtcNow().ToUnixTimeSeconds()-90 || request.Timestamp > clock.GetUtcNow().ToUnixTimeSeconds()+90 || !store.PushSettings().Enabled) throw Missing();
        var target=store.PushTarget(request.DeviceId);
        if(target is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Proof(target.Subscription,request.NotificationId,request.Timestamp)),Encoding.ASCII.GetBytes(request.Proof))) throw Missing();
        if(!await Capacity.WaitAsync(0,ct)) throw new NotificationException("unavailable","Push content busy",503);
        try {
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);budget.CancelAfter(TimeSpan.FromSeconds(6));ct=budget.Token;
            if(!await host.UserExistsAsync(target.User,ct)) throw Missing();
            var entry=Current(target.User,request.NotificationId,await host.IsAdministratorAsync(target.User,ct));
            if(entry is null || !await host.CanAccessNotificationAsync(target.User,entry,ct)) throw Missing();
            var catalogs=service.CatalogForOpen();var preferences=store.Preferences(target.User);
            if(entry.Severity!="critical" && (!NotificationService.Enabled(preferences,entry,"in-app",NotificationService.DefaultsFor(entry,catalogs)?.InApp??true) || !NotificationService.CategoryEnabled(preferences,entry,"in-app"))) throw Missing();
            if (NotificationDeliveryModes.PushUrgency(NotificationService.Importance(preferences, entry, NotificationService.DefaultsFor(entry, catalogs)?.Importance)) is null) throw Missing();
            var presented=NotificationService.Present(entry,catalogs);
            string? image=null;
            try { image=await host.PushImageAsync(target.User,entry,ct); } catch(Exception error) when(error is not OperationCanceledException) { /* Artwork is optional; content remains useful. */ }
            if(image is not null && (image.Length>350000 || !image.StartsWith("data:image/jpeg;base64,",StringComparison.Ordinal))) image=null;
            // Recheck after optional artwork work; disabling/removing the device or
            // revoking media/admin access must not publish a stale projection.
            if(!store.PushSettings().Enabled || store.PushTarget(target.Id)!=target || !await host.UserExistsAsync(target.User,ct) || Current(target.User,request.NotificationId,await host.IsAdministratorAsync(target.User,ct))?.EventId!=entry.EventId || !await host.CanAccessNotificationAsync(target.User,entry,ct)) throw Missing();
            preferences=store.Preferences(target.User);
            if(entry.Severity!="critical"&&(!NotificationService.Enabled(preferences,entry,"in-app",NotificationService.DefaultsFor(entry,catalogs)?.InApp??true)||!NotificationService.CategoryEnabled(preferences,entry,"in-app"))||NotificationDeliveryModes.PushUrgency(NotificationService.Importance(preferences,entry,NotificationService.DefaultsFor(entry,catalogs)?.Importance)) is null)throw Missing();
            var source=entry.Source switch {"account-hub"=>"Account Hub","deletion-queue"=>"Deletion Requests","private-syncplay"=>"Private SyncPlay","jellyfin-security"=>"Security","discord-bridge"=>"Discord Bridge","notifications"=>"Jellyfin",_=>"Jellyfin"};
            var fallback = "Open Jellyfin to review this update.";
            if (entry.Source is "notifications" or "account-hub")
                fallback = entry.Type switch
                {
                    "library.movie.added" => "New movie added to your library.",
                    "library.episode.added" => "New episode added to your library.",
                    _ => fallback
                };
            return new(Text(source+" · "+presented.Title,160,source),Text(presented.Body,500,fallback),image);
        } finally { Capacity.Release(); }
    }
    private NotificationEvent? Current(Guid user,Guid id,bool administrator) {
        var found=store.InboxItemForOpen(user,id,administrator);
        return found is {} value&&!value.Blocked&&!value.Row.Dismissed?value.Row.Event:null;
    }
    private static string Text(string value,int limit,string fallback) {
        var clean=string.Join(' ',value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        clean=new string(clean.Where(c=>!char.IsControl(c)&&c is not ('\u202a' or '\u202b' or '\u202c' or '\u202d' or '\u202e' or '\u2066' or '\u2067' or '\u2068' or '\u2069')).ToArray());
        if(clean.Length==0)return fallback;
        if(clean.Length<=limit)return clean;
        var length=limit-1;if(char.IsHighSurrogate(clean[length-1]))length--;return clean[..length]+"…";
    }
}
