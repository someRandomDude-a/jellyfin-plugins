using System.Security.Cryptography;
using System.Text;
using AccountHub;
using AccountHub.Api;
using AccountHub.Notifications;
using AccountHub.Security;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace AccountHub.Tests;

public sealed class SecurityReceiptIntegrationTests
{
    private sealed class PoolCleanup(string path):IDisposable
    {
        public void Dispose(){using var connection=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=path,DefaultTimeout=10}.ToString());Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);}
    }
    private sealed class Compat : ISecurityCompatibility
    {
        public string State { get; set; }="ok";
        public Compatibility Check()=>new(State,"fixture",DateTimeOffset.UtcNow);
    }
    private static readonly byte[] Signing=Encoding.UTF8.GetBytes("synthetic-signing-key-32-bytes-long");
    private static readonly byte[] Privacy=Encoding.UTF8.GetBytes("synthetic-privacy-key-32-bytes-long");
    private static string Signature(byte[] body,string stamp)=>"sha256="+Convert.ToHexStringLower(HMACSHA256.HashData(Signing,(byte[])[..Encoding.UTF8.GetBytes(stamp+"."),..body]));

    [Fact] public async Task NativeSecurityReceiptIsSanitizedDeduplicatedAndAcknowledgedIndependentlyAcrossRestart()
    {
        await using var f=new StoreFixture();Directory.CreateDirectory(f.Paths.DataDirectory);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(f.Paths.DataDirectory,"notification-test-keys")));
        var options=new NotificationOptions{DatabasePath=Path.Combine(f.Paths.DataDirectory,"notification-test.db")};using var cleanup=new PoolCleanup(options.DatabasePath);var store=new NotificationStore(options,protection,f.Clock);
        var limiter=new IngressLimiter(f.Clock);var compat=new Compat();var receiver=new SecurityWebhook(compat,new SecurityReceiptAdapter(store,limiter),new SecurityIngressBudget(limiter),f.Clock);
        var body=Encoding.UTF8.GetBytes("{\"event\":\"lockout\",\"payload\":{\"username\":\"fixture-private-name\",\"ip\":\"192.0.2.55\",\"token\":\"fixture-secret\"}}");
        var stamp=f.Clock.Now.ToUnixTimeSeconds().ToString();var signature=Signature(body,stamp);
        async Task<ReceiptResult> Receive(SecurityWebhook target)=>await target.ReceiveAsync(new MemoryStream(body),stamp,signature,"fixture-source",Signing,Privacy,"hub",default);
        Assert.Equal("accepted",(await Receive(receiver)).Status);Assert.Equal("duplicate",(await Receive(receiver)).Status);
        var receipt=Assert.Single(store.PendingReceipts());Assert.NotNull(receipt.Event);Assert.NotNull(receipt.Audit);var serialized=Contract.Serialize(receipt.Event)+Contract.Serialize(receipt.Audit);
        Assert.DoesNotContain("fixture-private-name",serialized);Assert.DoesNotContain("192.0.2.55",serialized);Assert.DoesNotContain("fixture-secret",serialized);
        Assert.Equal("security.lockout",receipt.Event!.Type);Assert.NotNull(receipt.Audit);
        store.AcknowledgeReceipt(receipt.Hash,audit:false);var reopened=new NotificationStore(options,protection,f.Clock);
        var pending=Assert.Single(reopened.PendingReceipts());Assert.Null(pending.Event);Assert.NotNull(pending.Audit);
        var second=new SecurityWebhook(compat,new SecurityReceiptAdapter(reopened,new IngressLimiter(f.Clock)),new SecurityIngressBudget(new IngressLimiter(f.Clock)),f.Clock);
        Assert.Equal("duplicate",(await Receive(second)).Status);reopened.AcknowledgeReceipt(receipt.Hash,audit:true);Assert.Empty(reopened.PendingReceipts());
        Assert.Equal("duplicate",(await Receive(second)).Status);
    }
    [Fact] public async Task QuarantinedNativeSecurityReceiptNeverBecomesAlertAfterRecoveryOrRestart()
    {
        await using var f=new StoreFixture();Directory.CreateDirectory(f.Paths.DataDirectory);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(f.Paths.DataDirectory,"notification-test-keys")));
        var options=new NotificationOptions{DatabasePath=Path.Combine(f.Paths.DataDirectory,"notification-test.db")};using var cleanup=new PoolCleanup(options.DatabasePath);var store=new NotificationStore(options,protection,f.Clock);
        var compat=new Compat{State="incompatible"};var limiter=new IngressLimiter(f.Clock);var receiver=new SecurityWebhook(compat,new SecurityReceiptAdapter(store,limiter),new SecurityIngressBudget(limiter),f.Clock);
        var body=Encoding.UTF8.GetBytes("{\"event\":\"suspicious_login\",\"payload\":{\"token\":\"fixture-secret\"}}");var stamp=f.Clock.Now.ToUnixTimeSeconds().ToString();var signature=Signature(body,stamp);
        async Task<ReceiptResult> Receive(SecurityWebhook target)=>await target.ReceiveAsync(new MemoryStream(body),stamp,signature,"fixture-source",Signing,Privacy,"hub",default);
        Assert.Equal("quarantined",(await Receive(receiver)).Status);Assert.Empty(store.PendingReceipts());
        compat.State="ok";var reopened=new NotificationStore(options,protection,f.Clock);var nextLimiter=new IngressLimiter(f.Clock);var next=new SecurityWebhook(compat,new SecurityReceiptAdapter(reopened,nextLimiter),new SecurityIngressBudget(nextLimiter),f.Clock);
        Assert.Equal("duplicate",(await Receive(next)).Status);Assert.Empty(reopened.PendingReceipts());
        using var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+options.DatabasePath);db.Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT status,event,audit FROM nh_receipts";
        using var row=cmd.ExecuteReader();Assert.True(row.Read());Assert.Equal("quarantine",row.GetString(0));Assert.True(row.IsDBNull(1));Assert.DoesNotContain("fixture-secret",row.GetString(2));Assert.False(row.Read());
    }
}
