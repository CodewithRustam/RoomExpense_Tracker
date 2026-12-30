namespace Domain.Interfaces
{
    public interface ISettlementRepository : IRepository<Settlement>
    {
        Task<IReadOnlyList<Settlement>> GetMonthlySettlements(int roomId, DateTime selectedMonth, CancellationToken ct = default);

        Task<IReadOnlyList<Settlement>> GetRoomSettlementsAsync(
            int roomId,
            DateTime? monthStart = null,
            DateTime? monthEndExclusive = null,
            CancellationToken ct = default);

        Task<IReadOnlyList<MonthlySettlementDto>> GetMonthlySettlementsDetails(int roomId, DateTime? targetMonth = null);

        Task<IReadOnlyList<Settlement>> GetSettlementsForMembers(int roomId, int payerMemberId, int receiverMemberId, DateTime monthStart, DateTime monthEnd);

        Task<bool> IsMonthSettledForRoomAsync(int roomId, DateTime month, CancellationToken ct = default);

        Task<IReadOnlyList<UserSettlementActivityDto>> GetUserSettlementActivityAsync(string userId, DateTime month, CancellationToken ct = default);

        Task<IReadOnlyList<Settlement>> GetRoomsSettlementsSnapshotAsync(IReadOnlyCollection<int> roomIds, DateTime fromDate, CancellationToken ct = default);
    }
}