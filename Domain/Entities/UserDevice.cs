using ExpenseTrakcerHepler;

namespace Domain.Entities
{
    public class UserDevice
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(450)]
        public string UserId { get; set; } = string.Empty;

        [Required]
        [MaxLength(512)]
        public string DeviceToken { get; set; } = string.Empty;

        [Required]
        [MaxLength(32)]
        public string Platform { get; set; } = "unknown";

        public DateTime CreatedAt { get; set; } = DateTimeProvider.NowIST;
        public DateTime LastSeenAt { get; set; } = DateTimeProvider.NowIST;

        public ApplicationUser User { get; set; } = null!;
    }
}
