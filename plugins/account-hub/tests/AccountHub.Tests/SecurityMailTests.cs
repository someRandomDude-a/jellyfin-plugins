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
        using var unsupported = new Dialogue(greeting + "250 AUTH LOGIN\r\n");
        using var lost = new Dialogue(greeting + "250 AUTH PLAIN\r\n235 accepted\r\n250 sender\r\n250 recipient\r\n354 send\r\n");
        foreach (var stream in new[] { unsupported, lost })
            await Assert.ThrowsAsync<IOException>(() => SecuritySmtp.SubmitAuthenticatedStream(stream, c, "recipient@example.invalid", "Subject", "message", default));
        Assert.DoesNotContain("AUTH", unsupported.Sent.ToString());
        Assert.Equal(2, lost.Sent.ToString().Split("DATA\r\n").Length);
        Assert.Contains("RCPT TO:<recipient@example.invalid>\r\n", lost.Sent.ToString());
        Assert.EndsWith("bWVzc2FnZQ==\r\n.\r\n", lost.Sent.ToString());
    }
}
