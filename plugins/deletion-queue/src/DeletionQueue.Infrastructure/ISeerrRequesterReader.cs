using System.Text.Json;

namespace DeletionQueue.Infrastructure;

public interface ISeerrRequesterReader : IDisposable
{
    Task<JsonElement> MediaAsync(bool series, int tmdb, CancellationToken ct);
    Task<JsonElement> UserAsync(int id, CancellationToken ct);
    Task<string?> ServerIdAsync(CancellationToken ct);
    Task<JsonElement> StatusAsync(CancellationToken ct);
}
