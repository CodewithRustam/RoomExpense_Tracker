namespace Services.Interfaces
{
    public interface IAiService
    {
        Task<ApiResponse<ParsedExpenseAiResponse>> ParseExpenseAsync(ParseExpenseAiRequest request, CancellationToken ct = default);
        Task<ApiResponse<AiInsightResponse>> GetDashboardInsightsAsync(int roomId, string range = "6m", bool forceRefresh = false, CancellationToken ct = default);
    }
}
