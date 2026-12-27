namespace Services.Interfaces
{
    public interface IRoomServices
    {
        Task<List<RoomResponse>> GetRoomsForCurrentUser(CancellationToken ct = default);
        Task<bool> IsValidRoomAsync(int roomId);
        Task<ApiResponse> CreateRoomAsync(RoomViewModel viewModel);
        Task<ApiResponse> UpdateRoomNameAsync(int roomId, string name, CancellationToken ct = default);
        Task<ApiResponse> LeaveRoomAsync(int roomId, CancellationToken ct = default);
        Task<ApiResponse> AddMemberAsync(AddMemberViewModel viewModel);
        Task<ApiResponse> RemoveMemberAsync(int roomId, int memberId);
        Task<ApiResponse> DeleteRoomAsync(int roomId);
        Task<ApiResponse<InvitationDetailsResponse>> GetInvitationDetailsAsync(string token);
        Task<ApiResponse<List<RoomInvitationItemResponse>>> GetPendingInvitationsForCurrentUserAsync(CancellationToken ct = default);
        Task<ApiResponse<List<RoomInvitationItemResponse>>> GetRoomInvitationsAsync(int roomId, CancellationToken ct = default);
        Task<ApiResponse> AcceptInvitationAsync(string token, string currentUserId);
        Task<ApiResponse> ResendInvitationAsync(int invitationId, CancellationToken ct = default);
        Task<ApiResponse> RevokeInvitationAsync(int invitationId, CancellationToken ct = default);
        Task ClaimPendingInvitationsAsync(string email, string userId);
    }
}
