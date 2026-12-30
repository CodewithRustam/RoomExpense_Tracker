namespace Services.Interfaces
{
    public interface IAccountService
    {
        Task<AuthTokenResponse> IssueAuthTokensAsync(
            ApplicationUser user,
            string? deviceFingerprint,
            string successMessage,
            CancellationToken ct = default);

        Task<ApiResponse<AuthTokenResponse>> RefreshTokenAsync(
            string refreshToken,
            string? deviceFingerprint,
            CancellationToken ct = default);

        Task<ApiResponse<UserProfileResponse>> GetProfileAsync(string userId, CancellationToken ct = default);

        Task<ApiResponse<AccountSummaryResponse>> GetAccountSummaryAsync(string userId, CancellationToken ct = default);

        Task<ApiResponse<UpdateProfileResponse>> UpdateProfileAsync(
            string userId,
            UpdateProfileRequest request,
            string? deviceFingerprint,
            CancellationToken ct = default);

        Task<ApiResponse> ChangePasswordAsync(
            string userId,
            ChangePasswordRequest request,
            CancellationToken ct = default);

        Task<ApiResponse> DeleteAccountAsync(
            string userId,
            DeleteAccountRequest? request,
            CancellationToken ct = default);
    }
}
