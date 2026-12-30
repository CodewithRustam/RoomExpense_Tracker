namespace Services.ViewModels.ApiViewModels
{
    public class UpdateRoomRequest
    {
        [Required(ErrorMessage = "Room name is required.")]
        [StringLength(100, MinimumLength = 1, ErrorMessage = "Room name must be between 1 and 100 characters.")]
        public string Name { get; set; } = string.Empty;
    }

    public class RoomInvitationItemResponse
    {
        public int Id { get; set; }
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public string InvitedEmail { get; set; } = string.Empty;
        public string InvitedName { get; set; } = string.Empty;
        public string? Token { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTime ExpiresAt { get; set; }
        public DateTime? AcceptedAt { get; set; }
        public DateTime CreatedDate { get; set; }
        public string InviterName { get; set; } = string.Empty;
        public string? InviteUrl { get; set; }
    }
}
