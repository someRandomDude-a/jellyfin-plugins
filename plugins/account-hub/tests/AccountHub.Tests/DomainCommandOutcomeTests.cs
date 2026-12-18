using System.Text.Json;
using AccountHub.Api;
using AccountHub.Core;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AccountHub.Tests;

public sealed class DomainCommandOutcomeTests
{
    [Theory]
    [InlineData(200, "{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"applied\":true}}", "success", "completed")]
    [InlineData(403, "{\"apiVersion\":\"1\",\"ok\":false,\"error\":{\"code\":\"forbidden\"}}", "denied", "denied")]
    [InlineData(401, "{\"apiVersion\":\"1\",\"ok\":false,\"error\":{\"code\":\"unauthorized\"}}", "denied", "denied")]
    [InlineData(409, "{\"apiVersion\":\"1\",\"ok\":false,\"error\":{\"code\":\"revision_changed\"}}", "failure", "failed")]
    [InlineData(200, "{\"apiVersion\":\"1\",\"ok\":false,\"error\":{\"code\":\"invalid_request\"}}", "failure", "failed")]
    [InlineData(503, "{\"apiVersion\":\"1\",\"ok\":false,\"error\":{\"code\":\"unavailable\"}}", "failure", "uncertain")]
    [InlineData(408, "{\"apiVersion\":\"1\",\"ok\":false}", "failure", "uncertain")]
    [InlineData(429, "{\"apiVersion\":\"1\",\"ok\":false}", "failure", "uncertain")]
    [InlineData(429, "{\"apiVersion\":\"1\",\"ok\":false,\"error\":{\"code\":\"rate_limited\"}}", "failure", "failed")]
    [InlineData(409, "{\"apiVersion\":\"1\",\"ok\":false,\"error\":{\"code\":\"remediation_pending\"}}", "failure", "uncertain")]
    [InlineData(200, "{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"remediationPending\":true}}", "failure", "uncertain")]
    [InlineData(200, "{\"apiVersion\":\"2\",\"ok\":true,\"data\":{}}", "failure", "uncertain")]
    [InlineData(200, "{\"ok\":true}", "failure", "uncertain")]
    [InlineData(200, "[]", "failure", "uncertain")]
    public async Task ForwardedOutcomesAreHonestAndReplayExactResponsesWithoutResending(int status, string body, string outcome, string suffix)
    {
        await using var f = new StoreFixture(); await f.InitializeAsync(); var actor = Guid.NewGuid(); var command = Guid.NewGuid(); var forwards = 0;
        var envelope = JsonSerializer.SerializeToElement(new { httpStatus = status, body = JsonDocument.Parse(body).RootElement });
        var first = await new ExternalCommandGate(f.Store, f.Clock).ExecuteAsync(actor, "domain.command", command, 0, new { route = "policy" }, (_, _) => Task.CompletedTask,
            _ => { forwards++; return Task.FromResult(envelope); }, classify: DomainCommandResult.Classify);
        var history = await f.Store.ReadAsync((db, ct) => db.Audit.OrderBy(x => x.Sequence).Select(x => x.EventJson).ToArrayAsync(ct));
        using var last = JsonDocument.Parse(history[^1]); Assert.Equal(outcome, last.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("domain.command." + suffix, last.RootElement.GetProperty("eventType").GetString());
        using var reopened = f.Reopen(); await reopened.InitializeAsync();
        var replay = await new ExternalCommandGate(reopened, f.Clock).ExecuteAsync(actor, "domain.command", command, 0, new { route = "policy" }, (_, _) => throw new Exception("Must not reauthorize"), _ => throw new Exception("Must not resend"), classify: _ => throw new Exception("Must not reclassify old receipts"));
        Assert.Equal(first.GetRawText(), replay.GetRawText()); Assert.Equal(status, replay.GetProperty("httpStatus").GetInt32());
        Assert.Equal(envelope.GetProperty("body").GetRawText(), replay.GetProperty("body").GetRawText()); Assert.Equal(1, forwards);
        Assert.Equal(history, await reopened.ReadAsync((db, ct) => db.Audit.OrderBy(x => x.Sequence).Select(x => x.EventJson).ToArrayAsync(ct)));
        Assert.True((await reopened.VerifyAuditAsync()).Valid);
    }

    [Theory] [InlineData("null")] [InlineData("{\"httpStatus\":\"200\",\"body\":{}}")] [InlineData("{\"httpStatus\":200,\"body\":null}")]
    public void MalformedEnvelopeCannotBeClassifiedAsSuccess(string body) => Assert.Equal(ExternalCommandOutcome.Uncertain, DomainCommandResult.Classify(JsonDocument.Parse(body).RootElement));
}
