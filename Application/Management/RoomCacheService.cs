namespace Services.Management
{
    public class RoomCacheService : IRoomCacheService
    {
        private static readonly TimeSpan RoomsCacheTtl = TimeSpan.FromHours(6);
        private readonly IAppCacheStore _cacheStore;

        public RoomCacheService(IAppCacheStore cacheStore)
        {
            _cacheStore = cacheStore ?? throw new ArgumentNullException(nameof(cacheStore));
        }

        public long GetRoomsEpoch(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return 0;

            return _cacheStore.GetEpoch(CacheHelper.GetRoomsUserKey(userId));
        }

        public bool TryGetRooms(string userId, out IEnumerable<RoomResponse>? rooms)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                rooms = null;
                return false;
            }

            if (_cacheStore.TryGetValue<IReadOnlyList<RoomResponse>>(CacheHelper.GetRoomsUserKey(userId), out var cached) && cached != null)
            {
                rooms = cached;
                return true;
            }

            rooms = null;
            return false;
        }

        public void SetRooms(string userId, IEnumerable<RoomResponse> rooms, long? expectedEpoch = null)
        {
            if (string.IsNullOrWhiteSpace(userId) || rooms == null)
                return;

            var snapshot = rooms.ToList().AsReadOnly();
            _cacheStore.Set(CacheHelper.GetRoomsUserKey(userId), (IReadOnlyList<RoomResponse>)snapshot, RoomsCacheTtl, expectedEpoch);
        }

        public void ClearRoomsCache(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return;

            _cacheStore.InvalidateRange(new[]
            {
                CacheHelper.GetRoomsUserKey(userId),
                CacheHelper.GetPortfolioKey(userId)
            });
        }

        public void ClearRoomsCache(IEnumerable<string?> userIds)
        {
            if (userIds == null)
                return;

            var keys = userIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .SelectMany(id => new[]
                {
                    CacheHelper.GetRoomsUserKey(id!),
                    CacheHelper.GetPortfolioKey(id!)
                });

            _cacheStore.InvalidateRange(keys);
        }
    }
}