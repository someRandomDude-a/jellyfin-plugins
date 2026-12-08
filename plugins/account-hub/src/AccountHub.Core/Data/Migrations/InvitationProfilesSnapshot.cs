using Microsoft.EntityFrameworkCore;

namespace AccountHub.Core.Data.Migrations;

internal static class InvitationProfilesSnapshot
{
    internal static void Configure(ModelBuilder model)
    {
        InviteOnboardingSnapshot.Configure(model);
        model.Entity("AccountHub.Core.Data.OnboardingInvite", b =>
        {
            b.Property<string>("ProfileJson").HasColumnType("TEXT");
            b.Property<bool>("ApprovalNoticePending").HasColumnType("INTEGER");
            b.Property<string>("DenialReason").HasColumnType("TEXT");
            b.Property<long?>("ArchivedAt").HasColumnType("INTEGER");
            b.Property<string>("ApprovalNoticeJson").HasColumnType("TEXT");
        });
        model.Entity("AccountHub.Core.Data.InviteSecretDelivery", b =>
        {
            b.Property<Guid?>("RecipientUserId").HasColumnType("TEXT");
            b.Property<long>("CreatedAt").HasColumnType("INTEGER");
        });
        model.Entity("AccountHub.Core.Data.InviteSeerrHandoff", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("TEXT");
            b.Property<Guid>("UserId").HasColumnType("TEXT");
            b.Property<Guid>("ActorId").HasColumnType("TEXT");
            b.Property<string>("DesiredJson").IsRequired().HasColumnType("TEXT");
            b.Property<string>("State").IsRequired().HasColumnType("TEXT");
            b.Property<string>("Error").HasColumnType("TEXT");
            b.Property<int>("Attempts").HasColumnType("INTEGER");
            b.Property<long>("Due").HasColumnType("INTEGER");
            b.HasKey("Id"); b.ToTable("invite_seerr_handoffs");
        });
        model.Entity("AccountHub.Core.Data.InviteDiscordProof", b =>
        {
            b.Property<string>("TokenHash").IsRequired().HasColumnType("TEXT");
            b.Property<Guid>("InviteId").HasColumnType("TEXT");
            b.Property<string>("ClaimHash").IsRequired().HasColumnType("TEXT");
            b.Property<string>("DiscordId").HasColumnType("TEXT");
            b.Property<Guid?>("BoundUserId").HasColumnType("TEXT");
            b.Property<long>("ExpiresAt").HasColumnType("INTEGER");
            b.HasKey("TokenHash"); b.HasIndex("ClaimHash").IsUnique(); b.ToTable("invite_discord_proofs");
        });
    }
}
