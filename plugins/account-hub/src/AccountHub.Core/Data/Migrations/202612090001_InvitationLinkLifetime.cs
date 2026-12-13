using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AccountHub.Core.Data.Migrations;

[DbContext(typeof(AccountHubDbContext))]
[Migration("202612090001_InvitationLinkLifetime")]
public sealed class InvitationLinkLifetime : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<int>("UnstartedLifetimeMinutes", "onboarding_invites", "INTEGER", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Forward-only migration; restore a complete backup");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        InvitationProfilesSnapshot.Configure(modelBuilder);
        modelBuilder.Entity("AccountHub.Core.Data.OnboardingInvite").Property<int?>("UnstartedLifetimeMinutes");
    }
}
