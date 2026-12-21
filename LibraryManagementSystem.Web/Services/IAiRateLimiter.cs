namespace LibraryManagementSystem.Web.Services;

public interface IAiRateLimiter
{
    (bool Allowed, int Remaining) TryConsume(string userId, int maxRequestsPerMinute);
}

public sealed class SlidingWindowAiRateLimiter : IAiRateLimiter
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Queue<DateTimeOffset>> _buckets = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public SlidingWindowAiRateLimiter(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public (bool Allowed, int Remaining) TryConsume(string userId, int maxRequestsPerMinute)
    {
        if (maxRequestsPerMinute <= 0 || string.IsNullOrWhiteSpace(userId))
        {
            return (false, 0);
        }

        var now = _timeProvider.GetUtcNow();
        var cutoff = now - Window;

        lock (_gate)
        {
            if (!_buckets.TryGetValue(userId, out var timestamps))
            {
                timestamps = new Queue<DateTimeOffset>();
                _buckets[userId] = timestamps;
            }

            while (timestamps.Count > 0 && timestamps.Peek() <= cutoff)
            {
                timestamps.Dequeue();
            }

            if (timestamps.Count >= maxRequestsPerMinute)
            {
                return (false, 0);
            }

            timestamps.Enqueue(now);
            var remaining = Math.Max(0, maxRequestsPerMinute - timestamps.Count);
            return (true, remaining);
        }
    }
}
