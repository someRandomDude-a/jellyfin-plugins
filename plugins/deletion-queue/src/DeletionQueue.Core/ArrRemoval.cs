namespace DeletionQueue.Core;

public enum ArrSource { Radarr, Sonarr }
public enum ArrScope { Movie, Series, Season }
public enum ArrEffectKind { Unmonitor, DeleteFile, DeleteRecord }

public sealed class ArrSettings
{
    public int Version { get; set; } = 1;
    public ArrConnectionSettings Radarr { get; set; } = new();
    public ArrConnectionSettings Sonarr { get; set; } = new();

    public ArrConnectionSettings Get(ArrSource source)
    {
        if (Version != 1 || Radarr is null || Sonarr is null) throw new QueueException("InvalidArrConnection");
        var settings = source switch { ArrSource.Radarr => Radarr, ArrSource.Sonarr => Sonarr, _ => throw new QueueException("InvalidArrSource") };
        ArrRemovalRules.Validate(settings);
        return settings;
    }
    public void Set(ArrSource source, ArrConnectionSettings settings)
    {
        _ = Get(source); ArrRemovalRules.Validate(settings);
        if (source == ArrSource.Radarr) Radarr = settings; else Sonarr = settings;
    }
}

public sealed class ArrConnectionSettings
{
    public int Version { get; set; } = 1;
    public long Revision { get; set; }
    public string BaseUrl { get; set; } = "";
    // Stored only inside the encrypted authenticated Queue state; never projected.
    public string ApiKey { get; set; } = "";
    public bool EffectsEnabled { get; set; }
    public ArrPathMapping[] PathMappings { get; set; } = [];
}

public sealed record ArrConnectionChange(long Revision, string? BaseUrl, string? ApiKey, bool EffectsEnabled)
{
    // Omitted by older clients: preserve rather than silently erase mappings.
    public ArrPathMapping[]? PathMappings { get; init; }
}
public sealed record ArrConnectionStatus(long Revision, string BaseUrl, bool KeyConfigured, bool EffectsEnabled)
{
    public bool ExecutionIntegrated { get; init; }
    public ArrPathMapping[] PathMappings { get; init; } = [];
}

// Produced by a trusted resolver after native media/version/file mapping, not an
// administrator-supplied service ID or a provider-ID-only HTTP request body.
public sealed record ArrRemovalTarget(ArrSource Source, ArrScope Scope, int ServiceId, int ProviderId, string Path)
{
    public int Version { get; init; } = 1;
    public int? SeasonNumber { get; init; }
    public ArrFileIdentity[] Files { get; init; } = [];
}
public sealed record ArrFileIdentity(int Id, string RelativePath, long Size);
// Obtained from a complete native-library scope scan, never HTTP request input.
public sealed record ArrNativeFile(string Path, long Size);
public sealed record ArrEffect(ArrEffectKind Kind, ArrRemovalTarget Target, int? FileId = null);

public static class ArrRemovalRules
{
    public static bool Overlaps(ArrRemovalTarget left, ArrRemovalTarget right)
    {
        Validate(left); Validate(right);
        if (left.Source != right.Source) return false;
        // One configured instance per source, and resolver provider lookup must be
        // unique. Record/path remapping must not evade an earlier uncertain scope.
        var sameRecord = left.ServiceId == right.ServiceId || left.ProviderId == right.ProviderId;
        return sameRecord && (left.Scope != ArrScope.Season || right.Scope != ArrScope.Season || left.SeasonNumber == right.SeasonNumber) ||
            left.Files.Select(f => f.Id).Intersect(right.Files.Select(f => f.Id)).Any();
    }

    public static bool ExecutionEnabled(QueueState state, VerifiedTarget target) => target.ArrTarget is { } arr &&
        target.MappingVerified && target.FilesPinned && !target.RequestOnly && target.JellyfinItemId != Guid.Empty &&
        target.Fingerprint == MediaIdentity.Fingerprint(target) &&
        state.Arr.Get(arr.Source).EffectsEnabled && !state.Policy.Suspended;

    public static void VerifyNativeFiles(ArrRemovalTarget target, IReadOnlyCollection<ArrNativeFile> nativeFiles)
    {
        Validate(target);
        if (nativeFiles is null || nativeFiles.Count is 0 or > 10000 || nativeFiles.Count != target.Files.Length ||
            nativeFiles.Any(f => f is null || f.Size < 0 || !AbsolutePath(f.Path)) ||
            nativeFiles.Select(f => f.Path).Distinct(StringComparer.Ordinal).Count() != nativeFiles.Count || !AbsolutePath(target.Path))
            throw new QueueException("ArrNativeMappingUnverified");
        var root = target.Path.Replace('\\', '/').TrimEnd('/');
        var paths = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var file in nativeFiles)
            if (!paths.TryAdd(file.Path.Replace('\\', '/'), file.Size)) throw new QueueException("ArrNativeMappingUnverified");
        foreach (var file in target.Files)
        {
            var relative = file.RelativePath.Replace('\\', '/');
            if (relative.StartsWith('/') || relative.Split('/').Any(p => p is "" or "." or ".." || p.Contains(':')) ||
                !paths.TryGetValue(root + "/" + relative, out var size) || size != file.Size)
                throw new QueueException("ArrNativeMappingUnverified");
        }
    }

    private static bool AbsolutePath(string? path) => path is { Length: > 0 and <= 4096 } && !path.Any(char.IsControl) &&
        (path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal) || path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '/' or '\\') &&
        !path.Replace('\\', '/').Split('/').Any(p => p is "." or "..");

    public static string Fingerprint(ArrRemovalTarget target)
    {
        Validate(target);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            target.Version, target.Source, target.Scope, target.ServiceId, target.ProviderId, target.Path, target.SeasonNumber,
            Files = target.Files.OrderBy(f => f.Id).ToArray()
        })));
    }
    public static void Validate(ArrRemovalTarget target)
    {
        if (target is null || target.Version != 1 || !Enum.IsDefined(target.Source) || !Enum.IsDefined(target.Scope) || target.ServiceId <= 0 || target.ProviderId <= 0 ||
            target.Path is not { Length: > 0 and <= 4096 } || target.Path.Any(char.IsControl) ||
            target.Source == ArrSource.Radarr && target.Scope != ArrScope.Movie || target.Source == ArrSource.Sonarr && target.Scope == ArrScope.Movie ||
            (target.Scope == ArrScope.Season ? target.SeasonNumber is null or < 0 : target.SeasonNumber is not null) ||
            target.Files is null || target.Files.Length > 10000 || target.Files.Any(f => f is null || f.Id <= 0 || f.Size < 0 || f.RelativePath is not { Length: > 0 and <= 4096 } || f.RelativePath.Any(char.IsControl)) ||
            target.Files.Select(f => f.Id).Distinct().Count() != target.Files.Length ||
            target.Files.Select(f => f.RelativePath.Replace('\\', '/')).Distinct(StringComparer.Ordinal).Count() != target.Files.Length)
            throw new QueueException("InvalidArrTarget");
    }

    public static void Validate(ArrConnectionSettings settings)
    {
        if (settings is null || settings.Version != 1 || settings.Revision < 0 || settings.BaseUrl is null || settings.ApiKey is null ||
            settings.BaseUrl.Length > 2048 || settings.ApiKey.Length > 512 ||
            settings.BaseUrl.Length > 0 && (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) ||
            settings.ApiKey.Any(c => c < 33 || c > 126) ||
            (settings.BaseUrl.Length == 0) != (settings.ApiKey.Length == 0) || settings.EffectsEnabled && settings.ApiKey.Length == 0)
            throw new QueueException("InvalidArrConnection");
        ArrPathMappings.Validate(settings.PathMappings);
    }

    public static ArrConnectionStatus Status(ArrConnectionSettings settings)
    {
        Validate(settings);
        return new(settings.Revision, settings.BaseUrl, settings.ApiKey.Length > 0, settings.EffectsEnabled) { PathMappings = settings.PathMappings.ToArray() };
    }

    // Used to tell whether a read used the current transport, never as part of a target or claim.
    public static bool SameTransport(ArrConnectionSettings left, ArrConnectionSettings right) =>
        left.BaseUrl == right.BaseUrl && left.ApiKey == right.ApiKey;

    public static ArrConnectionSettings Change(ArrConnectionSettings saved, ArrConnectionChange change)
    {
        Validate(saved);
        if (change is null || change.Revision != saved.Revision) throw new QueueException("RevisionChanged");
        if (!Uri.TryCreate(string.IsNullOrWhiteSpace(change.BaseUrl) ? saved.BaseUrl : change.BaseUrl.Trim(), UriKind.Absolute, out var uri))
            throw new QueueException("InvalidArrConnection");
        var url = uri.AbsoluteUri.TrimEnd('/');
        if (string.IsNullOrEmpty(change.ApiKey) && !string.Equals(saved.BaseUrl.TrimEnd('/'), url, StringComparison.Ordinal))
            throw new QueueException("ArrNewEndpointNeedsKey");
        var updated = new ArrConnectionSettings
        {
            Revision = checked(saved.Revision + 1), BaseUrl = url,
            ApiKey = string.IsNullOrEmpty(change.ApiKey) ? saved.ApiKey : change.ApiKey,
            EffectsEnabled = change.EffectsEnabled, PathMappings = (change.PathMappings ?? saved.PathMappings).ToArray()
        };
        Validate(updated);
        return updated;
    }
}
