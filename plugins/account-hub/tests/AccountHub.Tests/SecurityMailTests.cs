using System.Text;
using AccountHub.Core;
using AccountHub.Security;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AccountHub.Tests;

public sealed class SecurityMailTests
{
    private sealed class Lockout : ISecuritySessionVerification
    {
        internal bool? Locked = false;
        public bool? IsVerified(CallerSession caller) => false;
        public Task<bool?> IsLockedOutAsync(Guid id, CancellationToken ct) => Task.FromResult(Locked);
    }

    [Fact]
    public async Task EmailRecoveryRequiresNewMailboxLinkCurrentPolicyAndLiveUnlockedAccount()
    {
        await using var f = new DiscordIdentityTests.Fixture();
        await f.Initialize(false);
        var store = f.Hub.Store;
        var clock = f.Hub.Clock;
        var id = f.NativeUsers.User.Id;
        var users = f.Services.GetRequiredService<IUserManager>();
        var verdict = new Lockout();
        using var services = new ServiceCollection().AddSingleton(users).AddSingleton<ISecuritySessionVerification>(verdict).BuildServiceProvider();
        var host = new HubHost(services, store, new(store, clock));
        var inbox = new Inbox();
        var mail = new SecurityMail(store, inbox, f.Settings, host, users, f.Accounts, new(clock), clock);
        var config = await store.MailAsync(null, default);
        config.BaseUrl = "https://public.example/suite";
        config.Enabled = config.SignedOut = true;
        await store.SaveMailAsync(null, config, default);
        var profile = await store.MailAsync(id, default);
        profile.Verified = "verified@example.invalid";
        await store.SaveMailAsync(id, profile, default);
        async Task<string> Issue()
        {
            await mail.Send(id, true, false, default);
            return inbox.Messages.Last().Body.Split("#token=")[1];
        }
        var old = await Issue();
        config.EmailRecovery = true;
        await store.SaveMailAsync(null, config, default);
        Assert.False(await mail.MatchesRecovery(id, old, default));
        Assert.False(await mail.RequestRecovery("unknown@example.invalid", default));
        Assert.True(await mail.RequestRecovery("VERIFIED@example.invalid", default));
        Assert.Equal(profile.Verified, inbox.Messages.Last().Recipient);
        var current = inbox.Messages.Last().Body.Split("#token=")[1];
        Assert.False(await mail.RequestRecovery("verified@example.invalid", default));
        Assert.Equal(2, inbox.Messages.Count);
        Assert.True(await mail.MatchesRecovery(id, current, default));
        Assert.False(await mail.MatchesRecovery(Guid.NewGuid(), current, default));
        Assert.False(await mail.MatchesRecovery(id, old, default));
        foreach (var locked in new bool?[] { true, null })
        {
            verdict.Locked = locked;
            await Assert.ThrowsAsync<SecurityFailure>(() => mail.CompleteRecovery(current, "Synthetic-Only-Password-294!", default));
            Assert.Null((await f.Lifecycle.GetResetTokenAsync(DiscordLinkService.Hash(current)))!.UsedAt);
        }
        config.EmailRecovery = false;
        await store.SaveMailAsync(null, config, default);
        Assert.False(await mail.MatchesRecovery(id, current, default));
    }

    [Fact]
    public async Task AnonymousQueueLimitsClientMailboxAndGlobalLoadWithoutDisclosingMailboxCooldown()
    {
        await using var f = new StoreFixture();
        var queue = new EmailRecoveryRequests(f.Clock);
        for (var i = 0; i < 5; i++) Assert.True(queue.Enqueue("client", "member@example.invalid"));
        Assert.False(queue.Enqueue("client", "other@example.invalid"));
        Assert.True(queue.Enqueue("other", "MEMBER@example.invalid"));
        for (var i = 0; i < 24; i++) Assert.True(queue.Enqueue("client" + i, $"member{i}@example.invalid"));
        Assert.False(queue.Enqueue("extra", "extra@example.invalid"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await using var reader = queue.Read(timeout.Token).GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal("member@example.invalid", reader.Current.Address);
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal("member0@example.invalid", reader.Current.Address);
        f.Clock.Now = f.Clock.Now.AddMinutes(1);
        Assert.True(queue.Enqueue("client", "other@example.invalid"));
    }

    [Fact]
    public async Task AmbiguousVerifiedMailboxesHaveNoRecoveryTargetAndPendingAddressesNeverMatch()
    {
        await using var f = new StoreFixture();
        await f.InitializeAsync();
        foreach (var address in new[] { "member@example.invalid", "MEMBER@example.invalid" })
            await f.Store.SaveMailAsync(Guid.NewGuid(), new() {Version = 1, Verified = address, Pending = "other@example.invalid"}, default);
        var index = await f.Store.VerifiedMailboxesAsync(default);
        Assert.Equal(Guid.Empty, Assert.Single(index).Value);
        Assert.DoesNotContain(f.Store.MailboxKey("other@example.invalid"), index.Keys);
    }

    private sealed class Inbox : ISecuritySmtp
    {
        internal readonly List<(string? Recipient, string Body)> Messages = [];
        public Task SubmitAsync(SecurityMailRecord config, string? recipient, string subject, string body, CancellationToken ct)
        {
            Messages.Add((recipient, body));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task VerificationIsOptInSingleUseAndSupersededLinksCannotReplaceTheAddress()
    {
        await using var f = new DiscordIdentityTests.Fixture();
        await f.Initialize(false);
        var store = f.Hub.Store;
        var inbox = new Inbox();
        var clock = f.Hub.Clock;
        var id = f.NativeUsers.User.Id;
        var host = new HubHost(f.Services, store, new(store, clock));
        var mail = new SecurityMail(store, inbox, f.Settings, host, f.Services.GetRequiredService<IUserManager>(), f.Accounts, new(clock), clock);
        var config = await store.MailAsync(null, default);
        config.BaseUrl = "https://public.example/suite";
        config.Enabled = true;
        await store.SaveMailAsync(null, config, default);
        var browser = new DefaultHttpContext();
        string Token() => inbox.Messages.Last().Body.Split("#token=")[1];
        await mail.Begin(id, "first@example.invalid", true, default);
        var first = Token();
        await Assert.ThrowsAsync<SecurityFailure>(() => mail.Confirm(browser, first, default));
        config.SignedOut = true;
        await store.SaveMailAsync(null, config, default);
        await Assert.ThrowsAsync<ArgumentException>(() => mail.Confirm(browser, first, default));
        await mail.Begin(id, "original@example.invalid", false, default);
        Assert.True(await mail.Confirm(browser, Token(), default));
        await mail.Begin(id, "obsolete@example.invalid", false, default);
        var obsolete = Token();
        await mail.Begin(id, "new@example.invalid", false, default);
        var current = Token();
        await Assert.ThrowsAsync<ArgumentException>(() => mail.Confirm(browser, obsolete, default));
        Assert.Equal("original@example.invalid", (await store.MailAsync(id, default)).Verified);
        Assert.True(await mail.Confirm(browser, current, default));
        Assert.Equal("original@example.invalid", inbox.Messages.Last().Recipient);
        Assert.DoesNotContain("new@example.invalid", inbox.Messages.Last().Body);
        await Assert.ThrowsAsync<ArgumentException>(() => mail.Confirm(browser, current, default));
        clock.Now = clock.Now.AddMinutes(1);
        await mail.Begin(id, "expired@example.invalid", false, default);
        clock.Now = clock.Now.AddMinutes(31);
        await Assert.ThrowsAsync<ArgumentException>(() => mail.Confirm(browser, Token(), default));
        Assert.Equal("new@example.invalid", (await store.MailAsync(id, default)).Verified);
        await mail.Observe(id, false, default);
        await mail.Observe(id, true, default);
        await mail.Observe(id, true, default);
        Assert.Single(inbox.Messages, m => m.Recipient == "new@example.invalid" && m.Body.Contains("turned on"));
        await mail.Send(id, false, true, default);
        Assert.Contains("https://public.example/suite/TwoFactorAuth/Setup", inbox.Messages.Last().Body);
        await mail.Send(id, true, true, default);
        Assert.Equal("new@example.invalid", inbox.Messages.Last().Recipient);
        Assert.Contains("https://public.example/suite/AccountHub/reset#token=", inbox.Messages.Last().Body);
        var reset = await f.Lifecycle.GetResetTokenAsync(DiscordLinkService.Hash(Token()));
        Assert.NotNull(reset);
        Assert.Equal(id, Guid.Parse(reset.JellyfinUserId));
        Assert.InRange(reset.ExpiresAt - reset.CreatedAt, 299999, 300001);
    }
    [Fact]
    public async Task PendingChangesSurviveRestartWithoutReplacingVerifiedAddressOrLeakingCredentials()
    {
        await using var fixture = new StoreFixture();
        await fixture.InitializeAsync();
        var user = Guid.NewGuid();
        var stale = await fixture.Store.MailAsync(user, default);
        var profile = await fixture.Store.MailAsync(user, default);
        var config = await fixture.Store.MailAsync(null, default);
        Assert.False(config.Enabled || config.Rename || config.SignedOut);
        config.Password = "synthetic-password-" + Guid.NewGuid();
        await fixture.Store.SaveMailAsync(null, config, default);
        profile.Verified = "original@example.invalid";
        profile.Pending = "pending@example.invalid";
        await fixture.Store.SaveMailAsync(user, profile, default);
        await Assert.ThrowsAsync<HubException>(() => fixture.Store.SaveMailAsync(user, stale, default));
        using var reopened = fixture.Reopen();
        await reopened.InitializeAsync();
        var restored = await reopened.MailAsync(user, default);
        Assert.Equal(profile.Verified, restored.Verified);
        Assert.Equal(profile.Pending, restored.Pending);
        Assert.Null((await reopened.MailAsync(Guid.NewGuid(), default)).Verified);
        Assert.Equal(config.Password, (await reopened.MailAsync(null, default)).Password);
        var db = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(fixture.Paths.Database));
        Assert.DoesNotContain(config.Password, db);
        Assert.DoesNotContain(profile.Verified, db);
    }

    [Theory]
    [InlineData("member@example.invalid\r\nBcc:other@example.invalid")]
    [InlineData("member@example.invalid,other@example.invalid")]
    [InlineData("member@example.invalid>")]
    [InlineData("member@localhost")]
    public void RejectsUnsafeEnvelope(string value) => Assert.False(SecuritySmtp.Address(value));

    private sealed class Dialogue(string responses) : MemoryStream(Encoding.ASCII.GetBytes(responses))
    {
        public StringBuilder Sent { get; } = new();
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Sent.Append(Encoding.ASCII.GetString(buffer.Span));
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task StartTlsNeverSendsCredentialsOnDowngradeOrRejection()
    {
        foreach (var reply in new[] { "250 AUTH PLAIN\r\n", "250 STARTTLS\r\n454 unavailable\r\n" })
        {
            using var stream = new Dialogue("220 ready\r\n250-host\r\n" + reply);
            await Assert.ThrowsAsync<IOException>(() => SecuritySmtp.RequireStartTls(stream, default));
            Assert.DoesNotContain("AUTH", stream.Sent.ToString());
        }
    }

    [Fact]
    public async Task SubmissionRequiresAuthAndNeverRepeatsDataAfterAnUncertainReply()
    {
        var c = new SecurityMailRecord { Version = 1, Login = "synthetic", Sender = "sender@example.invalid" };
        const string greeting = "220 ready\r\n250-host\r\n";
        using var unsupported = new Dialogue(greeting + "250 AUTH XOAUTH2\r\n");
        using var lost = new Dialogue(greeting + "250 AUTH PLAIN\r\n235 accepted\r\n250 sender\r\n250 recipient\r\n354 send\r\n");
        foreach (var stream in new[] { unsupported, lost })
            await Assert.ThrowsAsync<IOException>(() => SecuritySmtp.SubmitAuthenticatedStream(stream, c, "recipient@example.invalid", "Subject", "message", default));
        Assert.DoesNotContain("AUTH", unsupported.Sent.ToString());
        Assert.Equal(2, lost.Sent.ToString().Split("DATA\r\n").Length);
        Assert.Contains("RCPT TO:<recipient@example.invalid>\r\n", lost.Sent.ToString());
        Assert.EndsWith("bWVzc2FnZQ==\r\n.\r\n", lost.Sent.ToString());
    }

    [Fact]
    public async Task UsesAdvertisedLoginButDoesNotRetryRejectedPlain()
    {
        var config = new SecurityMailRecord { Version = 1, Login = "user", Password = "test", Sender = "sender@example.invalid" };
        const string greeting = "220 ready\r\n250-host\r\n250 AUTH ";
        using var login = new Dialogue(greeting + "login\r\n334 VXNlcm5hbWU6\r\n334 UGFzc3dvcmQ6\r\n235 ok\r\n250 ok\r\n");
        await SecuritySmtp.SubmitAuthenticatedStream(login, config, null, "", "", default);
        Assert.Contains("AUTH LOGIN\r\ndXNlcg==\r\ndGVzdA==\r\nMAIL FROM:", login.Sent.ToString());
        using var denied = new Dialogue(greeting + "LOGIN PLAIN\r\n535 rejected\r\n");
        await Assert.ThrowsAsync<IOException>(() => SecuritySmtp.SubmitAuthenticatedStream(denied, config, null, "", "", default));
        Assert.Contains("AUTH PLAIN ", denied.Sent.ToString());
        Assert.DoesNotContain("AUTH LOGIN", denied.Sent.ToString());
    }
}
