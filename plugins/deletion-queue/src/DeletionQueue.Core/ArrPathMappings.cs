namespace DeletionQueue.Core;

// Per-provider explicit Arr path -> Jellyfin path rows. No inferred defaults,
// filesystem access, filename matching, URI decoding or host-OS case folding.
public sealed record ArrPathMapping(string ArrPath, string JellyfinPath)
{
    public int Version { get; init; } = 1;
}

public static class ArrPathMappings
{
    public static string Normalize(string path)
    {
        if (path is not { Length: > 0 and <= 4096 } || path.Any(char.IsControl))
            throw new QueueException("InvalidArrPathMapping");
        var value = path.Replace('\\', '/');
        var drive = value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] == '/';
        if (!drive && !value.StartsWith('/')) throw new QueueException("InvalidArrPathMapping");
        var suffix = value[(drive ? 3 : 1)..].TrimEnd('/');
        if (suffix.Length > 0 && suffix.Split('/').Any(p => p is "" or "." or ".." || p.Contains(':')) ||
            value.StartsWith("//", StringComparison.Ordinal))
            throw new QueueException("InvalidArrPathMapping");
        return (drive ? value[..3] : "/") + suffix;
    }

    private static bool Under(string path, string prefix) =>
        path == prefix || path.StartsWith(prefix.EndsWith('/') ? prefix : prefix + "/", StringComparison.Ordinal);

    public static void Validate(ArrPathMapping[] mappings)
    {
        if (mappings is null || mappings.Length > 32) throw new QueueException("InvalidArrPathMapping");
        var rows = mappings.Select(row => row is { Version: 1 }
            ? (Arr: Normalize(row.ArrPath), Native: Normalize(row.JellyfinPath))
            : throw new QueueException("InvalidArrPathMapping")).ToArray();
        for (var i = 0; i < rows.Length; i++)
            for (var j = i + 1; j < rows.Length; j++)
                if (Under(rows[i].Arr, rows[j].Arr) || Under(rows[j].Arr, rows[i].Arr) ||
                    Under(rows[i].Native, rows[j].Native) || Under(rows[j].Native, rows[i].Native))
                    throw new QueueException("AmbiguousArrPathMapping");
    }

    public static string ToArr(string nativePath, ArrPathMapping[] mappings) => NativeTranslator(mappings)(nativePath);

    // Validate and normalize rows once per bounded scope, not once per media file.
    public static Func<string, string> NativeTranslator(ArrPathMapping[] mappings)
    {
        Validate(mappings);
        var rows = mappings.Select(m => new { From = Normalize(m.JellyfinPath), To = Normalize(m.ArrPath) }).ToArray();
        return nativePath =>
        {
            var path = Normalize(nativePath);
            var row = rows.SingleOrDefault(m => Under(path, m.From));
            if (row is null) return path;
            var relative = path[row.From.Length..].TrimStart('/');
            return relative.Length == 0 ? row.To : row.To.TrimEnd('/') + "/" + relative;
        };
    }
}
