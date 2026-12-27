namespace Services.ViewModels.ApiViewModels
{
    public class DeviceTokenModel
    {
        [Required(ErrorMessage = "Device token is required.")]
        [StringLength(512, MinimumLength = 10, ErrorMessage = "Invalid device token length.")]
        public string? DeviceToken { get; set; }

        [StringLength(32)]
        public string? Platform { get; set; }
    }
}
