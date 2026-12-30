namespace Domain.Interfaces
{
    public interface IMemberRepository : IRepository<Member>
    {
        Task<IReadOnlyList<Member>> GetMembersByRoomId(int roomId, string? userId, CancellationToken ct = default);

        Task<Member?> GetLoggedInMemberDetails(int roomId, string memberName, string? userId);

        Task<Member?> GetActiveMemberByUserIdAsync(int roomId, string? userId, CancellationToken ct = default);

        Task<Member?> GetMembershipByRoomAndUserAsync(int roomId, string? userId, CancellationToken ct = default);

        Task<IReadOnlyList<Member>> GetTrackedMembersByUserIdAsync(string userId, CancellationToken ct = default);

        Task<Member?> GetRecipientMemberDetails(int roomId, string paidToMemberName);

        Task<int> GetMemberIdAsync(string? userId, int roomId, CancellationToken ct = default);

        Task<int> GetMemberCountAsync(int roomId);

        Task AddMembersAsync(IEnumerable<Member> members);

        Task<bool> MemberExistsAsync(int roomId, string username);

        Task<IReadOnlyList<string?>> GetDeviceTokensAsync(int roomId, string? userId);

        Task<bool> IsActiveMemberAsync(int roomId, string? userId);

        Task<IReadOnlyList<string>> GetActiveMemberApplicationUserIdsAsync(int roomId);

        Task<Member?> GetTrackedMembershipAsync(int roomId, int memberId);

        Task<Member?> GetTrackedInvitationMemberAsync(int roomId, string currentUserId, string normalizedEmail);

        Task<IReadOnlyList<Member>> GetTrackedPendingMembersByEmailAsync(string normalizedEmail);

        Task<IReadOnlyList<Member>> GetMembersForRoomsAsync(IReadOnlyCollection<int> roomIds, CancellationToken ct = default);

        Task<bool> HasFinancialRecordsAsync(int roomId, int memberId);
    }
}