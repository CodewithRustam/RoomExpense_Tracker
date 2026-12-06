namespace Services.Management
{
    /// <summary>
    /// Single-server bounded memory cache with striped epoch guards to prevent
    /// concurrent DB reads from writing stale snapshots after an invalidation.
    /// </summary>
    public sealed class AppCacheStore : IAppCacheStore, IDisposable
    {
        private const int StripeCount = 4096;
        private readonly MemoryCache _cache;
        private readonly object[] _stripeLocks;
        private readonly long[] _epochs;

        public AppCacheStore()
        {
            _cache = new MemoryCache(new MemoryCacheOptions
            {
                SizeLimit = 20_000
            });

            _stripeLocks = new object[StripeCount];
            for (int i = 0; i < StripeCount; i++)
            {
                _stripeLocks[i] = new object();
            }

            _epochs = new long[StripeCount];
        }

        public long GetEpoch(string key)
        {
            if (string.IsNullOrEmpty(key))
                return 0;

            int stripe = GetStripeIndex(key);
            lock (_stripeLocks[stripe])
            {
                return _epochs[stripe];
            }
        }

        public bool TryGetValue<T>(string key, out T? value)
        {
            if (string.IsNullOrEmpty(key))
            {
                value = default;
                return false;
            }

            return _cache.TryGetValue(key, out value);
        }

        public void Set<T>(string key, T value, TimeSpan ttl, long? expectedEpoch = null)
        {
            if (string.IsNullOrEmpty(key) || ttl <= TimeSpan.Zero)
                return;

            int stripe = GetStripeIndex(key);
            lock (_stripeLocks[stripe])
            {
                if (expectedEpoch.HasValue && _epochs[stripe] != expectedEpoch.Value)
                    return;

                var options = new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = ttl,
                    Size = 1
                };

                _cache.Set(key, value, options);
            }
        }

        public void Invalidate(string key)
        {
            if (string.IsNullOrEmpty(key))
                return;

            int stripe = GetStripeIndex(key);
            lock (_stripeLocks[stripe])
            {
                _epochs[stripe]++;
                _cache.Remove(key);
            }
        }

        public void InvalidateRange(IEnumerable<string> keys)
        {
            if (keys == null)
                return;

            foreach (var key in keys.Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.Ordinal))
            {
                Invalidate(key);
            }
        }

        public void Dispose()
        {
            _cache.Dispose();
        }

        private static int GetStripeIndex(string key)
            => (int)((uint)StringComparer.Ordinal.GetHashCode(key) % StripeCount);
    }
}
