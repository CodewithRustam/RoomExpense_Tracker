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
        long GetRoomLedgerEpoch(int roomId, string userId, DateTime targetMonth);
        bool TryGetRoomLedger(int roomId, string userId, DateTime targetMonth, out RoomExpenseResponse? response);
        void SetRoomLedger(int roomId, string userId, DateTime targetMonth, RoomExpenseResponse response, long? expectedEpoch = null);
        long GetDashboardAnalyticsEpoch(int roomId, string userId, string range, bool summaryOnly);
        bool TryGetDashboardAnalytics(int roomId, string userId, string range, bool summaryOnly, out DashboardAnalyticsResponse? response);
        void SetDashboardAnalytics(int roomId, string userId, string range, bool summaryOnly, DashboardAnalyticsResponse response, long? expectedEpoch = null);
        long GetAiInsightsEpoch(int roomId, string userId, string range);
        bool TryGetAiInsights(int roomId, string userId, string range, out AiInsightResponse? response);
        void SetAiInsights(int roomId, string userId, string range, AiInsightResponse response, long? expectedEpoch = null);
        long GetPortfolioEpoch(string userId);
        bool TryGetPortfolio(string userId, out PortfolioOverviewResponse? response);
        void SetPortfolio(string userId, PortfolioOverviewResponse response, long? expectedEpoch = null);
        long GetUserHistoryBaseEpoch(string userId, DateTime targetMonth);
        bool TryGetUserHistoryBase(string userId, DateTime targetMonth, out List<HistoryFeedItemDto>? response);
        void SetUserHistoryBase(string userId, DateTime targetMonth, List<HistoryFeedItemDto> response, long? expectedEpoch = null);
    }
}
