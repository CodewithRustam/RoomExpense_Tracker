namespace Domain.Interfaces
{
    public interface IRefreshTokenRepository : IRepository<UserRefreshToken>
    {
        Task<UserRefreshToken?> GetTrackedActiveByHashAsync(string tokenHash, CancellationToken ct = default);
        Task RevokeAllActiveForUserAsync(string userId, DateTime revokedAt, CancellationToken ct = default);
    }
}
