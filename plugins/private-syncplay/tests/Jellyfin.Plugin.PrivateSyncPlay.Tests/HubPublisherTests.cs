using System.Text.Json;
using AccountHub.Api;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.PrivateSyncPlay.Tests;

public sealed class HubPublisherTests
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task AuditUsesItsOwnerEvenWhenStandaloneNotificationsIsUnready(bool notificationsPresent)
    {
        SQLitePCL.Batteries_V2.Init();var path=Path.Combine(Path.GetTempPath(),"opencode","psp-independent-audit-"+Guid.NewGuid().ToString("N"));
        try
        {
            var calls=new List<string>();var services=new ServiceCollection();
            services.AddKeyedSingleton<Func<string,CancellationToken,Task<string>>>(AccountHubClient.ServiceKey,(_,_) => (json,_)=>
            {
                using var request=JsonDocument.Parse(json);var op=request.RootElement.GetProperty("operation").GetString()!;calls.Add(op);
                return Task.FromResult(op=="audit.publish"?"{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"status\":\"accepted\"}}":"{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"apiVersion\":\"1\",\"operations\":[\"health\",\"notifications.publish\"],\"ready\":false}}");
            });
            if(notificationsPresent)services.AddKeyedSingleton<Func<string,CancellationToken,Task<string>>>("Notifications.Api.1",(_,_) => (_,_)=>Task.FromResult("{\"apiVersion\":\"1\",\"ok\":false,\"error\":{\"retryable\":true}}"));
            using var provider=services.BuildServiceProvider();var config=new Configuration{HubIntegrationEnabled=true,PublishAudit=true,NotificationMode=NotificationMode.Hub};
            var store=new PartyStore(TimeProvider.System);var owner=Guid.NewGuid();var policies=new HubPolicyService(()=>config,_=>{},()=>[new(owner,"Admin",true)],store);
            var outbox=new HubOutbox(Path.Combine(path,"events.db"));outbox.Enqueue(Guid.NewGuid(),"audit","{}",DateTimeOffset.UtcNow,TimeSpan.FromDays(1));
            using var integration=new HubIntegration(store,outbox,new(provider),()=>config,policies,NullLogger<HubIntegration>.Instance,Mock.Of<ISessionManager>());
            await integration.DispatchOnce(default);Assert.Contains("audit.publish",calls);Assert.Equal(1,outbox.Counts()["delivered"]);
        }
        finally{if(Directory.Exists(path))Directory.Delete(path,true);}
    }
    [Fact] public async Task NotificationOnlyProviderDoesNotNeedAnAuditOperationToDeliver()
    {
        SQLitePCL.Batteries_V2.Init();var path=Path.Combine(Path.GetTempPath(),"opencode","psp-independent-inbox-"+Guid.NewGuid().ToString("N"));
        try
        {
            var calls=new List<string>();var services=new ServiceCollection();
            services.AddKeyedSingleton<Func<string,CancellationToken,Task<string>>>("Notifications.Api.1",(_,_) => (json,_)=>
            {
                using var request=JsonDocument.Parse(json);var op=request.RootElement.GetProperty("operation").GetString()!;calls.Add(op);
                return Task.FromResult(op switch
                {
                    "hello"=>"{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"apiVersion\":\"1\",\"operations\":[\"health\",\"notifications.publish\"]}}",
                    "health"=>"{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"ready\":true}}",
                    "notifications.publish"=>"{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"status\":\"accepted\"}}",
                    _=>"{\"apiVersion\":\"1\",\"ok\":false,\"error\":{\"retryable\":true}}"
                });
            });
            using var provider=services.BuildServiceProvider();var config=new Configuration{HubIntegrationEnabled=true,PublishAudit=false,NotificationMode=NotificationMode.Hub};
            var store=new PartyStore(TimeProvider.System);var owner=Guid.NewGuid();var policies=new HubPolicyService(()=>config,_=>{},()=>[new(owner,"Admin",true)],store);
            var outbox=new HubOutbox(Path.Combine(path,"events.db"));outbox.Enqueue(Guid.NewGuid(),"notification","{}",DateTimeOffset.UtcNow,TimeSpan.FromMinutes(2));
            using var integration=new HubIntegration(store,outbox,new(provider),()=>config,policies,NullLogger<HubIntegration>.Instance,Mock.Of<ISessionManager>());
            await integration.DispatchOnce(default);Assert.Contains("notifications.publish",calls);Assert.DoesNotContain("audit.publish",calls);Assert.Equal(1,outbox.Counts()["delivered"]);
        }
        finally{if(Directory.Exists(path))Directory.Delete(path,true);}
    }
    [Fact] public async Task StalePublisherCannotEmitFallbackAfterAnotherClaimAcknowledgesTheEvent()
    {
        SQLitePCL.Batteries_V2.Init(); var path = Path.Combine(Path.GetTempPath(), "opencode", "psp-stale-publisher-" + Guid.NewGuid().ToString("N"));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var services = new ServiceCollection();
            services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(AccountHubClient.ServiceKey, (_, _) => async (json, _) =>
            {
                using var request = JsonDocument.Parse(json); var operation = request.RootElement.GetProperty("operation").GetString();
                if (operation == "hello") return "{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"apiVersion\":\"1\",\"operations\":[\"health\",\"notifications.publish\",\"audit.publish\"]}}";
                if (operation == "health") return "{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"ready\":true}}";
                entered.TrySetResult(); await release.Task;
                return "{\"apiVersion\":\"1\",\"ok\":false,\"error\":{\"retryable\":false}}";
            });
            using var provider = services.BuildServiceProvider(); var outbox = new HubOutbox(Path.Combine(path, "events.db"));
            var config = new Configuration { HubIntegrationEnabled = true, PublishAudit = true, NotificationMode = NotificationMode.Hub, NativeNotifications = true };
            var owner = Guid.NewGuid(); var parties = new PartyStore(TimeProvider.System);
            var policies = new HubPolicyService(() => config, _ => { }, () => [new(owner, "Admin", true)], parties);
            using var integration = new HubIntegration(parties, outbox, new(provider), () => config, policies, NullLogger<HubIntegration>.Instance, Mock.Of<ISessionManager>());
            var now = DateTimeOffset.UtcNow;
            outbox.Enqueue(Guid.NewGuid(), "notification", JsonSerializer.Serialize(new { type = "party.invite.revoked", audience = new[] { owner }, body = "Invitation revoked" }), now, TimeSpan.FromMinutes(2));
            var dispatch = integration.DispatchOnce(default);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var current = Assert.Single(outbox.Claim(now.AddSeconds(35)));
                Assert.True(outbox.Complete(current, "accepted", now.AddSeconds(36)));
            }
            finally { release.TrySetResult(); await dispatch; }
            var counts = outbox.Counts(); Assert.Single(counts); Assert.Equal(1, counts["delivered"]);
            // A stale fallback would also enqueue a new audit event; neither is allowed.
        }
        finally { release.TrySetResult(); if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
    [Theory] [InlineData("accepted")] [InlineData("duplicate")]
    public async Task PublisherUsesPlanDefinedEnvelopesAndNeverFederatesPartySecrets(string acknowledgment)
    {
        SQLitePCL.Batteries_V2.Init();var path = Path.Combine(Path.GetTempPath(), "psp-hub-events-" + Guid.NewGuid().ToString("N"));
        try
        {
            var config = new Configuration { EnableGuestInvites = true, DefaultGuestPermission = true };
            var store = new PartyStore(TimeProvider.System);var owner = Guid.NewGuid();var payloads = new List<string>();
            var services = new ServiceCollection();services.AddKeyedSingleton<Func<string, CancellationToken, Task<string>>>(AccountHubClient.ServiceKey, (_, _) => (request, _) =>
            {
                var root = JsonDocument.Parse(request).RootElement;var operation = root.GetProperty("operation").GetString();
                if (operation!.EndsWith(".publish", StringComparison.Ordinal)) payloads.Add(request);
                object data = operation switch
                {
                    "hello" => new { apiVersion = "1", hostVersion = "fixture", operations = new[] { "health", "notifications.publish", "audit.publish" } },
                    "health" => new { ready = true }, _ => new { status = acknowledgment }
                };
                return Task.FromResult(JsonSerializer.Serialize(new { apiVersion = "1", ok = true, data }));
            });
            using var provider = services.BuildServiceProvider();var outbox = new HubOutbox(Path.Combine(path, "events.db"));
            var policies = new HubPolicyService(() => config, _ => { }, () => [new(owner, "host-secret@example.invalid", true)], store);
            using var integration = new HubIntegration(store, outbox, new(provider), () => config, policies, NullLogger<HubIntegration>.Instance, Mock.Of<ISessionManager>());
            await integration.StartAsync(CancellationToken.None);
            var party = store.Create(Guid.NewGuid(), owner, "session-not-for-hub", GroupMode.Private, 4);
            var (invite, issued) = store.Issue(party, owner, true, 2, null, config);
            var cookie = store.RedeemGuest(invite, null, config);
            await integration.DispatchOnce(CancellationToken.None);
            Assert.Equal(4, payloads.Count);Assert.Equal(4, outbox.Counts()["delivered"]);
            var all = string.Join('\n', payloads);Assert.DoesNotContain(invite, all);Assert.DoesNotContain(cookie, all);
            Assert.DoesNotContain("session-not-for-hub", all);Assert.DoesNotContain("host-secret@example.invalid", all);
            Assert.Contains("Guest 1", all);Assert.Contains("syncplay.guest.joined", all);
            var auditTypes = new List<string>();
            var noticeTypes = new List<string>();
            foreach (var request in payloads)
            {
                using var document = JsonDocument.Parse(request);
                var payload = document.RootElement.GetProperty("payload");
                if (document.RootElement.GetProperty("operation").GetString() == "audit.publish")
                {
                    auditTypes.Add(payload.GetProperty("eventType").GetString()!);
                    continue;
                }
                Assert.Equal("notifications.publish", document.RootElement.GetProperty("operation").GetString());
                noticeTypes.Add(payload.GetProperty("type").GetString()!);
                foreach (var field in payload.GetProperty("metadata").EnumerateObject())
                    Assert.Equal(JsonValueKind.String, field.Value.ValueKind);
            }
            Assert.Equal(new[] { "party.guest.joined" }, noticeTypes);
            Assert.Equal(new[] { "syncplay.guest.joined", "syncplay.invite.created", "syncplay.party.created" }, auditTypes.Order());
            store.RedeemGuest(invite, cookie, config);await integration.DispatchOnce(CancellationToken.None);Assert.Equal(4, payloads.Count);
            store.Revoke(party, issued.Id);
            await integration.DispatchOnce(CancellationToken.None);
            Assert.Contains(payloads.Skip(4), request => request.Contains("\"eventType\":\"syncplay.invite.revoked\"", StringComparison.Ordinal));
            Assert.DoesNotContain(payloads.Skip(4), request => request.Contains("\"type\":\"party.invite.revoked\"", StringComparison.Ordinal));
            await integration.StopAsync(CancellationToken.None);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
    [Fact] public async Task AbsentHostFallsBackLocallyButRetainsIndependentAuditAndPartyAuthority()
    {
        SQLitePCL.Batteries_V2.Init();var path = Path.Combine(Path.GetTempPath(), "psp-hub-absent-" + Guid.NewGuid().ToString("N"));
        try
        {
            var config = new Configuration();var owner = Guid.NewGuid();var store = new PartyStore(TimeProvider.System);
            using var provider = new ServiceCollection().BuildServiceProvider();var outbox = new HubOutbox(Path.Combine(path, "events.db"));
            var policies = new HubPolicyService(() => config, _ => { }, () => [new(owner, "Admin", true)], store);
            using var integration = new HubIntegration(store, outbox, new(provider), () => config, policies, NullLogger<HubIntegration>.Instance, Mock.Of<ISessionManager>());
            await integration.StartAsync(CancellationToken.None);var party = store.Create(Guid.NewGuid(), owner, "host", GroupMode.Private, 3);
            store.NotifyDomain(party, "party.started");
            await integration.DispatchOnce(CancellationToken.None);
            Assert.Same(party, store.Require(party.Id));Assert.Equal(1, outbox.Counts()["local_fallback"]);Assert.True(outbox.Counts()["pending"] >= 1);
            await integration.StopAsync(CancellationToken.None);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
