namespace Infrastructure.Repositories
{
    public class NotificationRepository : Repository<PushNotification>, INotificationRepository
    {
        public NotificationRepository(AppDbContext context) : base(context)
        {
        }

        public async Task<IReadOnlyList<NotificationDto>> GetLatestForUserAsync(string userId, int limit, CancellationToken ct = default)
        {
            return await _context.Notifications
                .AsNoTracking()
                .Where(n => n.UserId == userId)
                .OrderByDescending(n => n.SentAt)
                .Take(limit)
                .Select(n => new NotificationDto
                {
                    Id = n.Id,
                    Title = n.Title,
                    Body = n.Body,
                    SentAt = n.SentAt,
                    IsRead = n.IsRead
                })
                .ToListAsync(ct);
        }

        public Task<int> MarkAllReadAsync(string userId, CancellationToken ct = default)
        {
            return _context.Notifications
                .Where(n => n.UserId == userId && !n.IsRead)
                .ExecuteUpdateAsync(setters => setters.SetProperty(n => n.IsRead, true), ct);
        }

        public Task<int> ClearAllAsync(string userId, CancellationToken ct = default)
        {
            return _context.Notifications
                .Where(n => n.UserId == userId)
                .ExecuteDeleteAsync(ct);
        }
    }
}
