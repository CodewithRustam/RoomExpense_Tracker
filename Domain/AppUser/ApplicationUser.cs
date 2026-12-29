using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Domain.AppUser
{
    public class ApplicationUser : IdentityUser
    {
        [MaxLength(50)]
        public string? FirstName { get; set; }

        [MaxLength(50)]
        public string? LastName { get; set; }

        [NotMapped]
        public string DisplayName
        {
            get
            {
                var full = $"{FirstName?.Trim()} {LastName?.Trim()}".Trim();
                return !string.IsNullOrEmpty(full) ? full : (UserName ?? string.Empty);
            }
        }

        public ICollection<Member>? MemberRooms { get; set; }
        public string? DeviceToken { get; set; }
        public string? UpdatedBy { get; set; }
        public DateTime? UpdatedDate { get; set; }
    }
}
