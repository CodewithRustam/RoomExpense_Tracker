namespace Domain.Interfaces
{
    public interface INotificationRepository : IRepository<PushNotification>
    {
        Task<IReadOnlyList<NotificationDto>> GetLatestForUserAsync(string userId, int limit, CancellationToken ct = default);
        Task<int> MarkAllReadAsync(string userId, CancellationToken ct = default);
        Task<int> ClearAllAsync(string userId, CancellationToken ct = default);
    }
}
