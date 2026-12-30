namespace Services.ViewModels.ApiViewModels
{
    public class UserProfileResponse
    {
        public string Id { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public string FirstName { get; set; } = string.Empty;
        public string? LastName { get; set; }
        public string FullName { get; set; } = string.Empty;
        public string Initials { get; set; } = "U";
        public string Email { get; set; } = string.Empty;
        public string? PhoneNumber { get; set; }
        public bool EmailConfirmed { get; set; }
        public bool HasDeviceToken { get; set; }
        public DateTime? UpdatedDate { get; set; }
    }

    public class AccountSummaryResponse
    {
        public UserProfileResponse Profile { get; set; } = null!;
        public int TotalGroups { get; set; }
        public int ActiveGroups { get; set; }
        public int RemovedGroups { get; set; }
        public decimal PortfolioTotal { get; set; }
        public decimal AvgPerGroup { get; set; }
        public int ExpensesLoggedCount { get; set; }
        public decimal TotalAmountPaid { get; set; }
        public List<RoomResponse> Rooms { get; set; } = new();
    }

    public class UpdateProfileRequest
    {
        [StringLength(50, ErrorMessage = "First name cannot exceed 50 characters.")]
        public string? FirstName { get; set; }

        [StringLength(50, ErrorMessage = "Last name cannot exceed 50 characters.")]
        public string? LastName { get; set; }

        // Legacy fallback only; login UserName is not changed during profile updates
        [StringLength(50, ErrorMessage = "Display name cannot exceed 50 characters.")]
        public string? UserName { get; set; }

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

    public class SupportFeedbackRequest
    {
        [Required(ErrorMessage = "Category is required.")]
        [StringLength(32)]
        public string Category { get; set; } = "general";

        [Required(ErrorMessage = "Feedback message is required.")]
        [StringLength(2000, MinimumLength = 3, ErrorMessage = "Message must be between 3 and 2000 characters.")]
        public string Message { get; set; } = string.Empty;

        [StringLength(32)]
        public string? AppVersion { get; set; }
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
