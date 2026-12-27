namespace AppExpenseTrackerApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class AiController : ApiControllerBase
    {
        private readonly IAiService _aiService;
        private readonly IRateLimitService _rateLimitService;

        public AiController(IAiService aiService, IRateLimitService rateLimitService)
        {
            _aiService = aiService;
            _rateLimitService = rateLimitService;
        }

        [HttpPost("parse-expense")]
        public async Task<IActionResult> ParseExpense(
            [FromBody] ParseExpenseAiRequest request,
            CancellationToken ct = default)
        {
            var userId = GetCurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(ApiResponse.Fail("User is not authenticated."));

            if (_rateLimitService.IsRateLimited($"RateLimit_AI_Parse_User_{userId}", 15, TimeSpan.FromMinutes(1)))
            {
                return StatusCode(
                    StatusCodes.Status429TooManyRequests,
                    ApiResponse.Fail("Too many AI quick-fill requests. Please wait a minute or enter manually."));
            }

            if (request == null || string.IsNullOrWhiteSpace(request.Text))
                return BadRequest(ApiResponse.Fail("Please enter an expense description to parse."));

            var response = await _aiService.ParseExpenseAsync(request, ct);
            return FromResponse(response);
        }

        [HttpGet("insights")]
        public async Task<IActionResult> GetDashboardInsights(
            [FromQuery] int roomId,
            [FromQuery] string range = "6m",
            [FromQuery] bool refresh = false,
            CancellationToken ct = default)
        {
            var userId = GetCurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(ApiResponse.Fail("User is not authenticated."));

            if (roomId <= 0)
                return BadRequest(ApiResponse.Fail("Invalid room ID."));

            // Limit explicit refreshes or cold AI generations to stay well inside free-tier quotas.
            var rateLimitKey = $"RateLimit_AI_Insights_User_{userId}";
            if (refresh && _rateLimitService.IsRateLimited(rateLimitKey, 6, TimeSpan.FromMinutes(1)))
            {
                return StatusCode(
                    StatusCodes.Status429TooManyRequests,
                    ApiResponse.Fail("Too many insight refreshes. Please wait a minute."));
            }

            var response = await _aiService.GetDashboardInsightsAsync(roomId, range, refresh, ct);
            return FromResponse(response);
        }
    }
}
