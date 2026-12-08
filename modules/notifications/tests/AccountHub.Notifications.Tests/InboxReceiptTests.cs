using System.Text.Json;
using AccountHub.Api;
using Xunit;

namespace AccountHub.Notifications.Tests;

public sealed class InboxReceiptTests
{
    private static async Task<NotificationInboxReceipt> Receipt(Fixture fixture, NotificationEvent entry, Guid? user = null, string? source = null, Guid? rowId = null)
    {
        var query = new NotificationReceiptQuery(1, source ?? entry.Source, entry.EventId, user ?? fixture.Host.Alice) { ActiveInboxRowId = rowId };
        var json = await fixture.Service.InboxReceiptAsync(Contract.Serialize(query), default);
        return JsonSerializer.Deserialize<NotificationInboxReceipt>(json, Contract.Json)!;
    }

    [Fact]
    public async Task ActiveReceiptBindsTheExactRowAndRejectsDismissedRowsWithoutChangingHistoricalReceipts()
    {
        var f = new Fixture(); var entry = f.Event();
        var rowId = Assert.Single((await f.Publish(entry)).NotificationIds);
        Assert.Equal("created", (await Receipt(f, entry, rowId: rowId)).Status);
        Assert.Equal("unavailable", (await Receipt(f, entry, rowId: Guid.NewGuid())).Status);
        Assert.Equal("unavailable", (await Receipt(f, entry, f.Host.Bob, rowId: rowId)).Status);
        Assert.True(f.Store.Mark(f.Host.Alice, rowId, dismiss: true));
        Assert.Equal("unavailable", (await Receipt(f, entry, rowId: rowId)).Status);
        Assert.Equal("created", (await Receipt(f, entry)).Status);
    }

    [Fact]
    public async Task ExactInboxReceiptSurvivesRestartAndReadStateDoesNotPublishAnotherEvent()
    {
        var f = new Fixture(); var entry = f.Event();
        var rowId = Assert.Single((await f.Publish(entry)).NotificationIds);
        var initial = await Receipt(f, entry);
        Assert.Equal("created", initial.Status); Assert.NotNull(initial.InboxCreatedAt); Assert.Null(initial.SeenAt);
        f.Clock.Now = f.Clock.Now.AddMinutes(2); Assert.True(f.Store.Mark(f.Host.Alice, rowId, false));
        var restarted = new NotificationService(new(f.Options, f.Protection, f.Clock), f.Host, f.Options);
        var read = JsonSerializer.Deserialize<NotificationInboxReceipt>(await restarted.InboxReceiptAsync(Contract.Serialize(new NotificationReceiptQuery(1, entry.Source, entry.EventId, f.Host.Alice)), default), Contract.Json)!;
        Assert.Equal(initial.InboxCreatedAt, read.InboxCreatedAt); Assert.Equal(f.Clock.Now, read.SeenAt);
        Assert.Single(f.Store.Inbox(f.Host.Alice, 0, 100, entry.Source, false));
        Assert.Null((await Receipt(f, entry, f.Host.Bob)).InboxCreatedAt);
        Assert.Null((await Receipt(f, entry, source: "private-syncplay")).SeenAt);
        var projection = Contract.Serialize(read);
        Assert.DoesNotContain(entry.Title, projection); Assert.DoesNotContain(f.Host.Alice.ToString(), projection);
    }

    [Fact]
    public async Task SuppressionAndLogicalKeyDeduplicationAreNotAnotherCreatedInbox()
    {
        var f = new Fixture(); var entry = f.Event() with { DedupeKey = "one-logical-notice" };
        f.Store.Preferences(f.Host.Alice, [new(entry.Source, "*", "in-app", false)]);
        Assert.Empty((await f.Publish(entry)).NotificationIds);
        Assert.Equal("unavailable", (await Receipt(f, entry)).Status);
        f.Store.Preferences(f.Host.Alice, []);
        await f.Service.RestoreBlockedAsync(f.Host.Alice, default);
        Assert.Equal("created", (await Receipt(f, entry)).Status);
        var duplicate = entry with { EventId = Guid.NewGuid() };
        Assert.Equal("duplicate", (await f.Publish(duplicate)).Status);
        Assert.Equal("unavailable", (await Receipt(f, duplicate)).Status);
        Assert.Single(f.Store.Inbox(f.Host.Alice, 0, 100, null, false));
    }

    [Fact]
    public async Task OverwrittenUpsertOrRevokedNativeAccessCannotSupplyAReceipt()
    {
        var f = new Fixture(); var entry = f.Event() with { DedupeKey = "mutable-row" };
        await f.Service.PublishAsync(entry, Fixture.Hash(entry), default, upsert: true);
        var update = entry with { EventId = Guid.NewGuid(), OccurredAt = f.Clock.Now.AddSeconds(1) };
        await f.Service.PublishAsync(update, Fixture.Hash(update), default, upsert: true);
        Assert.Equal("unavailable", (await Receipt(f, entry)).Status);
        Assert.Equal("created", (await Receipt(f, update)).Status);
        f.Host.Deleted.Add(f.Host.Alice);
        Assert.Equal("unavailable", (await Receipt(f, update)).Status);
        f.Host.Deleted.Clear();
        var restricted = f.Event() with { Source = "notifications", Type = "library.movie.added", Metadata = new() { ["libraryCategories"] = "requested" } };
        f.Store.SetPreference(f.Host.Alice, new("notifications", "category.library.requested", "in-app", true));
        await f.Publish(restricted); f.Host.LibraryDenied.Add(f.Host.Alice);
        Assert.Equal("unavailable", (await Receipt(f, restricted)).Status);
    }

    [Fact]
    public async Task UnknownVersionsAndBrowserProducerEnvelopesCannotUseInternalReceipts()
    {
        var f = new Fixture(); var entry = f.Event(); await f.Publish(entry);
        foreach (var query in new[] { new NotificationReceiptQuery(2, entry.Source, entry.EventId, f.Host.Alice),
            new(1, entry.Source, Guid.Empty, f.Host.Alice), new(1, entry.Source, entry.EventId, Guid.Empty) })
            await Assert.ThrowsAsync<NotificationException>(() => f.Service.InboxReceiptAsync(Contract.Serialize(query), default));
        Fixture.Ok(await f.Dispatch("notifications.receipt", new NotificationReceiptQuery(1, entry.Source, entry.EventId, f.Host.Alice), new(entry.Source, ["notifications:write"])), false);
    }

    [Fact]
    public async Task AdministratorDemotionRevokesOldReceiptAccessWithoutChangingItsInboxRow()
    {
        var f = new Fixture(); var entry = f.Event(admin: true); await f.Publish(entry);
        Assert.Equal("created", (await Receipt(f, entry, f.Host.Bob)).Status);
        f.Host.Admins.Remove(f.Host.Bob);
        var receipt = await Receipt(f, entry, f.Host.Bob);
        Assert.Equal("unavailable", receipt.Status); Assert.Null(receipt.InboxCreatedAt); Assert.Null(receipt.SeenAt);
        Assert.Single(f.Store.Inbox(f.Host.Bob, 0, 100, null, false));
    }
}
