using System.ComponentModel.DataAnnotations;

namespace Services.ViewModels.ApiViewModels
{
    public class AddMemberViewModel
    {
        public int RoomId { get; set; }
        public string? Name { get; set; }

        [Required(ErrorMessage = "Email is required.")]
        [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
        public string? Email { get; set; }
    }
}
