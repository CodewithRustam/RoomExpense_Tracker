namespace Services.Interfaces
{
    public interface INotificationServices
    {
        Task<ApiResponse> GetNotificationsAsync(int limit = 30, CancellationToken ct = default);
        Task<ApiResponse> MarkAllReadAsync(CancellationToken ct = default);
        Task<ApiResponse> ClearAllAsync(CancellationToken ct = default);
        Task<ApiResponse> DeleteNotificationAsync(int notificationId);
        Task<ApiResponse> RegisterDeviceAsync(string deviceToken, string? platform = null);
        Task<ApiResponse> UnregisterDeviceAsync(string? deviceToken = null);
    }
}
