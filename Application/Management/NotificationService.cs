using System.Collections.Concurrent;

namespace Services.Management
{
    public class NotificationService
    {
        private readonly ILogger<NotificationService> _logger;

        public NotificationService(ILogger<NotificationService> logger)
        {
            _logger = logger;
        }

        public async Task<(string Title, string Body, List<string> InvalidTokens)> SendExpenseNotificationAsync(
            List<string> deviceTokens,
            string? expenseName,
            decimal amount,
            string userName,
            string? roomName,
            int roomId,
            bool isUpdated = false)
        {
            var title = isUpdated ? "Expense Updated" : "New Expense Added";
            var body = $"Expense {(isUpdated ? "updated" : "added")} by {userName} — {expenseName}: ₹{amount} ({roomName}).";
            var invalidTokens = new ConcurrentBag<string>();

            if (deviceTokens != null && deviceTokens.Count > 0)
            {
                var distinctTokens = deviceTokens
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                var tasks = distinctTokens.Select(async token =>
                {
                    try
                    {
                        await FirebaseMessaging.DefaultInstance.SendAsync(new Message
                        {
                            Token = token,
                            Notification = new Notification
                            {
                                Title = title,
                                Body = body
                            },
                            Data = new Dictionary<string, string> { { "roomId", roomId.ToString() } }
                        });
                    }
                    catch (FirebaseMessagingException ex) when (
                        ex.MessagingErrorCode == MessagingErrorCode.Unregistered ||
                        ex.MessagingErrorCode == MessagingErrorCode.InvalidArgument ||
                        ex.MessagingErrorCode == MessagingErrorCode.SenderIdMismatch)
                    {
                        invalidTokens.Add(token);
                        _logger.LogInformation("Pruning dead FCM token ({Code}) for room {RoomId}", ex.MessagingErrorCode, roomId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "FCM send failed for a device token in room {RoomId}", roomId);
                    }
                });

                await Task.WhenAll(tasks);
            }

            return (title, body, invalidTokens.Distinct(StringComparer.Ordinal).ToList());
        }
    }
}
