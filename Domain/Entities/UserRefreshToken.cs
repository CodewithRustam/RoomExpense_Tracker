using ExpenseTrakcerHepler;

namespace Domain.Entities
{
    public class UserRefreshToken
    {
        public int Id { get; set; }

        [Required]
        public string UserId { get; set; } = string.Empty;

        [Required]
        [MaxLength(128)]
        public string TokenHash { get; set; } = string.Empty;

        [MaxLength(128)]
        public string? DeviceFingerprintHash { get; set; }

        public DateTime CreatedAt { get; set; } = DateTimeProvider.NowIST;
        public DateTime ExpiresAt { get; set; }
        public DateTime? RevokedAt { get; set; }

        public ApplicationUser User { get; set; } = null!;
    }
}
