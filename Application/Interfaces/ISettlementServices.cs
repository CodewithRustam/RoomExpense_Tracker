
namespace Services.Interfaces
{
    public interface ISettlementServices
    {
        Task<(bool Success, string Message)> SettleExpenseAsync(SettlementRequest settlementRequestVM);
        Task<ApiResponse<List<SettlementHistoryResponse>>> GetRoomSettlementsAsync(int roomId, string? month = null, CancellationToken ct = default);
        Task<ApiResponse> DeleteSettlementAsync(int settlementId, CancellationToken ct = default);
    }
}
