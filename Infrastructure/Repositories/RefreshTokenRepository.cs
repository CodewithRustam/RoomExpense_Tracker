namespace Infrastructure.Repositories
{
    public class RefreshTokenRepository : Repository<UserRefreshToken>, IRefreshTokenRepository
    {
        public RefreshTokenRepository(AppDbContext context) : base(context)
        {
        }

        public async Task<UserRefreshToken?> GetTrackedActiveByHashAsync(string tokenHash, CancellationToken ct = default)
        {
            return await _context.RefreshTokens
                .Include(rt => rt.User)
                .FirstOrDefaultAsync(rt => rt.TokenHash == tokenHash && rt.RevokedAt == null, ct);
        }

        public async Task RevokeAllActiveForUserAsync(string userId, DateTime revokedAt, CancellationToken ct = default)
        {
            await _context.RefreshTokens
                .Where(rt => rt.UserId == userId && rt.RevokedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(rt => rt.RevokedAt, revokedAt), ct);
        }
    }
}
