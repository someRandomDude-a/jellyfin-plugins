using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AccountHub.Core.Data.Migrations;

[DbContext(typeof(AccountHubDbContext))]
[Migration("202611040001_InvitationProfiles")]
public sealed class InvitationProfiles : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE onboarding_invites ADD COLUMN ProfileJson TEXT NULL;
            ALTER TABLE onboarding_invites ADD COLUMN ApprovalNoticePending INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE onboarding_invites ADD COLUMN DenialReason TEXT NULL;
            ALTER TABLE onboarding_invites ADD COLUMN ArchivedAt INTEGER NULL;
            ALTER TABLE onboarding_invites ADD COLUMN ApprovalNoticeJson TEXT NULL;
            ALTER TABLE invite_secret_deliveries ADD COLUMN RecipientUserId TEXT NULL;
            ALTER TABLE invite_secret_deliveries ADD COLUMN CreatedAt INTEGER NOT NULL DEFAULT 0;
            UPDATE onboarding_invites
            SET ArchivedAt = (
                SELECT MAX(c.CompletedAtUnixMs) FROM command_results c
                WHERE c.Operation = 'invite.archive'
                  AND lower(json_extract(c.ResultJson, '$.id')) = lower(onboarding_invites.Id)
            )
            WHERE Status = 'archived';
            CREATE TABLE invite_seerr_handoffs (
                Id TEXT NOT NULL PRIMARY KEY, UserId TEXT NOT NULL, ActorId TEXT NOT NULL,
                DesiredJson TEXT NOT NULL, State TEXT NOT NULL, Error TEXT NULL,
                Attempts INTEGER NOT NULL, Due INTEGER NOT NULL);
            CREATE TABLE invite_discord_proofs (
                TokenHash TEXT NOT NULL PRIMARY KEY, InviteId TEXT NOT NULL, ClaimHash TEXT NOT NULL,
                DiscordId TEXT NULL, BoundUserId TEXT NULL, ExpiresAt INTEGER NOT NULL);
            CREATE UNIQUE INDEX IX_invite_discord_proofs_ClaimHash ON invite_discord_proofs(ClaimHash);
            """);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Forward-only migration; restore a complete backup");
    protected override void BuildTargetModel(ModelBuilder modelBuilder) => InvitationProfilesSnapshot.Configure(modelBuilder);
}
