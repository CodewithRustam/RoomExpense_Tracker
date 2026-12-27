using System.Security.Claims;

namespace AppExpenseTrackerApi.Controllers
{
    public abstract class ApiControllerBase : ControllerBase
    {
        protected IActionResult FromResponse(ApiResponse response)
            => response.Success ? Ok(response) : BadRequest(response);

        protected IActionResult FromNotFoundOrBadRequest(ApiResponse response)
            => response.Success ? Ok(response) : NotFound(response);

        protected string? GetCurrentUserId()
            => User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);

        protected string GetClientIpAddress()
        {
            if (Request.Headers.TryGetValue("X-Forwarded-For", out var forwardedFor))
            {
                var ip = forwardedFor.FirstOrDefault()?.Split(',').FirstOrDefault()?.Trim();
                if (!string.IsNullOrEmpty(ip)) return ip;
            }
            return HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown_ip";
        }
    }
}
