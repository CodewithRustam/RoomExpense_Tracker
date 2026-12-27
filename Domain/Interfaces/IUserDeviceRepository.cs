namespace Domain.Interfaces
{
    public interface IUserDeviceRepository : IRepository<UserDevice>
    {
        Task UpsertDeviceTokenAsync(string userId, string deviceToken, string? platform = null, CancellationToken ct = default);
        Task RemoveDeviceTokenAsync(string userId, string? deviceToken = null, CancellationToken ct = default);
        Task RemoveInvalidTokensAsync(IReadOnlyCollection<string> invalidTokens, CancellationToken ct = default);
        Task<bool> HasDeviceForUserAsync(string userId, CancellationToken ct = default);
    }
}
