namespace ExpenseTrakcerHepler
{
    public static class CacheHelper
    {
        public static string GetRoomsUserKey(string? userId) => $"RoomsForUser_{userId}";
        public static string GetUserExpensesKey(string? userId, DateTime targetMonth) => $"UserExpenses_{userId}_{targetMonth:yyyyMM}";
        public static string GetMonthlyExpenseTrendKey(int roomId, DateTime targetMonth) => $"MonthlyExpensesTrend_Room_{roomId}_{targetMonth:yyyyMM}";
        public static string GetRoomLedgerKey(int roomId, string? userId, DateTime targetMonth) => $"RoomLedger_Room_{roomId}_User_{userId}_{targetMonth:yyyyMM}";
        public static string GetDashboardAnalyticsKey(int roomId, string? userId, string range, bool summaryOnly) => $"DashboardAnalytics_Room_{roomId}_User_{userId}_{range}_{summaryOnly}";
        public static string GetAiInsightsKey(int roomId, string? userId, string range) => $"AiInsights_Room_{roomId}_User_{userId}_{range}";
        public static string GetPortfolioKey(string? userId) => $"PortfolioOverview_{userId}";
        public static string GetUserHistoryBaseKey(string? userId, DateTime targetMonth) => $"UserHistoryFeedBase_{userId}_{targetMonth:yyyyMM}";
    }
}
