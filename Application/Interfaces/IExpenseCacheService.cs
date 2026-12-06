namespace Services.Interfaces
{
    public interface IExpenseCacheService
    {
        void ClearCachesOnAddOrUpdate(int roomId, DateTime date, IEnumerable<string?> affectedUserIds, DateTime? previousDate = null);
        void ClearCachesOnDelete(int roomId, DateTime date, IEnumerable<string?> affectedUserIds);
        void ClearCachesOnRoomDeleted(int roomId, IEnumerable<string?> affectedUserIds, IEnumerable<DateTime> affectedMonths);
        long GetMonthlyTrendEpoch(int roomId, DateTime targetMonth);
        bool TryGetMonthlyTrend(int roomId, DateTime targetMonth, out MonthlyExpensesTrendResponse? response);
        void SetMonthlyTrend(int roomId, DateTime targetMonth, MonthlyExpensesTrendResponse response, long? expectedEpoch = null);
        long GetUserExpensesEpoch(string userId, DateTime targetMonth);
        bool TryGetUserExpenses(string userId, DateTime targetMonth, out List<UserExpenseResponse>? response);
        void SetUserExpenses(string userId, DateTime targetMonth, List<UserExpenseResponse> response, long? expectedEpoch = null);
    }
}