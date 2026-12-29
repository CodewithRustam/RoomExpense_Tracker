namespace Services.Management
{
    public class SettlementNotificationService : ISettlementNotificationService
    {
        private readonly IBackgroundWorkQueue _workQueue;
        private readonly IEmailTemplateService _emailTemplateService;
        private readonly ILogger<SettlementNotificationService> _logger;

        public SettlementNotificationService(
            IBackgroundWorkQueue workQueue,
            IEmailTemplateService emailTemplateService,
            ILogger<SettlementNotificationService> logger)
        {
            _workQueue = workQueue;
            _emailTemplateService = emailTemplateService;
            _logger = logger;
        }

        public void FireAndForgetSettlementEmail(int roomId, string payerUserId, string payerName, string receiverUserId, string receiverName, decimal amount, DateTime settlementMonth)
        {
            _workQueue.Enqueue(async (sp, ct) =>
            {
                try
                {
                    var userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
                    var emailSender = sp.GetRequiredService<IEmailSender>();

                    var payerUser = await userManager.FindByIdAsync(payerUserId);
                    var receiverUser = await userManager.FindByIdAsync(receiverUserId);
                    string monthFormatted = settlementMonth.ToString("MMMM yyyy");

                    if (receiverUser != null && !string.IsNullOrWhiteSpace(receiverUser.Email))
                    {
                        var (receiverSubject, receiverBody) = await _emailTemplateService.GetSettlementEmailAsync(
                            string.IsNullOrWhiteSpace(receiverUser.DisplayName) ? "User" : receiverUser.DisplayName,
                            $"{payerName} has settled ₹{amount:F2} with you for {monthFormatted}.",
                            "Settlement Received",
                            roomId,
                            monthFormatted);

                        await emailSender.SendEmailAsync(receiverUser.Email, receiverSubject, receiverBody);
                    }

                    if (payerUser != null && !string.IsNullOrWhiteSpace(payerUser.Email))
                    {
                        var (payerSubject, payerBody) = await _emailTemplateService.GetSettlementEmailAsync(
                            string.IsNullOrWhiteSpace(payerUser.DisplayName) ? "User" : payerUser.DisplayName,
                            $"You have successfully settled ₹{amount:F2} to {receiverName} for {monthFormatted}.",
                            "Settlement Paid",
                            roomId,
                            monthFormatted);

                        await emailSender.SendEmailAsync(payerUser.Email, payerSubject, payerBody);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Background settlement email failed for RoomId: {RoomId}", roomId);
                }
            });
        }
    }
}
