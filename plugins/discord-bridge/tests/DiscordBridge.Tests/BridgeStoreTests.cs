using Jellyfin.Plugin.DiscordBridge;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DiscordBridge.Tests;

public sealed class BridgeStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N"));
    [Fact]
    public void EmptyOrDisabledSettingsCanRestartWithoutCredentialKeys()
    {
        var first = new BridgeStore(directory); Assert.False(first.Read().Settings.Enabled);
        first.Save(new Configuration(), 0, null, false);
        var next = new BridgeStore(directory); Assert.Equal(1, next.Read().Revision); Assert.Null(next.Read().Token);
    }

    [Fact]
    public async Task RuntimeWakesOnlyForCommittedSettingsAndCannotMissAMidSetupSave()
    {
        var store = new BridgeStore(directory);
        var (original, changed) = store.ReadForRuntime();
        Assert.False(original.Settings.Enabled);
        Assert.Throws<InvalidOperationException>(() => store.Save(new Configuration(), 1, null, false));
        Assert.True(store.Claim("1234567890"));
        Assert.False(changed.IsCompleted);

        store.Save(new Configuration { Enabled = true, GuildId = "1234567890" }, original.Revision, null, false);
        await changed.WaitAsync(TimeSpan.FromSeconds(5));
        var (enabled, next) = store.ReadForRuntime();
        Assert.True(enabled.Settings.Enabled);
        Assert.Equal(1, enabled.Revision);
        Assert.False(next.IsCompleted);

        store.Save(new Configuration(), enabled.Revision, null, false);
        await next.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(store.ReadForRuntime().Snapshot.Settings.Enabled);
    }
    [Fact]
    public void MissingDatabaseDoesNotResetSettingsOrInteractionHistoryEvenWithoutBotKeys()
    {
        var store = new BridgeStore(directory); Assert.True(store.Claim("1234567890"));
        var path = Path.Combine(directory, "discord-bridge.db"); File.Move(path, path + ".preserved");
        Assert.ThrowsAny<Exception>(() => store.Read()); Assert.False(File.Exists(path));
        Assert.Throws<InvalidDataException>(() => new BridgeStore(directory)); Assert.False(File.Exists(path));
    }
    [Fact]
    public void TokenIsEncryptedPreservedAndExplicitlyCleared()
    {
        var store = new BridgeStore(directory); const string token = "disposable-fake-bot-token-123456";
        store.Save(new Configuration(), 0, token, false);
        Assert.Equal(token, new BridgeStore(directory).Read().Token);
        Assert.DoesNotContain(token, System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "discord-bridge.db"))));
        store.Save(new Configuration(), 1, null, false); Assert.Equal(token, store.Read().Token);
        store.Save(new Configuration(), 2, null, true); Assert.Null(store.Read().Token);
        Assert.Throws<InvalidOperationException>(() => store.Save(new Configuration(), 2, null, false));
    }
    [Fact]
    public void MissingKeyDoesNotGenerateReplacementForCiphertext()
    {
        var store = new BridgeStore(directory); store.Save(new Configuration(), 0, "disposable-fake-bot-token-123456", false);
        foreach (var file in Directory.GetFiles(Path.Combine(directory, "keys"), "key-*.xml")) File.Delete(file);
        Assert.Throws<InvalidDataException>(() => new BridgeStore(directory));
        Assert.Empty(Directory.GetFiles(Path.Combine(directory, "keys"), "key-*.xml"));
    }
    [Fact]
    public void InteractionClaimsAreDurableAndNotReplayable()
    {
        Assert.True(new BridgeStore(directory).Claim("1234567890"));
        Assert.False(new BridgeStore(directory).Claim("1234567890"));
        Assert.Throws<ArgumentException>(() => new BridgeStore(directory).Claim("not-an-interaction"));
    }
    [Fact]
    public void ConfigurationAuditPrunesByAgeAndCountWithoutTouchingInteractionClaims()
    {
        var store = new BridgeStore(directory);
        Assert.True(store.Claim("1234567890"));
        var actor = Guid.NewGuid();
        using var db = new SqliteConnection("Pooling=False;Data Source=" + Path.Combine(directory, "discord-bridge.db"));
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE rows(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM rows WHERE n<10001)
            INSERT INTO configuration_audit(actor,revision,method,created)
            SELECT $actor,0,'fixture',CASE WHEN n=10001 THEN $expired ELSE $now END FROM rows;
            """;
        var now = DateTimeOffset.UtcNow;
        command.Parameters.AddWithValue("$actor", actor.ToString("D"));
        command.Parameters.AddWithValue("$now", now.ToUnixTimeSeconds());
        command.Parameters.AddWithValue("$expired", now.AddDays(-91).ToUnixTimeSeconds());
        command.ExecuteNonQuery();

        store.Save(new Configuration(), 0, null, false, actor);
        command.CommandText = "SELECT COUNT(*) FROM configuration_audit";
        Assert.Equal(10000L, command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM configuration_audit WHERE created=$expired OR id=1";
        Assert.Equal(0L, command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM configuration_audit WHERE revision=1";
        Assert.Equal(1L, command.ExecuteScalar());
        Assert.False(store.Claim("1234567890"));
    }
    [Theory]
    [InlineData("https://user:password@example.com")]
    [InlineData("https://example.com?token=secret")]
    [InlineData("http://example.com")]
    [InlineData("https://example.com/#token=secret")]
    public void PublicLinksNeedSafeHttpsBase(string url) => Assert.Throws<ArgumentException>(() => BridgeStore.Validate(new Configuration { PublicServerUrl = url }));
    [Fact]
    public void EnabledBotNeedsGuildAndAllowlistIsValidated()
    {
        Assert.Throws<ArgumentException>(() => BridgeStore.Validate(new Configuration { Enabled = true }));
        Assert.Throws<ArgumentException>(() => BridgeStore.Validate(new Configuration { AllowedChannelIds = ["0"] }));
        BridgeStore.Validate(new Configuration { Enabled = true, GuildId = "1234567890", PublicServerUrl = "https://example.com/jellyfin", AllowedChannelIds = ["9876543210"] });
    }
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
}
