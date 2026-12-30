namespace Services.Interfaces
{
    public interface IExpenseServices
    {
        Task<ApiResponse> AddExpenses(ExpenseViewModel expenseViewModel);
        Task<ApiResponse> UpdateExpenses(ExpenseViewModel expenseViewModel);
        Task<ApiResponse> GetRoomExpensesForApi(int roomId, string? selectedMonth, bool includeRoomInfo = true, int? page = null, int? pageSize = null, CancellationToken ct = default);
        Task<ApiResponse> GetUserExpensesForApi(string month, CancellationToken ct = default);
        Task<ApiResponse> GetMonthlyExpensesTrend(int roomId, string? month, CancellationToken ct = default);
        Task<ApiResponse> GetSettlementDetails(int roomId, int memberId, string month, CancellationToken ct = default);
        Task<IReadOnlyList<string>> GetExpenseMonthsByUserId(CancellationToken ct = default);
        Task<ApiResponse> GetUserHistoryFeedAsync(string? month = null, string type = "all", int? roomId = null, string? search = null, CancellationToken ct = default);
        Task<ApiResponse> DeleteExpense(int expenseId);
        Task<ApiResponse> GetDashboardAnalyticsAsync(int roomId, string range = "6m", bool summaryOnly = false, CancellationToken ct = default);
        Task<ApiResponse> GetPortfolioOverviewAsync(CancellationToken ct = default);
        Task<ApiResponse<ExportFileResult>> ExportRoomReportAsync(int roomId, string? month, string format, CancellationToken ct = default);
    }
}
