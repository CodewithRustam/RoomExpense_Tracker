namespace Domain.Interfaces
{
    public interface IRoomRepository : IRepository<Room>
    {
        Task<IReadOnlyList<Room>> GetRoomsForCurrentUser(string? userId);

        Task<IReadOnlyList<RoomSummaryDto>> GetRoomSummariesForUserAsync(string? userId, CancellationToken ct = default);

        Task<string?> GetRoomNameAsync(int roomId, CancellationToken ct = default);

        Task<(string? Name, string? CreatedByUserId)?> GetRoomHeaderInfoAsync(int roomId, CancellationToken ct = default);

        Task<bool> IsValidRoomAsync(int roomId, CancellationToken ct = default);

        Task<bool> UserHasRoomWithNameAsync(string roomName, string userId, int? excludeRoomId = null);

        Task<Room?> GetTrackedRoomWithMembersAsync(int roomId, bool includeDeleted = false);
    }
}