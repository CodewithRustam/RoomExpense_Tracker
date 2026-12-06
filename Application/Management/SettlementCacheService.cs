namespace Services.Management
{
    public class SettlementCacheService : ISettlementCacheService
    {
        private readonly IAppCacheStore _cacheStore;

        public SettlementCacheService(IAppCacheStore cacheStore)
        {
            _cacheStore = cacheStore ?? throw new ArgumentNullException(nameof(cacheStore));
        }

        public void ClearCachesAfterSettlement(int roomId, IEnumerable<string?> affectedUserIds, DateTime settlementMonth)
        {
            ExpenseCacheService.ClearRoomAndUserMonthCaches(_cacheStore, roomId, settlementMonth, affectedUserIds);
        }
    }
}
