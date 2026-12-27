namespace Domain.Interfaces
{
    public interface IRoomInvitationRepository : IRepository<RoomInvitation>
    {
        Task<IReadOnlyList<RoomInvitation>> GetTrackedPendingInvitationsAsync(int roomId, string normalizedEmail);

        Task<RoomInvitation?> GetByTokenWithRoomAndCreatorAsync(string token);

        Task<RoomInvitation?> GetTrackedByTokenWithRoomAndMembersAsync(string token);

        Task<IReadOnlyList<RoomInvitation>> GetPendingInvitationsForEmailAsync(string normalizedEmail, DateTime nowIst, CancellationToken ct = default);

        Task<IReadOnlyList<RoomInvitation>> GetInvitationsByRoomIdAsync(int roomId, CancellationToken ct = default);

        Task<RoomInvitation?> GetTrackedByIdWithRoomAndMembersAsync(int invitationId, CancellationToken ct = default);
    }
}
