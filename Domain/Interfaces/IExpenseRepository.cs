using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Domain.Interfaces
{
    public interface IExpenseRepository : IRepository<Expense>
    {
        Task<IReadOnlyList<ExpenseRecordDto>> GetMonthlyExpenses(int roomId, DateTime selectedMonth, CancellationToken ct = default);

        Task<IReadOnlyList<UserExpenseDto>> GetUserExpenses(string userId, DateTime month, CancellationToken ct = default);

        Task<IReadOnlyList<string>> GetUserActivityMonthsAsync(string userId, CancellationToken ct = default);

        Task<UserLifetimeStatsDto> GetUserLifetimeStatsAsync(string userId, CancellationToken ct = default);

        Task<IReadOnlyList<Expense>> GetRoomsExpensesSnapshotAsync(IReadOnlyCollection<int> roomIds, DateTime fromDate, CancellationToken ct = default);

        Task<IReadOnlyList<Expense>> GetExpensesForMembers(int roomId, int payerMemberId, int receiverMemberId, DateTime monthStart, DateTime monthEnd);

        Task<IReadOnlyList<Expense>> GetRoomExpensesInRangeAsync(int roomId, DateTime startDate, DateTime endDateExclusive, CancellationToken ct = default);

        Task<decimal> GetRoomTotalInRangeAsync(int roomId, DateTime startDate, DateTime endDateExclusive, CancellationToken ct = default);

        Task<IReadOnlyList<string>> GetExpenseMonths(int roomId, DateTime? maxDateExclusive = null, CancellationToken ct = default);

        Task<IReadOnlyList<string>> GetExpenseMonthsByUserId(string userId, CancellationToken ct = default);

        Task<DateTime?> GetLatestExpenseDateAsync(int roomId, DateTime? maxDateExclusive = null, CancellationToken ct = default);

        Task<IReadOnlyList<DateTime>> GetDistinctExpenseMonthsAsync(int roomId);

        Task<(IReadOnlyList<MemberExpensesDto> Members, IReadOnlyList<CategoryExpenseDto> Categories, IReadOnlyList<CategoryExpenseDto> TopSpends)> GetMonthlyExpensesTrendAsync(int roomId, DateTime targetMonth);

        Task<decimal> GetTotalRoomExpenses(int roomId, DateTime start, DateTime end);

        Task<bool> IsExpenseExist(Expense expense);

        Task<bool> IsExpenseExistForUser(Expense expense);
    }
}