namespace AccountHub.Notifications;

public sealed class IngressLimiter(TimeProvider time)
{
    private readonly object gate = new();
    private readonly Dictionary<string, (long Minute, int Count)> buckets = [];
    public bool Allow(string key, int limit)
    {
        lock (gate)
        {
            var minute = time.GetUtcNow().ToUnixTimeSeconds() / 60;
            if (buckets.Count >= 1024)
                foreach (var expired in buckets.Where(p => p.Value.Minute != minute).Select(p => p.Key).ToArray()) buckets.Remove(expired);
            if (!buckets.TryGetValue(key, out var bucket))
            {
                if (buckets.Count >= 1024) return false;
                bucket = (minute, 0);
            }
            if (bucket.Minute != minute) bucket = (minute, 0);
            buckets[key] = (minute, bucket.Count + 1);
            return bucket.Count < limit;
        }
    }
}
