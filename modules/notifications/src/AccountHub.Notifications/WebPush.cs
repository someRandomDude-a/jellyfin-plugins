using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Buffers.Binary;
using AccountHub.Api;

namespace AccountHub.Notifications;

public sealed record PushSubscription(string Endpoint,string P256dh,string Auth);
public sealed record PushConfiguration(long Revision,bool Enabled,string PublicKey,string PrivateKey)
{
    public string Subject{get;init;}="";
    public bool DefaultOn { get; init; }
    public const string DefaultConsentMessage="Would you like to allow us to send you push notifications? You can turn this off at any time";
    public string ConsentMessage { get; init; } = DefaultConsentMessage;
}
public sealed record PushTarget(string Id,Guid User,PushSubscription Subscription);
public sealed record PushJob(string Id,Guid User,Guid NotificationId,Guid EventId,int Attempts);
public enum PushOutcome { Complete, Uncertain, Partial, RateLimited, Rejected }
public sealed record PushResponse(HttpStatusCode Status,TimeSpan? RetryAfter=null);
public interface IWebPushTransport
{
    Task<PushResponse> SendAsync(string endpoint,string authorization,CancellationToken ct,string urgency,byte[] payload);
}
public sealed class WebPushTransport:IWebPushTransport
{
    public async Task<PushResponse> SendAsync(string endpoint,string authorization,CancellationToken ct,string urgency,byte[] payload){
        Validation.Require(WebPush.AllowedEndpoint(endpoint),"Unsupported push service");
        Validation.Require(urgency is "normal" or "high","Unsupported push urgency");
        using var handler=new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false,ConnectTimeout=TimeSpan.FromSeconds(5)};
        handler.ConnectCallback=async(context,token)=>{
            var addresses=await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host,token);
            var address=addresses.FirstOrDefault(a=>WebhookSender.AllowedAddress(a,false))??throw new HttpRequestException("Push address unavailable");
            var socket=new System.Net.Sockets.Socket(address.AddressFamily,System.Net.Sockets.SocketType.Stream,System.Net.Sockets.ProtocolType.Tcp);
            try{await socket.ConnectAsync(new IPEndPoint(address,context.DnsEndPoint.Port),token);return new System.Net.Sockets.NetworkStream(socket,true);}catch{socket.Dispose();throw;}
        };
        using var client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(10)};
        Validation.Require(payload.Length is >86 and <=4096,"Invalid encrypted Push payload");
        using var request=new HttpRequestMessage(HttpMethod.Post,endpoint){Content=new ByteArrayContent(payload)};
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Content.Headers.ContentType=new("application/octet-stream");
        request.Headers.TryAddWithoutValidation("Authorization",authorization);request.Headers.Add("TTL","60");request.Headers.Add("Urgency",urgency);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        var retry=response.Headers.RetryAfter;
        return new(response.StatusCode,retry?.Delta??(retry?.Date is {} date?date-DateTimeOffset.UtcNow:null));
    }
}

// RFC 8030/8291/8292 Web Push. Only an encrypted opaque inbox-row ID is sent;
// no media, native identity, credential, URL or action capability is included.
public sealed class WebPush(NotificationStore store,INotificationHost host,TimeProvider clock,IWebPushTransport? transport=null)
{
    // Only an origin is sent to the push provider: no paths, queries, credentials,
    // forwarded-header parsing or client-supplied arbitrary contact URLs.
    public static string AutomaticSubject(string? serverUrl,Microsoft.AspNetCore.Http.HttpRequest request){
        if(Uri.TryCreate(serverUrl,UriKind.Absolute,out var configured)&&configured.Scheme=="https"&&configured.UserInfo.Length==0)
            return configured.GetLeftPart(UriPartial.Authority)+"/";
        if(!Uri.TryCreate(request.Scheme+"://"+request.Host.ToUriComponent(),UriKind.Absolute,out var client)||client.UserInfo.Length!=0||client.Scheme is not ("http" or "https"))
            throw new NotificationException("invalid_request","Open Jellyfin using its normal server address to enable notifications.");
        // The VAPID server identifier must be HTTPS, even when setup is done
        // over a local HTTP connection. It is not a callback or redirect URL.
        return new UriBuilder(client){Scheme="https",Port=client.IsDefaultPort?-1:client.Port}.Uri.GetLeftPart(UriPartial.Authority)+"/";
    }
    public static string Encode(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    private static byte[] Decode(string text)=>Convert.FromBase64String(text.Replace('-','+').Replace('_','/')+new string('=',(4-text.Length%4)%4));
    public static bool AllowedEndpoint(string endpoint)=>Uri.TryCreate(endpoint,UriKind.Absolute,out var uri)&&uri.Scheme=="https"&&uri.Port==443&&uri.UserInfo.Length==0&&uri.Fragment.Length==0&&endpoint.Length<=2048&&
        (uri.Host=="fcm.googleapis.com"||uri.Host=="web.push.apple.com"||uri.Host=="updates.push.services.mozilla.com"||uri.Host.EndsWith(".push.services.mozilla.com",StringComparison.Ordinal));
    public static void Validate(PushSubscription subscription){
        Validation.Require(subscription is not null&&subscription.Endpoint is not null&&AllowedEndpoint(subscription.Endpoint)&&subscription.P256dh is {Length:87}&&subscription.Auth is {Length:22},"Unsupported push service or keys");
        try {var key=Decode(subscription.P256dh);var auth=Decode(subscription.Auth);Validation.Require(key.Length==65&&key[0]==4&&auth.Length==16,"Invalid push keys");using var ec=ECDiffieHellman.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,Q=new(){X=key[1..33],Y=key[33..65]}});}
        catch(Exception e)when(e is FormatException or CryptographicException or ArgumentException){throw new NotificationException("invalid_request","Invalid push keys");}
    }
    public static PushConfiguration Create(long revision,bool enabled){using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);var p=key.ExportParameters(false);return new(revision,enabled,Encode([4,..p.Q.X!,..p.Q.Y!]),Encode(key.ExportECPrivateKey()));}
    public static byte[] EncryptTarget(PushSubscription subscription,Guid notificationId){
        Validate(subscription);Validation.Require(notificationId!=Guid.Empty,"Missing Push target");
        var receiver=Decode(subscription.P256dh);using var recipient=ECDiffieHellman.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,Q=new(){X=receiver[1..33],Y=receiver[33..65]}});
        using var sender=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);var point=sender.ExportParameters(false);byte[] publicKey=[4,..point.Q.X!,..point.Q.Y!];
        var shared=sender.DeriveRawSecretAgreement(recipient.PublicKey);var salt=RandomNumberGenerator.GetBytes(16);
        var ikm=HKDF.DeriveKey(HashAlgorithmName.SHA256,shared,32,Decode(subscription.Auth),[..Encoding.ASCII.GetBytes("WebPush: info\0"),..receiver,..publicKey]);
        var key=HKDF.DeriveKey(HashAlgorithmName.SHA256,ikm,16,salt,Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce=HKDF.DeriveKey(HashAlgorithmName.SHA256,ikm,12,salt,Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));
        try{
            byte[] clear=[..Encoding.UTF8.GetBytes(Contract.Serialize(new{v=1,notificationId})),2];
            var body=new byte[86+clear.Length+16];salt.CopyTo(body,0);BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(16,4),4096);body[20]=65;publicKey.CopyTo(body,21);
            using var aes=new AesGcm(key,16);aes.Encrypt(nonce,clear,body.AsSpan(86,clear.Length),body.AsSpan(86+clear.Length,16));return body;
        }finally{CryptographicOperations.ZeroMemory(shared);CryptographicOperations.ZeroMemory(ikm);CryptographicOperations.ZeroMemory(key);}
    }
    public static string Authorization(PushConfiguration config,string endpoint,DateTimeOffset now){
        var uri=new Uri(endpoint);var header=Encode(Encoding.UTF8.GetBytes("{\"typ\":\"JWT\",\"alg\":\"ES256\"}"));
        var payload=Encode(Encoding.UTF8.GetBytes(Contract.Serialize(new{aud=uri.GetLeftPart(UriPartial.Authority),exp=now.AddHours(1).ToUnixTimeSeconds(),sub=config.Subject})));
        var input=header+"."+payload;using var signer=ECDsa.Create();signer.ImportECPrivateKey(Decode(config.PrivateKey),out _);
        return "vapid t="+input+"."+Encode(signer.SignData(Encoding.ASCII.GetBytes(input),HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation))+", k="+config.PublicKey;
    }
    public async Task ProcessAsync(CancellationToken ct){
        var config=store.PushSettings();if(!config.Enabled)return;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);budget.CancelAfter(TimeSpan.FromSeconds(15));
        foreach(var job in store.PushJobs()){
            ct.ThrowIfCancellationRequested();
            if(budget.IsCancellationRequested)break;
            var entry=store.InboxEvent(job.User,job.NotificationId,await host.IsAdministratorAsync(job.User,ct));
            if(entry is null||entry.EventId!=job.EventId||!await host.UserExistsAsync(job.User,ct)||!await host.CanAccessNotificationAsync(job.User,entry,ct)){store.DiscardPush(job);continue;}
            var preferences = store.Preferences(job.User);
            var defaults = NotificationService.DefaultsFor(entry, store.NotificationTypes());
            if (entry.Severity != "critical" && (!NotificationService.Enabled(preferences, entry, "in-app", defaults?.InApp ?? true) ||
                !NotificationService.CategoryEnabled(preferences, entry, "in-app"))) { store.DiscardPush(job); continue; }
            var urgency = NotificationDeliveryModes.PushUrgency(NotificationService.Importance(preferences, entry, defaults?.Importance));
            if (urgency is null) { store.DiscardPush(job); continue; }
            if(!store.ClaimPush(job))continue;
            var accepted=false;var uncertain=false;var rateLimited=false;var rejected=false;TimeSpan? retryAfter=null;
            foreach(var target in store.PushTargets(job.User)){
                if(budget.IsCancellationRequested){rejected=true;break;}
                if(!store.PushSettings().Enabled)break;
                if(!await host.UserExistsAsync(job.User,ct)||entry.AdminOnly&&!await host.IsAdministratorAsync(job.User,ct)||!await host.CanAccessNotificationAsync(job.User,entry,ct))break;
                if(store.PushTarget(target.Id)!=target)continue;
                var inFlight=false;
                try{
                    if(!AllowedEndpoint(target.Subscription.Endpoint)){store.RemovePush(job.User,target.Id);continue;}
                    var authorization=Authorization(config,target.Subscription.Endpoint,clock.GetUtcNow());
                    var payload=EncryptTarget(target.Subscription,job.NotificationId);
                    budget.Token.ThrowIfCancellationRequested();
                    inFlight=true;
                    var response=await (transport??new WebPushTransport()).SendAsync(target.Subscription.Endpoint,authorization,budget.Token,urgency,payload);
                    inFlight=false;
                    var status=response.Status;
                    if(status is HttpStatusCode.Gone or HttpStatusCode.NotFound)store.RemovePush(job.User,target.Id);
                    else if((int)status>=200&&(int)status<300)accepted=true;
                    else if((int)status==429){rateLimited=true;if(response.RetryAfter is {} delay&&(retryAfter is null||delay>retryAfter))retryAfter=delay;}
                    else if((int)status>=500)uncertain=true;
                    else rejected=true;
                }catch(OperationCanceledException)when(ct.IsCancellationRequested){
                    store.CompletePush(job,inFlight?PushOutcome.Uncertain:accepted?PushOutcome.Partial:PushOutcome.Rejected);
                    throw;
                }catch{if(inFlight)uncertain=true;else rejected=true;}
                if(uncertain)break;
            }
            store.CompletePush(job,uncertain?PushOutcome.Uncertain:accepted&&(rateLimited||rejected)?PushOutcome.Partial:rejected?PushOutcome.Rejected:rateLimited?PushOutcome.RateLimited:PushOutcome.Complete,retryAfter);
        }
    }
}
