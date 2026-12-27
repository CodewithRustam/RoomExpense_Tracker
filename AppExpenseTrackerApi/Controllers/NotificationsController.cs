namespace AppExpenseTrackerApi.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class NotificationsController : ApiControllerBase
    {
        private readonly INotificationServices _notificationServices;

        public NotificationsController(INotificationServices notificationServices)
        {
            _notificationServices = notificationServices;
        }

        [HttpGet]
        public async Task<IActionResult> GetNotifications([FromQuery] int limit = 30, CancellationToken ct = default)
        {
            var response = await _notificationServices.GetNotificationsAsync(limit, ct);
            return FromResponse(response);
        }

        [HttpPut("read-all")]
        public async Task<IActionResult> MarkAllRead(CancellationToken ct = default)
        {
            var response = await _notificationServices.MarkAllReadAsync(ct);
            return FromResponse(response);
        }

        [HttpDelete]
        public async Task<IActionResult> ClearAll(CancellationToken ct = default)
        {
            var response = await _notificationServices.ClearAllAsync(ct);
            return FromResponse(response);
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> DeleteNotification(int id)
        {
            var response = await _notificationServices.DeleteNotificationAsync(id);
            return FromResponse(response);
        }

        [HttpPost("device")]
        public async Task<IActionResult> RegisterDevice([FromBody] DeviceTokenModel model)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.DeviceToken))
                return BadRequest(ApiResponse.Fail("Device token is required."));

            var response = await _notificationServices.RegisterDeviceAsync(model.DeviceToken, model.Platform);
            return FromResponse(response);
        }

        [HttpDelete("device")]
        public async Task<IActionResult> UnregisterDevice([FromQuery] string? deviceToken = null)
        {
            var response = await _notificationServices.UnregisterDeviceAsync(deviceToken);
            return FromResponse(response);
        }
    }
}
