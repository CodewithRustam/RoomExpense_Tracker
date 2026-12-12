namespace Domain.Interfaces
{
    public interface IRoomRepository : IRepository<Room>
    {
        Task<IReadOnlyList<Room>> GetRoomsForCurrentUser(string? userId);

        Task<IReadOnlyList<RoomSummaryDto>> GetRoomSummariesForUserAsync(string? userId);

        Task<Room?> GetRoomDetails(int roomId, string? userId);

        Task<string?> GetRoomNameAsync(int roomId);

        Task<(string? Name, string? CreatedByUserId)?> GetRoomHeaderInfoAsync(int roomId);

        Task<bool> IsValidRoomAsync(int roomId);

        Task<bool> UserHasRoomWithNameAsync(string roomName, string userId);

        Task<Room?> GetTrackedRoomWithMembersAsync(int roomId, bool includeDeleted = false);
    }
}