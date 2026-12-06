namespace Services.Management
{
    public sealed class RateLimitService : IRateLimitService, IDisposable
    {
        private const int DailyDeleteLimit = 2;
        private readonly MemoryCache _cache = new(new MemoryCacheOptions
        {
            SizeLimit = 50_000
        });
        private readonly object _lock = new();

        private sealed class RateLimitCounter
        {
            public int Count { get; set; }
            public DateTimeOffset ExpiresAt { get; init; }
        }

        public bool IsRateLimited(string key, int limit, TimeSpan window)
        {
            if (string.IsNullOrWhiteSpace(key) || limit <= 0 || window <= TimeSpan.Zero)
                return false;

            var now = DateTimeOffset.UtcNow;

            lock (_lock)
            {
                if (_cache.TryGetValue(key, out RateLimitCounter? entry) && entry != null && entry.ExpiresAt > now)
                {
                    if (entry.Count >= limit)
                        return true;

                    entry.Count++;
                    return false;
                }

                var expiresAt = now.Add(window);
                SetCounter(key, 1, expiresAt);
                return false;
            }
        }

        public bool ReachedDailyDeleteLimit(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return false;

            var now = DateTimeOffset.UtcNow;
            var key = GetDailyDeleteKey(userId);

            lock (_lock)
            {
                return _cache.TryGetValue(key, out RateLimitCounter? entry)
                    && entry != null
                    && entry.ExpiresAt > now
                    && entry.Count >= DailyDeleteLimit;
            }
        }

        public void IncrementDailyDeleteLimit(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return;

            var now = DateTimeOffset.UtcNow;
            var key = GetDailyDeleteKey(userId);

            lock (_lock)
            {
                if (_cache.TryGetValue(key, out RateLimitCounter? entry) && entry != null && entry.ExpiresAt > now)
                {
                    entry.Count++;
                    return;
                }

                var expiresAt = now.AddDays(1);
                SetCounter(key, 1, expiresAt);
            }
        }

        public void Reset(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;

            lock (_lock)
            {
                _cache.Remove(key);
            }
        }

        public void Dispose()
        {
            _cache.Dispose();
        }

        private void SetCounter(string key, int count, DateTimeOffset expiresAt)
        {
            var options = new MemoryCacheEntryOptions
            {
                AbsoluteExpiration = expiresAt,
                Size = 1
            };

            _cache.Set(key, new RateLimitCounter { Count = count, ExpiresAt = expiresAt }, options);
        }

        private static string GetDailyDeleteKey(string userId) => $"RateLimit_Delete_{userId}";
    }
}