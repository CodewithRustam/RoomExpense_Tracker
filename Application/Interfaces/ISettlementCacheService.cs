namespace Services.Interfaces
{
    public interface ISettlementCacheService
    {
        void ClearCachesAfterSettlement(int roomId, IEnumerable<string?> affectedUserIds, DateTime settlementMonth);
    }
}
