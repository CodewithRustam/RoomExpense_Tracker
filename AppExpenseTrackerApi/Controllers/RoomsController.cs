namespace AppExpenseTrackerApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class RoomsController : ApiControllerBase
    {
        private readonly IRoomServices _roomServices;

        public RoomsController(IRoomServices roomServices)
        {
            _roomServices = roomServices;
        }

        [HttpGet]
        public async Task<IActionResult> GetRooms(CancellationToken ct = default)
        {
            var rooms = await _roomServices.GetRoomsForCurrentUser(ct);
            return Ok(ApiResponse<List<RoomResponse>>.SuccessRes(rooms, "Rooms retrieved successfully."));
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] RoomViewModel viewModel)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse.Fail("Invalid room data."));

            var response = await _roomServices.CreateRoomAsync(viewModel);
            return FromResponse(response);
        }

        [HttpPut("{roomId:int}")]
        public async Task<IActionResult> Rename(int roomId, [FromBody] UpdateRoomRequest request, CancellationToken ct = default)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse.Fail("Invalid room name."));

            var response = await _roomServices.UpdateRoomNameAsync(roomId, request.Name, ct);
            return FromResponse(response);
        }

        [HttpPost("{roomId:int}/leave")]
        public async Task<IActionResult> Leave(int roomId, CancellationToken ct = default)
        {
            var response = await _roomServices.LeaveRoomAsync(roomId, ct);
            return FromResponse(response);
        }

        [HttpDelete("{roomId:int}")]
        public async Task<IActionResult> DeleteGroup(int roomId)
        {
            var response = await _roomServices.DeleteRoomAsync(roomId);
            return FromResponse(response);
        }

        [HttpPost("{roomId:int}/members")]
        public async Task<IActionResult> AddMember(int roomId, [FromBody] AddMemberViewModel viewModel)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse.Fail("Invalid member data."));

            viewModel.RoomId = roomId;
            var response = await _roomServices.AddMemberAsync(viewModel);
            return FromResponse(response);
        }

        [HttpDelete("{roomId:int}/members/{memberId:int}")]
        public async Task<IActionResult> RemoveMember(int roomId, int memberId)
        {
            var response = await _roomServices.RemoveMemberAsync(roomId, memberId);
            return FromResponse(response);
        }
    }
}
