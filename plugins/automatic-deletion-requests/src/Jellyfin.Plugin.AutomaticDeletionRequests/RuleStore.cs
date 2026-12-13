using System.Text.Json;
using DeletionQueue.Core;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.AutomaticDeletionRequests;

public sealed class RuleState
{
    public int SchemaVersion { get; set; }
    public Configuration Configuration { get; set; } = new(0, false, Guid.Empty, Guid.Empty, 24, []);
    // Compatibility evidence from published standalone writers. New receipts
    // are the Queue's committed proposals/origins, not a second write here.
    public Dictionary<string, HashSet<Guid>> Submitted { get; set; } = [];
    public DateTimeOffset? LastRun { get; set; }
}
public sealed class RuleStore(IApplicationPaths paths)
{
    internal const int CurrentSchemaVersion = 2;
    private const int MaximumBytes = 2_000_000;
    private static readonly JsonSerializerOptions Json = new(){PropertyNameCaseInsensitive=true};
    private readonly object gate = new();
    private readonly string file = Path.Combine(paths.DataPath, "automatic-deletion-requests", "rules.json");
    public T Read<T>(Func<RuleState, T> read) { lock (gate) return read(Load()); }

    // A failed optional rules read inside a Queue transaction is an unavailable
    // rule check, not an integrity failure of the Queue's own store.
    internal T ReadForQueue<T>(Func<RuleState, T> read)
    {
        try { return Read(read); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            throw new QueueException("AutomaticRuleVerificationRequired");
        }
    }
    public T Write<T>(Func<RuleState, T> change)
    {
        lock (gate) {
            AutomationOwnership.RequireSingleOwner();
            var state = Load(); var result = change(state); Validate(state);
            Save(state);
            return result;
        }
    }
    private void Save(RuleState state)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state);
        if (bytes.Length > MaximumBytes) throw new InvalidOperationException("Rule storage capacity reached");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        MarkInstalled(); // A crash or missing state must not silently reset submission receipts.
        var pending = file + ".pending";
        using (var output = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) {
            output.Write(bytes); output.Flush(true);
        }
        File.Move(pending, file, true);
    }
    private RuleState Load()
    {
        if (!File.Exists(file)) {
            if (File.Exists(file + ".installed") || File.Exists(file + ".pending")) throw new InvalidOperationException("Rule storage unavailable");
            return new() { SchemaVersion = CurrentSchemaVersion };
        }
        RuleState state;
        using (var stream = File.OpenRead(file))
        {
            if (stream.Length > MaximumBytes) throw new InvalidOperationException("Rule storage unavailable");
            state = JsonSerializer.Deserialize<RuleState>(stream, Json) ?? throw new InvalidOperationException("Rule storage unavailable");
        }
        // Keep the published enablement choice. The runner still verifies current
        // administrator authority, library scope and request eligibility.
        while (state.SchemaVersion is 0 or 1)
        {
            if (state.Configuration?.Rules?.Any(rule => rule?.TargetScope is not null) == true)
                throw new InvalidOperationException("Explicit rule targets require a newer rule schema");
            ValidateContents(state);
            if (AutomationOwnership.LegacyRuntimeLoaded) return state;
            state.SchemaVersion++;
            Save(state);
        }
        Validate(state);
        if (!File.Exists(file + ".installed") && !AutomationOwnership.LegacyRuntimeLoaded) MarkInstalled();
        return state;
    }
    private void MarkInstalled()
    {
        if (File.Exists(file + ".installed")) return;
        using var marker = new FileStream(file + ".installed", FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        marker.WriteByte(1); marker.Flush(true);
    }
    private static void Validate(RuleState state)
    {
        if (state.SchemaVersion != CurrentSchemaVersion) throw new InvalidOperationException("Unsupported rule storage schema; use a compatible plugin or restore the original stopped storage set");
        ValidateContents(state);
    }
    private static void ValidateContents(RuleState state)
    {
        RuleEngine.Validate(state.Configuration);
        if (state.Submitted is null || state.Submitted.Count > 1000 || state.Submitted.Any(pair =>
                pair.Key is not { Length: > 0 and <= 100 } || !pair.Key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
                pair.Value is null || pair.Value.Contains(Guid.Empty)))
            throw new InvalidOperationException("Invalid rule submission history");
    }
}
