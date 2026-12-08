using System.Reflection;
using System.Text.Json;
using AccountHub.Core;
using Jellyfin.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Database.Implementations.Locking;
using MediaBrowser.Controller.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AccountHub.Tests;

public sealed class NativeManagementAuthorityTests
{
    public class Proxy : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Call = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args ?? []);
    }
    private static T Fake<T>(Func<MethodInfo, object?[], object?> call) where T : class
    { var value = DispatchProxy.Create<T, Proxy>(); ((Proxy)(object)value).Call = call; return value; }

    // Real current Jellyfin EF user model + SQLite transactions. Provider model hooks
    // and event bus are synthetic; this is not installed-native migration evidence.
    private sealed class Fixture : IDbContextFactory<JellyfinDbContext>, IAsyncDisposable
    {
        private readonly string directory = Path.Combine(Path.GetTempPath(), "opencode", "hub-native-authority-" + Guid.NewGuid().ToString("N"));
        public readonly Guid Actor = Guid.NewGuid(), Target = Guid.NewGuid(), DisabledAdministrator = Guid.NewGuid();
        public int Events;
        public NativeUserWrites Writes { get; }
        public Fixture()
        {
            Directory.CreateDirectory(directory);
            Writes = new(this, Fake<IEventManager>((method, _) =>
            {
                if (method.Name != "PublishAsync") throw new NotSupportedException(method.Name);
                Events++; return Task.CompletedTask;
            }));
        }
        public JellyfinDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<JellyfinDbContext>().UseSqlite(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "native.db"), Pooling = false }.ToString()).Options;
            return new(options, NullLogger<JellyfinDbContext>.Instance,
                Fake<IJellyfinDatabaseProvider>((_, _) => null),
                Fake<IEntityFrameworkCoreLockingBehavior>((method, args) => method.Name switch
                {
                    "OnSaveChanges" => Run((Action)args[1]!),
                    "OnSaveChangesAsync" => ((Func<Task>)args[1]!)(),
                    "Initialise" => null,
                    _ => throw new NotSupportedException(method.Name)
                }));
        }
        private static object? Run(Action action) { action(); return null; }
        public async Task InitializeAsync()
        {
            await using var db = CreateDbContext(); await db.Database.EnsureCreatedAsync();
            foreach (var (id, admin, disabled) in new[] { (Actor, true, false), (Target, false, false), (DisabledAdministrator, true, true) })
            {
                var user = new User(id.ToString("N"), "synthetic-auth", "synthetic-reset") { Id = id, InternalId = db.Users.Local.Count + 1 };
                user.AddDefaultPermissions(); user.AddDefaultPreferences();
                user.SetPermission(PermissionKind.IsAdministrator, admin); user.SetPermission(PermissionKind.IsDisabled, disabled);
                user.SetPermission(PermissionKind.EnableContentDeletion, true);
                db.Users.Add(user);
            }
            await db.SaveChangesAsync();
        }
        public async Task ChangeAsync(Guid id, PermissionKind permission, bool value)
        {
            await using var db = CreateDbContext(); var user = await db.Users.Include(u => u.Permissions).SingleAsync(u => u.Id == id);
            user.SetPermission(permission, value); await db.SaveChangesAsync();
        }
        public async Task<User> ReadAsync(Guid id)
        { await using var db = CreateDbContext(); return await db.Users.Include(u => u.Permissions).SingleAsync(u => u.Id == id); }
        public ValueTask DisposeAsync() { Directory.Delete(directory, true); return ValueTask.CompletedTask; }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task QueuedManagementRechecksActorBeforeAnyEffect(bool disabled, bool policy)
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = f.Writes.SerializeAsync(async _ => { entered.SetResult(); await release.Task; return true; }, default);
        await entered.Task;
        var write = policy ? f.Writes.ApplyManagedAsAdministratorAsync(f.Actor, f.Target, JsonSerializer.SerializeToElement(new { MaxActiveSessions = 3 }), default)
            : f.Writes.SetDisabledAsync(f.Target, f.Actor, true, default);
        try { await f.ChangeAsync(f.Actor, disabled ? PermissionKind.IsDisabled : PermissionKind.IsAdministrator, disabled); }
        finally { release.TrySetResult(); }
        await hold;
        Assert.Equal("forbidden", (await Assert.ThrowsAsync<HubException>(() => write)).Code);
        var target = await f.ReadAsync(f.Target);
        Assert.False(target.HasPermission(PermissionKind.IsDisabled)); Assert.Equal(0, target.MaxActiveSessions);
        Assert.Equal(0, f.Events);
    }
    [Fact]
    public async Task NativeRatingWritesPreserveBothScoresWithoutChangingOtherAuthority()
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        await f.Writes.ApplyManagedAsAdministratorAsync(f.Actor, f.Target, JsonSerializer.SerializeToElement(new { MaxParentalRating = 1500, MaxParentalSubRating = 3 }), default);
        var target = await f.ReadAsync(f.Target);
        Assert.Equal(1500, target.MaxParentalRatingScore); Assert.Equal(3, target.MaxParentalRatingSubScore);
        Assert.True(target.HasPermission(PermissionKind.EnableContentDeletion)); Assert.False(target.HasPermission(PermissionKind.IsAdministrator));
        await Assert.ThrowsAsync<HubException>(() => f.Writes.ApplyManagedAsAdministratorAsync(f.Actor, f.Target, JsonSerializer.SerializeToElement(new { MaxParentalRating = 17 }), default));
        target = await f.ReadAsync(f.Target); Assert.Equal(1500, target.MaxParentalRatingScore); Assert.Equal(3, target.MaxParentalRatingSubScore);
        await f.Writes.ApplyManagedAsAdministratorAsync(f.Actor, f.Target, JsonSerializer.SerializeToElement(new { MaxParentalRating = (int?)null, MaxParentalSubRating = (int?)null }), default);
        target = await f.ReadAsync(f.Target); Assert.Null(target.MaxParentalRatingScore); Assert.Null(target.MaxParentalRatingSubScore);
        Assert.Equal(2, f.Events);
    }

    [Fact]
    public async Task LastEnabledAdministratorCannotBeDisabledBySelfOrDisabledAdministrator()
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        Assert.Equal("administrator_protected", (await Assert.ThrowsAsync<HubException>(() => f.Writes.SetDisabledAsync(f.Actor, f.Actor, true, default))).Code);
        Assert.Equal("forbidden", (await Assert.ThrowsAsync<HubException>(() => f.Writes.SetDisabledAsync(f.Actor, f.DisabledAdministrator, true, default))).Code);
        Assert.False((await f.ReadAsync(f.Actor)).HasPermission(PermissionKind.IsDisabled)); Assert.Equal(0, f.Events);
    }

    [Fact]
    public async Task CompetingAdministratorsCannotDisableEachOtherAndLeaveNoEnabledAdministrator()
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        await f.ChangeAsync(f.Target, PermissionKind.IsAdministrator, true);
        async Task<string> Disable(Guid target, Guid actor)
        {
            try { await f.Writes.SetDisabledAsync(target, actor, true, default); return "applied"; }
            catch (HubException ex) { return ex.Code; }
        }
        var results = await Task.WhenAll(Disable(f.Target, f.Actor), Disable(f.Actor, f.Target));
        Assert.Single(results, value => value == "applied"); Assert.Single(results, value => value == "forbidden");
        var users = new[] { await f.ReadAsync(f.Actor), await f.ReadAsync(f.Target) };
        Assert.Single(users, user => user.HasPermission(PermissionKind.IsAdministrator) && !user.HasPermission(PermissionKind.IsDisabled));
        Assert.Equal(1, f.Events);
    }

    [Fact]
    public async Task ComprehensiveAccessEditorWritesReviewedNativePermissionsWithoutTouchingDeletionOrAuthentication()
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        var fields = AccountHub.Api.ManagedPolicy.Fields.Where(name => typeof(MediaBrowser.Model.Users.UserPolicy).GetProperty(name)!.PropertyType == typeof(bool)).ToArray();
        foreach (var enabled in new[] { true, false })
        {
            var patch = JsonSerializer.SerializeToElement(fields.ToDictionary(name => name, _ => enabled));
            await f.Writes.ApplyManagedAsAdministratorAsync(f.Actor, f.Target, patch, default);
            var target = await f.ReadAsync(f.Target);
            foreach (var field in fields) Assert.Equal(enabled, field == "EnableUserPreferenceAccess" ? target.EnableUserPreferenceAccess : target.HasPermission(Enum.Parse<PermissionKind>(field)));
            Assert.True(target.HasPermission(PermissionKind.EnableContentDeletion));
            Assert.False(target.HasPermission(PermissionKind.IsAdministrator));
            Assert.Equal("synthetic-auth", target.AuthenticationProviderId);
        }
        Assert.Equal(2, f.Events);
    }

    [Theory]
    [InlineData("IsAdministrator")]
    [InlineData("EnableContentDeletion")]
    [InlineData("IsDisabled")]
    public async Task ComprehensiveEditorRejectsMixedOutOfScopeAuthorityBeforeAnyNativeEffect(string forbiddenField)
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        var patch = JsonSerializer.SerializeToElement(new Dictionary<string, bool> { ["EnableLiveTvAccess"] = false, [forbiddenField] = true });
        Assert.Equal("rejected", (await Assert.ThrowsAsync<HubException>(() => f.Writes.ApplyManagedAsAdministratorAsync(f.Actor, f.Target, patch, default))).Code);
        Assert.Equal(0, f.Events); Assert.True((await f.ReadAsync(f.Target)).HasPermission(PermissionKind.EnableContentDeletion));
    }

    [Fact]
    public async Task ManagementPreservesUnmanagedPermissionsAndOnboardingKeepsItsSeparateBoundary()
    {
        await using var f = new Fixture(); await f.InitializeAsync();
        var patch = JsonSerializer.SerializeToElement(new { MaxActiveSessions = 3 });
        await f.Writes.ApplyManagedAsAdministratorAsync(f.Actor, f.Target, patch, default);
        var target = await f.ReadAsync(f.Target);
        Assert.Equal(3, target.MaxActiveSessions); Assert.True(target.HasPermission(PermissionKind.EnableContentDeletion));
        Assert.Equal("administrator_protected", (await Assert.ThrowsAsync<HubException>(() => f.Writes.ApplyManagedAsAdministratorAsync(f.Actor, f.Actor, patch, default))).Code);
        Assert.Equal("forbidden", (await Assert.ThrowsAsync<HubException>(() => f.Writes.ApplyManagedAsync(f.Target, patch, false, false, default))).Code);
        await f.Writes.SetDisabledAsync(f.Target, f.Actor, true, default);
        await f.Writes.ApplyManagedAsync(f.Target, patch, true, false, default);
        Assert.True((await f.ReadAsync(f.Target)).HasPermission(PermissionKind.IsDisabled));
        Assert.Equal(3, f.Events);
    }
}
