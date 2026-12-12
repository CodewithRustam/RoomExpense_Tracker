namespace Domain.Interfaces
{
    public interface IRoomInvitationRepository : IRepository<RoomInvitation>
    {
        Task<IReadOnlyList<RoomInvitation>> GetTrackedPendingInvitationsAsync(int roomId, string normalizedEmail);

        Task<RoomInvitation?> GetByTokenWithRoomAndCreatorAsync(string token);

        Task<RoomInvitation?> GetTrackedByTokenWithRoomAndMembersAsync(string token);
    }
}
