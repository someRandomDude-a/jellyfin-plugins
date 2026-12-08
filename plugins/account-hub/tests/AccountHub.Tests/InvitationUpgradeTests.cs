using AccountHub.Core;
using AccountHub.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.DataProtection;
using System.Data.Common;
using System.Security.Cryptography;
using Xunit;

namespace AccountHub.Tests;

public sealed class InvitationUpgradeTests
{
    [Fact]
    public async Task PublishedOnboardingSchemaUpgradesWithoutReinterpretingExistingInvitesOrClaims()
    {
        await using var fixture = new StoreFixture();
        Directory.CreateDirectory(fixture.Paths.DataDirectory);
        var options = new DbContextOptionsBuilder<AccountHubDbContext>().UseSqlite("Pooling=False;Data Source=" + fixture.Paths.Database).Options;
        var invite = Guid.NewGuid(); var claim = Guid.NewGuid(); var user = Guid.NewGuid(); var actor = Guid.NewGuid();
        var archived = Guid.NewGuid(); var unknownArchive = Guid.NewGuid(); var archiveCommand = Guid.NewGuid(); var delivery = Guid.NewGuid();
        var archiveResult = System.Text.Json.JsonSerializer.Serialize(new { id = archived, status = "archived" });
        await using (var db = new AccountHubDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync("20261024170000_InviteOnboarding");
            db.State.Add(new HubState());
            // A real published initialized Hub already has its protected command key.
            // Preserve that upgrade input rather than model established key loss as first use.
            Directory.CreateDirectory(fixture.Paths.Keys);
            var protection = DataProtectionProvider.Create(new DirectoryInfo(fixture.Paths.Keys), builder => builder.SetApplicationName("AccountHub"));
            db.Secrets.Add(new IntegrationSecret { Name = "internal.commandFingerprintKey", Ciphertext = protection.CreateProtector("AccountHub.IntegrationSecret.v1", "internal.commandFingerprintKey").Protect(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))), UpdatedAtUnixMs = 1 });
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO onboarding_invites (Id,CreatedBy,ApprovedBy,TokenHash,Status,CreatedAt,ExpiresAt,MaxUses,ReservedUses,CompletedUses,Note,PolicyJson,GroupId,DiscordUserId,CopyLink) VALUES ({invite},{actor},{actor},{new string('a', 64)},{"active"},{1L},{9999999999999L},{2},{1},{0},{"Existing invitation"},{"{}"},{(string?)null},{(string?)null},{true})");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO invite_provisioning (Id,InviteId,UserId,ClaimHash,Username,State,CreatedAt,UpdatedAt) VALUES ({claim},{invite},{user},{new string('b', 64)},{"reserved-user"},{"password_pending"},{1L},{2L})");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO invite_secret_deliveries (Id,InviteId,Destination,Ciphertext,State,ExpiresAt) VALUES ({delivery},{invite},{"123456789012345678"},{"protected-fixture-capsule"},{"sending"},{9999999999999L})");
            foreach (var id in new[] { archived, unknownArchive })
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO onboarding_invites (Id,CreatedBy,Status,CreatedAt,ExpiresAt,MaxUses,ReservedUses,CompletedUses,Note,PolicyJson,CopyLink) VALUES ({id},{actor},{"archived"},{1L},{100L},{1},{0},{0},{""},{"{}"},{true})");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO command_results (ActorUserId,Operation,CommandId,PayloadHash,ResultJson,CompletedAtUnixMs) VALUES ({actor},{"invite.archive"},{archiveCommand},{new string('c', 64)},{archiveResult},{173L})");
        }
        // Interrupt after the schema SQL but before EF records the revision.
        var interruption = new InterruptRevision();
        var interruptedOptions = new DbContextOptionsBuilder<AccountHubDbContext>(options).AddInterceptors(interruption).Options;
        await using (var db = new AccountHubDbContext(interruptedOptions))
            await Assert.ThrowsAsync<OperationCanceledException>(() => db.Database.MigrateAsync());
        Assert.True(interruption.Reached);
        await using (var db = new AccountHubDbContext(options))
            Assert.Equal("20261024170000_InviteOnboarding", (await db.Database.GetAppliedMigrationsAsync()).Last());
        // Reopening from the last committed revision must apply the entire step.
        await fixture.InitializeAsync();
        var saved = await fixture.Store.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(i => i.Id == invite, ct));
        Assert.Null(saved.ProfileJson); Assert.False(saved.ApprovalNoticePending); Assert.Null(saved.DenialReason);
        Assert.Equal("active", saved.Status); Assert.Equal(actor, saved.ApprovedBy); Assert.Equal(1, saved.ReservedUses);
        var reservation = await fixture.Store.ReadAsync((db, ct) => db.InviteProvisioning.SingleAsync(ct));
        Assert.Equal(user, reservation.UserId); Assert.Equal("password_pending", reservation.State); Assert.Equal(new string('b', 64), reservation.ClaimHash);
        var savedDelivery = await fixture.Store.ReadAsync((db, ct) => db.InviteSecretDeliveries.SingleAsync(ct));
        Assert.Equal(delivery, savedDelivery.Id); Assert.Null(savedDelivery.RecipientUserId);
        Assert.Equal("sending", savedDelivery.State); Assert.Equal("protected-fixture-capsule", savedDelivery.Ciphertext);
        Assert.Equal(0, await fixture.Store.ReadAsync((db, ct) => db.InviteSeerrHandoffs.CountAsync(ct)));
        Assert.Equal(173, await fixture.Store.ReadAsync((db, ct) => db.OnboardingInvites.Where(i => i.Id == archived).Select(i => i.ArchivedAt).SingleAsync(ct)));
        Assert.Null(await fixture.Store.ReadAsync((db, ct) => db.OnboardingInvites.Where(i => i.Id == unknownArchive).Select(i => i.ArchivedAt).SingleAsync(ct)));
        using var reopened = fixture.Reopen(); await reopened.InitializeAsync();
        Assert.Null((await reopened.ReadAsync((db, ct) => db.OnboardingInvites.SingleAsync(i => i.Id == invite, ct))).ProfileJson);
    }

    private sealed class InterruptRevision : DbCommandInterceptor
    {
        public bool Reached { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"__EFMigrationsHistory\"", StringComparison.Ordinal) &&
                command.CommandText.Contains("202611040001_InvitationProfiles", StringComparison.Ordinal))
            {
                Reached = true;
                throw new OperationCanceledException("Synthetic migration interruption");
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
