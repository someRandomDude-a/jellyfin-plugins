using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using AccountHub.Core.Seerr;

namespace AccountHub.Groups;

public sealed class PolicyGroup
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    public string Description { get; set; } = "";
    public string PolicyJson { get; set; } = "{}";
    public string SettingsJson { get; set; } = """{"Version":1,"AllowInvitationCreation":false,"Seerr":null,"SeerrAuthorizedBy":null}""";
    public bool IsSystem { get; set; }
    public long Revision { get; set; } = 1;
}
public sealed record AccessTemplateSettings(int Version = 1, bool AllowInvitationCreation = false, SeerrDesired? Seerr = null, Guid? SeerrAuthorizedBy = null);
public sealed class TemplateUpdate
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public long GroupRevision { get; set; }
    public Guid UserId { get; set; }
    public long AssignmentRevision { get; set; }
    public Guid ActorId { get; set; }
    public bool ApplyJellyfin { get; set; }
    public bool SyncSeerr { get; set; }
    public string State { get; set; } = "pending";
    public string? Error { get; set; }
    public int Attempts { get; set; }
    public long Due { get; set; }
}
public sealed class PolicyAssignment
{
    public Guid UserId { get; set; }
    public Guid? GroupId { get; set; }
    public string OverridesJson { get; set; } = "{}";
    // Original managed values are captured only at explicit first assignment, never discovery.
    public string BaseJson { get; set; } = "{}";
    public long Revision { get; set; } = 1;
}
public sealed class PolicySnapshot
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid CommandId { get; set; }
    public string BeforeJson { get; set; } = "{}";
    public string AfterJson { get; set; } = "{}";
    public string Outcome { get; set; } = "prepared";
    public long CreatedAt { get; set; }
}
public sealed class GroupPolicyDbContext(DbContextOptions<GroupPolicyDbContext> options) : DbContext(options)
{
    public DbSet<PolicyGroup> Groups => Set<PolicyGroup>();
    public DbSet<PolicyAssignment> Assignments => Set<PolicyAssignment>();
    public DbSet<PolicySnapshot> Snapshots => Set<PolicySnapshot>();
    public DbSet<TemplateUpdate> TemplateUpdates => Set<TemplateUpdate>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<PolicyGroup>().ToTable("hub_policy_groups").HasKey(x => x.Id);
        b.Entity<PolicyGroup>().HasIndex(x => x.NameKey).IsUnique();
        b.Entity<PolicyGroup>().Property(x => x.Revision).IsConcurrencyToken();
        b.Entity<PolicyAssignment>().ToTable("hub_policy_assignments").HasKey(x => x.UserId);
        b.Entity<PolicyAssignment>().Property(x => x.Revision).IsConcurrencyToken();
        b.Entity<PolicyAssignment>().HasOne<PolicyGroup>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<PolicySnapshot>().ToTable("hub_policy_snapshots").HasKey(x => x.Id);
        b.Entity<PolicySnapshot>().HasIndex(x => new { x.UserId, x.CreatedAt });
        b.Entity<TemplateUpdate>().ToTable("hub_template_updates").HasKey(x => x.Id);
        b.Entity<TemplateUpdate>().HasIndex(x => new { x.State, x.Due });
        b.Entity<TemplateUpdate>().HasIndex(x => new { x.GroupId, x.UserId });
    }
}

[DbContext(typeof(GroupPolicyDbContext)), Migration("202612020001_AccessTemplates")]
public sealed class AccessTemplatesMigration : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql("""
        ALTER TABLE hub_policy_groups ADD COLUMN SettingsJson TEXT NOT NULL DEFAULT '{"Version":1,"AllowInvitationCreation":false,"Seerr":null,"SeerrAuthorizedBy":null}';
        CREATE TABLE hub_template_updates (Id TEXT NOT NULL PRIMARY KEY, GroupId TEXT NOT NULL, GroupRevision INTEGER NOT NULL,
          UserId TEXT NOT NULL, AssignmentRevision INTEGER NOT NULL, ActorId TEXT NOT NULL, ApplyJellyfin INTEGER NOT NULL, SyncSeerr INTEGER NOT NULL,
          State TEXT NOT NULL, Error TEXT NULL, Attempts INTEGER NOT NULL, Due INTEGER NOT NULL);
        CREATE INDEX IX_hub_template_updates_State_Due ON hub_template_updates(State, Due);
        CREATE INDEX IX_hub_template_updates_GroupId_UserId ON hub_template_updates(GroupId, UserId);
        """);
    protected override void Down(MigrationBuilder b) => throw new NotSupportedException("Restore backup instead of downgrading access templates");
}

[DbContext(typeof(GroupPolicyDbContext)), Migration("202610240001_GroupIntent")]
public sealed class GroupIntentMigration : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql("""
        CREATE TABLE hub_policy_groups (Id TEXT NOT NULL PRIMARY KEY, Name TEXT NOT NULL, NameKey TEXT NOT NULL, Description TEXT NOT NULL, PolicyJson TEXT NOT NULL, IsSystem INTEGER NOT NULL, Revision INTEGER NOT NULL);
        CREATE UNIQUE INDEX IX_hub_policy_groups_NameKey ON hub_policy_groups(NameKey);
        CREATE TABLE hub_policy_assignments (UserId TEXT NOT NULL PRIMARY KEY, GroupId TEXT NULL REFERENCES hub_policy_groups(Id) ON DELETE RESTRICT, OverridesJson TEXT NOT NULL, BaseJson TEXT NOT NULL, Revision INTEGER NOT NULL);
        CREATE INDEX IX_hub_policy_assignments_GroupId ON hub_policy_assignments(GroupId);
        CREATE TABLE hub_policy_snapshots (Id TEXT NOT NULL PRIMARY KEY, UserId TEXT NOT NULL, CommandId TEXT NOT NULL, BeforeJson TEXT NOT NULL, AfterJson TEXT NOT NULL, Outcome TEXT NOT NULL, CreatedAt INTEGER NOT NULL);
        CREATE INDEX IX_hub_policy_snapshots_UserId_CreatedAt ON hub_policy_snapshots(UserId, CreatedAt);
        """);
    protected override void Down(MigrationBuilder b) => throw new NotSupportedException("Restore backup instead of downgrading policy intent");
}
