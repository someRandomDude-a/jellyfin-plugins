using Microsoft.EntityFrameworkCore;

namespace AccountHub.Core.Data;

public sealed class OnboardingInvite
{
    // A deferred invitation has no usable token or effective expiry until its first reveal.
    public const long UnstartedExpiry = 253402300799999;
    public Guid Id { get; set; }
    public Guid CreatedBy { get; set; }
    public Guid? ApprovedBy { get; set; }
    public string? TokenHash { get; set; }
    public string Status { get; set; } = "pending_approval";
    public long CreatedAt { get; set; }
    public long ExpiresAt { get; set; }
    public int? UnstartedLifetimeMinutes { get; set; }
    public long? ArchivedAt { get; set; }
    public int MaxUses { get; set; }
    // Includes incomplete/uncertain reservations. Never release these automatically.
    public int ReservedUses { get; set; }
    public int CompletedUses { get; set; }
    public string Note { get; set; } = "";
    public string? DenialReason { get; set; }
    public string PolicyJson { get; set; } = "{}";
    public string? GroupId { get; set; }
    public string? DiscordUserId { get; set; }
    public bool CopyLink { get; set; } = true;
    public string? ProfileJson { get; set; }
    public bool ApprovalNoticePending { get; set; }
    public string? ApprovalNoticeJson { get; set; }
}

public sealed class InviteSeerrHandoff
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid ActorId { get; set; }
    public string DesiredJson { get; set; } = "";
    public string State { get; set; } = "pending";
    public string? Error { get; set; }
    public int Attempts { get; set; }
    public long Due { get; set; }
}

public sealed class InviteDiscordProof
{
    public string TokenHash { get; set; } = "";
    public Guid InviteId { get; set; }
    public string ClaimHash { get; set; } = "";
    public string? DiscordId { get; set; }
    public Guid? BoundUserId { get; set; }
    public long ExpiresAt { get; set; }
}

public sealed class InviteSecretDelivery
{
    public Guid Id { get; set; }
    public Guid InviteId { get; set; }
    public string Destination { get; set; } = "";
    public Guid? RecipientUserId { get; set; }
    public long CreatedAt { get; set; }
    public string? Ciphertext { get; set; }
    public string State { get; set; } = "queued";
    public long ExpiresAt { get; set; }
}

public sealed class InviteProvisioning
{
    public Guid Id { get; set; }
    public Guid InviteId { get; set; }
    public Guid UserId { get; set; }
    public string ClaimHash { get; set; } = "";
    public string Username { get; set; } = "";
    public string State { get; set; } = "reserved";
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
}

public static class InviteOnboardingModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<OnboardingInvite>().ToTable("onboarding_invites").HasKey(x => x.Id);
        model.Entity<OnboardingInvite>().HasIndex(x => x.TokenHash).IsUnique();
        model.Entity<InviteProvisioning>().ToTable("invite_provisioning").HasKey(x => x.Id);
        model.Entity<InviteProvisioning>().HasIndex(x => x.ClaimHash).IsUnique();
        model.Entity<InviteProvisioning>().HasIndex(x => x.UserId).IsUnique();
        model.Entity<InviteProvisioning>().HasIndex(x => x.InviteId);
        model.Entity<InviteSecretDelivery>().ToTable("invite_secret_deliveries").HasKey(x => x.Id);
        model.Entity<InviteSeerrHandoff>().ToTable("invite_seerr_handoffs").HasKey(x => x.Id);
        model.Entity<InviteDiscordProof>().ToTable("invite_discord_proofs").HasKey(x => x.TokenHash);
        model.Entity<InviteDiscordProof>().HasIndex(x => x.ClaimHash).IsUnique();
    }
}
