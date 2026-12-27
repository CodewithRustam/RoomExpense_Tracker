namespace AppExpenseTrackerApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class InvitationsController : ApiControllerBase
    {
        private readonly IRoomServices _roomServices;
        private readonly IRateLimitService _rateLimitService;

        public InvitationsController(IRoomServices roomServices, IRateLimitService rateLimitService)
        {
            _roomServices = roomServices;
            _rateLimitService = rateLimitService;
        }

        [AllowAnonymous]
        [HttpGet("{token}")]
        public async Task<IActionResult> GetInvitation(string token)
        {
            string clientIp = GetClientIpAddress();
            if (_rateLimitService.IsRateLimited($"RateLimit_Invitation_IP_{clientIp}", 15, TimeSpan.FromMinutes(1)))
            {
                return StatusCode(
                    StatusCodes.Status429TooManyRequests,
                    ApiResponse.Fail("Too many invitation lookup attempts from your connection. Please wait 1 minute."));
            }

            if (string.IsNullOrWhiteSpace(token) || token.Length > 128)
                return BadRequest(ApiResponse.Fail("Invalid invitation token."));

            var response = await _roomServices.GetInvitationDetailsAsync(token);
            return FromNotFoundOrBadRequest(response);
        }

        [HttpPost("accept")]
        public async Task<IActionResult> AcceptInvitation([FromBody] AcceptInvitationRequest request)
        {
            if (!ModelState.IsValid || string.IsNullOrWhiteSpace(request?.Token))
                return BadRequest(ApiResponse.Fail("Invalid invitation request."));

            var userId = User.FindFirstValue("uid") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(ApiResponse.Fail("You must be logged in to accept this invitation."));

            var response = await _roomServices.AcceptInvitationAsync(request.Token, userId);
            return FromResponse(response);
        }
        [HttpGet("pending")]
        public async Task<IActionResult> GetPending(CancellationToken ct = default)
        {
            var response = await _roomServices.GetPendingInvitationsForCurrentUserAsync(ct);
            return FromResponse(response);
        }

        [HttpGet("/api/rooms/{roomId:int}/invitations")]
        public async Task<IActionResult> GetByRoom(int roomId, CancellationToken ct = default)
        {
            var response = await _roomServices.GetRoomInvitationsAsync(roomId, ct);
            return FromResponse(response);
        }

        [HttpPost("{id:int}/resend")]
        public async Task<IActionResult> Resend(int id, CancellationToken ct = default)
        {
            var response = await _roomServices.ResendInvitationAsync(id, ct);
            return FromResponse(response);
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Revoke(int id, CancellationToken ct = default)
        {
            var response = await _roomServices.RevokeInvitationAsync(id, ct);
            return FromResponse(response);
        }
    }
}
