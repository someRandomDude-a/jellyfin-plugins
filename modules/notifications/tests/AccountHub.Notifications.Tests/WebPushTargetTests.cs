using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace AccountHub.Notifications.Tests;

public sealed class WebPushTargetTests
{
    private static byte[] Decode(string value)=>Convert.FromBase64String(value.Replace('-','+').Replace('_','/')+new string('=',(4-value.Length%4)%4));
    // Independent receiver-side RFC 8291 implementation uses explicit HMAC steps,
    // rather than the sender's HKDF API. The decoder itself is checked against
    // the public RFC section-5 vector (these are published example keys).
    private static byte[] Open(byte[] body,ECDiffieHellman receiver,byte[] publicKey,byte[] auth)
    {
        Assert.Equal(4096U,BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16,4)));Assert.Equal(65,body[20]);
        var senderKey=body[21..86];using var sender=ECDiffieHellman.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,Q=new(){X=senderKey[1..33],Y=senderKey[33..65]}});
        var shared=receiver.DeriveRawSecretAgreement(sender.PublicKey);
        var combined=HMACSHA256.HashData(HMACSHA256.HashData(auth,shared),(byte[])[..Encoding.ASCII.GetBytes("WebPush: info\0"),..publicKey,..senderKey,1]);
        var prk=HMACSHA256.HashData(body[..16],combined);
        var key=HMACSHA256.HashData(prk,(byte[])[..Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"),1])[..16];
        var nonce=HMACSHA256.HashData(prk,(byte[])[..Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"),1])[..12];
        var clear=new byte[body.Length-86-16];using var aes=new AesGcm(key,16);aes.Decrypt(nonce,body.AsSpan(86,clear.Length),body.AsSpan(body.Length-16),clear);
        Assert.Equal(2,clear[^1]);return clear[..^1];
    }
    [Fact] public void ReceiverMatchesThePublishedRfc8291Vector()
    {
        var key=Decode("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4");
        using var receiver=ECDiffieHellman.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,Q=new(){X=key[1..33],Y=key[33..65]},D=Decode("q1dXpw3UpT5VOmu_cf_v6ih07Aems3njxI-JWgLcM94")});
        var body=Decode("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN");
        Assert.Equal("When I grow up, I want to be a watermelon",Encoding.UTF8.GetString(Open(body,receiver,key,Decode("BTBZMqHH6r4Tts7J_aSIgg"))));
    }
    [Fact] public void PushRoutingIsBrowserDecryptableOpaqueFreshAndAuthenticated()
    {
        using var receiver=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);var point=receiver.ExportParameters(false);byte[] key=[4,..point.Q.X!,..point.Q.Y!];
        var auth=RandomNumberGenerator.GetBytes(16);var subscription=new PushSubscription("https://fcm.googleapis.com/owned-synthetic",WebPush.Encode(key),WebPush.Encode(auth));var id=Guid.NewGuid();
        var body=WebPush.EncryptTarget(subscription,id);var second=WebPush.EncryptTarget(subscription,id);Assert.False(body.SequenceEqual(second));Assert.InRange(body.Length,87,4096);
        using var json=JsonDocument.Parse(Open(body,receiver,key,auth));Assert.Equal(2,json.RootElement.EnumerateObject().Count());Assert.Equal(1,json.RootElement.GetProperty("v").GetInt32());Assert.Equal(id,json.RootElement.GetProperty("notificationId").GetGuid());
        Assert.DoesNotContain(id.ToString(),Encoding.UTF8.GetString(body));
        var tampered=(byte[])body.Clone();tampered[^1]^=1;Assert.Throws<AuthenticationTagMismatchException>(()=>Open(tampered,receiver,key,auth));
        Assert.Throws<AuthenticationTagMismatchException>(()=>Open(body,receiver,key,RandomNumberGenerator.GetBytes(16)));
    }
    private sealed class Capture:IWebPushTransport
    {
        public List<byte[]> Payloads { get; }=[];
        public Task<PushResponse> SendAsync(string endpoint,string authorization,CancellationToken ct,string urgency,byte[] payload){Payloads.Add(payload);return Task.FromResult(new PushResponse(System.Net.HttpStatusCode.Created));}
    }
    [Fact] public async Task WorkerEncryptsTheExactInboxRowNotTheEventOrProducerLink()
    {
        var f=new Fixture();f.Store.ConfigurePush(0,true,"https://example.test/");
        using var receiver=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);var point=receiver.ExportParameters(false);byte[] key=[4,..point.Q.X!,..point.Q.Y!];var auth=RandomNumberGenerator.GetBytes(16);
        f.Store.SavePush(f.Host.Alice,new("https://fcm.googleapis.com/owned-routing",WebPush.Encode(key),WebPush.Encode(auth)));
        var entry=f.Event() with{Title="PRIVATE MEDIA",Link="web/index.html#/details?id=private"};await f.Publish(entry);
        var row=Assert.Single(f.Store.Inbox(f.Host.Alice,0,25,null,false));Assert.NotEqual(entry.EventId,row.Id);
        var transport=new Capture();await new WebPush(f.Store,f.Host,f.Clock,transport).ProcessAsync(default);
        using var payload=JsonDocument.Parse(Open(Assert.Single(transport.Payloads),receiver,key,auth));
        Assert.Equal(row.Id,payload.RootElement.GetProperty("notificationId").GetGuid());Assert.Equal(2,payload.RootElement.EnumerateObject().Count());Assert.Empty(f.Store.PushJobs());
    }
}
