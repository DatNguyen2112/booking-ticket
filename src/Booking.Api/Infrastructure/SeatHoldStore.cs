using StackExchange.Redis;

namespace Booking.Api.Infrastructure;

// Redis is the source of truth for "who holds this seat right now".
// SET key value NX EX ttl is atomic: of 500 concurrent callers exactly one gets the key,
// and the key disappears by itself when the TTL runs out.
public interface ISeatHoldStore
{
    Task<string?> GetOwnerAsync(Guid seatId);
    Task<bool> ReleaseAsync(Guid seatId, string userId);
}

public sealed class SeatHoldStore : ISeatHoldStore
{
    private readonly IConnectionMultiplexer _redis;

    public SeatHoldStore(IConnectionMultiplexer redis)
    {
        _redis = redis;
    }

    private const string ReleaseIfOwnerScript = @"
if redis.call('GET', KEYS[1]) == ARGV[1] then
  return redis.call('DEL', KEYS[1])
end
return 0";

    private IDatabase Db => _redis.GetDatabase();

    private static RedisKey Key(Guid seatId) => $"hold:seat:{seatId}";

    public Task<bool> TryAcquireAsync(Guid seatId, string userId, TimeSpan ttl) =>
        Db.StringSetAsync(Key(seatId), userId, ttl, When.NotExists);

    public async Task<string?> GetOwnerAsync(Guid seatId)
    {
        var v = await Db.StringGetAsync(Key(seatId));
        return v.HasValue ? v.ToString() : null;
    }

    // Only the owner can release, so a slow request can't delete someone else's newer hold.
    public async Task<bool> ReleaseAsync(Guid seatId, string userId) =>
        (long)await Db.ScriptEvaluateAsync(ReleaseIfOwnerScript, new[] { Key(seatId) }, new RedisValue[] { userId }) == 1;

    public Task FlushAllHoldsAsync()
    {
        // Test support only. Uses SCAN, never KEYS.
        var server = _redis.GetServers().First();
        var keys = server.Keys(pattern: "hold:seat:*").ToArray();
        return keys.Length == 0 ? Task.CompletedTask : Db.KeyDeleteAsync(keys);
    }
}
