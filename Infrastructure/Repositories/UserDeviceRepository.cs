using ExpenseTrakcerHepler;

namespace Infrastructure.Repositories
{
    public class UserDeviceRepository : Repository<UserDevice>, IUserDeviceRepository
    {
        private static readonly TimeSpan LastSeenTouchInterval = TimeSpan.FromMinutes(10);

        public UserDeviceRepository(AppDbContext context) : base(context)
        {
        }

        public async Task UpsertDeviceTokenAsync(string userId, string deviceToken, string? platform = null, CancellationToken ct = default)
        {
            string trimmedToken = deviceToken.Trim();
            string normalizedPlatform = NormalizePlatform(platform);
            DateTime now = DateTimeProvider.NowIST;

            var existing = await _context.UserDevices
                .FirstOrDefaultAsync(d => d.DeviceToken == trimmedToken, ct);

            if (existing != null)
            {
                bool changed = false;
                if (!string.Equals(existing.UserId, userId, StringComparison.Ordinal))
                {
                    existing.UserId = userId;
                    changed = true;
                }
                if (!string.Equals(existing.Platform, normalizedPlatform, StringComparison.Ordinal))
                {
                    existing.Platform = normalizedPlatform;
                    changed = true;
                }
                if (changed || (now - existing.LastSeenAt) >= LastSeenTouchInterval)
                {
                    existing.LastSeenAt = now;
                    await _context.SaveChangesAsync(ct);
                }
            }
            else
            {
                await _context.UserDevices.AddAsync(new UserDevice
                {
                    UserId = userId,
                    DeviceToken = trimmedToken,
                    Platform = normalizedPlatform,
                    CreatedAt = now,
                    LastSeenAt = now
                }, ct);
                await _context.SaveChangesAsync(ct);
            }

            // Ensure no other user retains this physical device token on the legacy AspNetUsers column
            await _context.Users
                .Where(u => u.Id != userId && u.DeviceToken == trimmedToken)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeviceToken, (string?)null), ct);
        }

        public async Task RemoveDeviceTokenAsync(string userId, string? deviceToken = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return;

            if (string.IsNullOrWhiteSpace(deviceToken))
            {
                await _context.UserDevices
                    .Where(d => d.UserId == userId)
                    .ExecuteDeleteAsync(ct);

                await _context.Users
                    .Where(u => u.Id == userId && u.DeviceToken != null)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeviceToken, (string?)null), ct);
            }
            else
            {
                string trimmedToken = deviceToken.Trim();
                await _context.UserDevices
                    .Where(d => d.UserId == userId && d.DeviceToken == trimmedToken)
                    .ExecuteDeleteAsync(ct);

                await _context.Users
                    .Where(u => u.Id == userId && u.DeviceToken == trimmedToken)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeviceToken, (string?)null), ct);
            }
        }

        public async Task RemoveInvalidTokensAsync(IReadOnlyCollection<string> invalidTokens, CancellationToken ct = default)
        {
            if (invalidTokens == null || invalidTokens.Count == 0)
                return;

            var tokens = invalidTokens
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (tokens.Count == 0)
                return;

            await _context.UserDevices
                .Where(d => tokens.Contains(d.DeviceToken))
                .ExecuteDeleteAsync(ct);

            await _context.Users
                .Where(u => u.DeviceToken != null && tokens.Contains(u.DeviceToken))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeviceToken, (string?)null), ct);
        }

        public Task<bool> HasDeviceForUserAsync(string userId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return Task.FromResult(false);

            return _context.UserDevices
                .AsNoTracking()
                .AnyAsync(d => d.UserId == userId, ct);
        }

        private static string NormalizePlatform(string? platform)
        {
            if (string.IsNullOrWhiteSpace(platform))
                return "unknown";

            string normalized = platform.Trim().ToLowerInvariant();
            return normalized.Length > 32 ? normalized[..32] : normalized;
        }
    }
}
