namespace Services.ViewModels.ApiViewModels
{
    public class UserProfileResponse
    {
        public string Id { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string? PhoneNumber { get; set; }
        public bool EmailConfirmed { get; set; }
        public bool HasDeviceToken { get; set; }
        public DateTime? UpdatedDate { get; set; }
    }

    public class UpdateProfileRequest
    {
        [Required(ErrorMessage = "Username is required.")]
        [StringLength(50, MinimumLength = 2, ErrorMessage = "Username must be between 2 and 50 characters.")]
        public string UserName { get; set; } = string.Empty;

        [RegularExpression(@"^(\d{10})?$", ErrorMessage = "Mobile number must be exactly 10 digits.")]
        [StringLength(10, ErrorMessage = "Mobile number cannot exceed 10 digits.")]
        public string? PhoneNumber { get; set; }
    }

    public class UpdateProfileResponse
    {
        public UserProfileResponse Profile { get; set; } = null!;
        public string? Token { get; set; }
        public bool Encrypted { get; set; }
    }

    public class ChangePasswordRequest
    {
        [Required(ErrorMessage = "Current password is required.")]
        public string CurrentPassword { get; set; } = string.Empty;

        [Required(ErrorMessage = "New password is required.")]
        [StringLength(20, ErrorMessage = "Password must be between 6 and 20 characters.", MinimumLength = 6)]
        public string NewPassword { get; set; } = string.Empty;

        [Required(ErrorMessage = "Confirm password is required.")]
        [Compare(nameof(NewPassword), ErrorMessage = "Passwords do not match.")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    public class DeleteAccountRequest
    {
        public string? Password { get; set; }
    }

    public class RefreshTokenRequest
    {
        [Required(ErrorMessage = "Refresh token is required.")]
        public string RefreshToken { get; set; } = string.Empty;
    }

    public class AuthTokenResponse
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public string Token { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public DateTime ExpiresAt { get; set; }
        public bool Encrypted { get; set; }
    }
}
