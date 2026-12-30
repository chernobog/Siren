namespace Siren.Core.Security;

public sealed class TokenBucketRateLimiter
{
    private readonly int capacity;
    private readonly double refillPerSecond;
    private readonly Func<DateTimeOffset> clock;
    private readonly Lock gate = new();

    private double tokens;
    private DateTimeOffset lastRefillUtc;

    public TokenBucketRateLimiter(int capacity, double refillPerSecond, Func<DateTimeOffset>? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(refillPerSecond);

        this.capacity = capacity;
        this.refillPerSecond = refillPerSecond;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        tokens = capacity;
        lastRefillUtc = this.clock();
    }

    public bool TryAcquire()
    {
        lock (gate)
        {
            var now = clock();
            var elapsedSeconds = Math.Max(0.0, (now - lastRefillUtc).TotalSeconds);
            if (elapsedSeconds > 0.0)
            {
                tokens = Math.Min(capacity, tokens + (elapsedSeconds * refillPerSecond));
                lastRefillUtc = now;
            }

            if (tokens < 1.0)
            {
                return false;
            }

            tokens -= 1.0;
            return true;
        }
    }
}
