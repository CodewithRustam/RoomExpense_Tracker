namespace Services.Management
{
    public class ExpenseNotificationService : IExpenseNotificationService
    {
        private readonly IBackgroundWorkQueue _workQueue;
        private readonly ILogger<ExpenseNotificationService> _logger;

        public ExpenseNotificationService(IBackgroundWorkQueue workQueue, ILogger<ExpenseNotificationService> logger)
        {
            _workQueue = workQueue;
            _logger = logger;
        }

        public void FireAndForgetExpenseNotification(Expense expense, string userId, string userName, bool isUpdate = false)
        {
            int expenseId = expense.ExpenseId;
            int roomId = expense.RoomId;
            string? item = expense.Item;
            decimal amount = expense.Amount;

            _workQueue.Enqueue(async (sp, ct) =>
            {
                try
                {
                    if (!Convert.ToBoolean(Environment.GetEnvironmentVariable("EnableNotifications") ?? "false")) return;

                    var notifService = sp.GetRequiredService<NotificationService>();
                    var memberRepo = sp.GetRequiredService<IMemberRepository>();
                    var roomRepo = sp.GetRequiredService<IRoomRepository>();
                    var uow = sp.GetRequiredService<IUnitOfWork>();

                    var tokens = await memberRepo.GetDeviceTokensAsync(roomId, userId);
                    if (tokens == null || !tokens.Any()) return;

                    var roomName = await roomRepo.GetRoomNameAsync(roomId, ct);

                    var result = await notifService.SendExpenseNotificationAsync(
                        tokens.Select(t => t!).ToList(), item, amount, userName, roomName, roomId, isUpdate);

                    var members = await memberRepo.GetAllAsync(m => m.RoomId == roomId && m.ApplicationUserId != userId);
                    if (members == null || !members.Any()) return;

                    var notifications = members.Select(m => new PushNotification
                    {
                        UserId = m.ApplicationUserId!,
                        Title = result.Title,
                        Body = result.Body,
                        SentAt = DateTimeProvider.NowIST,
                        IsRead = false
                    }).ToList();

                    await uow.Repository<PushNotification>().AddRangeAsync(notifications);
                    await uow.SaveAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Background notification failed for expense {Id}", expenseId);
                }
            });
        }
    }
}
