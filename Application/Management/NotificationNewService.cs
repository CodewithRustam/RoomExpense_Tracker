namespace Services.Management
{
    public class NotificationNewService : INotificationServices
    {
        private readonly IUnitOfWork _uow;
        private readonly INotificationRepository _notificationRepository;
        private readonly IUserDeviceRepository _userDeviceRepository;
        private readonly ICurrentUserService _currentUser;

        public NotificationNewService(
            IUnitOfWork uow,
            INotificationRepository notificationRepository,
            IUserDeviceRepository userDeviceRepository,
            ICurrentUserService currentUser)
        {
            _uow = uow;
            _notificationRepository = notificationRepository;
            _userDeviceRepository = userDeviceRepository;
            _currentUser = currentUser;
        }

        public async Task<ApiResponse> GetNotificationsAsync(int limit = 30, CancellationToken ct = default)
        {
            string? userId = _currentUser.UserId;
            if (string.IsNullOrEmpty(userId)) return ApiResponse.Fail("User not found.");

            int safeLimit = Math.Clamp(limit, 1, 100);
            var notifications = await _notificationRepository.GetLatestForUserAsync(userId, safeLimit, ct);

            var response = notifications.Select(n => new NotificationResponse
            {
                Id = n.Id,
                Title = n.Title,
                Body = n.Body,
                SentAt = n.SentAt,
                IsRead = n.IsRead
            }).ToList();

            return ApiResponse<List<NotificationResponse>>.SuccessRes(response, "Notifications fetched successfully.");
        }

        public async Task<ApiResponse> MarkAllReadAsync(CancellationToken ct = default)
        {
            string? userId = _currentUser.UserId;
            if (string.IsNullOrEmpty(userId)) return ApiResponse.Fail("User not found.");

            int updated = await _notificationRepository.MarkAllReadAsync(userId, ct);
            return ApiResponse.SuccessRes(updated == 0
                ? "All notifications are already read."
                : "Notifications marked as read.");
        }

        public async Task<ApiResponse> ClearAllAsync(CancellationToken ct = default)
        {
            string? userId = _currentUser.UserId;
            if (string.IsNullOrEmpty(userId)) return ApiResponse.Fail("User not found.");

            int deleted = await _notificationRepository.ClearAllAsync(userId, ct);
            return ApiResponse.SuccessRes(deleted == 0
                ? "No notifications to clear."
                : "All notifications cleared.");
        }

        public async Task<ApiResponse> DeleteNotificationAsync(int notificationId)
        {
            string? userId = _currentUser.UserId;

            var notification = await _notificationRepository.GetByIdAsync(notificationId);
            if (notification == null)
                return ApiResponse.Fail("Notification not found.");

            if (notification.UserId != userId)
                return ApiResponse.Fail("Unauthorized to delete this notification.");

            _notificationRepository.Delete(notification);
            await _uow.SaveAsync();

            return ApiResponse.SuccessRes("Notification deleted.");
        }

        public async Task<ApiResponse> RegisterDeviceAsync(string deviceToken, string? platform = null)
        {
            string? userId = _currentUser.UserId;
            if (string.IsNullOrEmpty(userId)) return ApiResponse.Fail("User not found.");

            if (string.IsNullOrWhiteSpace(deviceToken)) return ApiResponse.Fail("Invalid device token.");

            await _userDeviceRepository.UpsertDeviceTokenAsync(userId, deviceToken, platform);
            return ApiResponse.SuccessRes("Device registered successfully.");
        }

        public async Task<ApiResponse> UnregisterDeviceAsync(string? deviceToken = null)
        {
            string? userId = _currentUser.UserId;
            if (string.IsNullOrEmpty(userId)) return ApiResponse.Fail("User not found.");

            await _userDeviceRepository.RemoveDeviceTokenAsync(userId, deviceToken);
            return ApiResponse.SuccessRes("Device unregistered successfully.");
        }
    }
}
