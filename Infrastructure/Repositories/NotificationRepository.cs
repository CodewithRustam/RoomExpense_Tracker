namespace Infrastructure.Repositories
{
    public class NotificationRepository: Repository<PushNotification>, INotificationRepository 
    {
        public NotificationRepository(AppDbContext context) : base(context)
        {
        }
    }
}
