namespace Services.Interfaces
{
    public interface IAppCacheStore
    {
        long GetEpoch(string key);
        bool TryGetValue<T>(string key, out T? value);
        void Set<T>(string key, T value, TimeSpan ttl, long? expectedEpoch = null);
        void Invalidate(string key);
        void InvalidateRange(IEnumerable<string> keys);
    }
}
