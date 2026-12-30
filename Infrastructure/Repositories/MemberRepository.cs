namespace Infrastructure.Repositories
{
    public class MemberRepository : Repository<Member>, IMemberRepository
    {

        public MemberRepository(AppDbContext context) : base(context)
        {
        }

        /// <summary>
        /// Fast aggregate call to fetch row counts without loading full entities.
        /// </summary>
        public async Task<int> GetMemberCountAsync(int roomId)
        {
            return await _context.Members.CountAsync(m => m.RoomId == roomId);
        }

        /// <summary>
        /// Highly optimized projection query. Uses .Select() to pull ONLY the ID integer 
        /// from the database instead of allocating a whole Member entity into memory.
        /// </summary>
        public async Task<int> GetMemberIdAsync(string? userId, int roomId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(userId)) return 0;

            return await _context.Members
                .AsNoTracking()
                .Where(m => m.ApplicationUserId == userId && m.RoomId == roomId && !m.IsPending && m.LeftDate == null)
                .Select(m => m.MemberId)
                .FirstOrDefaultAsync(ct);
        }

        /// <summary>
        /// Returns a structured, unmodifiable collection with prioritized sorting.
        /// </summary>
        public async Task<IReadOnlyList<Member>> GetMembersByRoomId(int roomId, string? userId, CancellationToken ct = default)
        {
            return await _context.Members
                .AsNoTracking()
                .Where(m => m.RoomId == roomId)
                .OrderByDescending(m => m.ApplicationUserId == userId)
                .ThenBy(m => m.Name)
                .ToListAsync(ct);
        }

        public async Task<Member?> GetRecipientMemberDetails(int roomId, string paidToMemberName)
        {
            return await FirstOrDefaultAsync(m => m.Name == paidToMemberName && m.RoomId == roomId);
        }

        public async Task<Member?> GetLoggedInMemberDetails(int roomId, string memberName, string? userId)
        {
            if (string.IsNullOrEmpty(userId)) return null;

            return await FirstOrDefaultAsync(m => m.Name == memberName && m.RoomId == roomId && m.ApplicationUserId == userId);
        }

        public async Task<Member?> GetActiveMemberByUserIdAsync(int roomId, string? userId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(userId)) return null;

            return await _context.Members
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    m => m.RoomId == roomId && m.ApplicationUserId == userId && !m.IsPending && m.LeftDate == null,
                    ct);
        }

        public async Task<Member?> GetMembershipByRoomAndUserAsync(int roomId, string? userId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(userId)) return null;

            return await _context.Members
                .AsNoTracking()
                .OrderByDescending(m => m.LeftDate == null)
                .FirstOrDefaultAsync(
                    m => m.RoomId == roomId && m.ApplicationUserId == userId && !m.IsPending,
                    ct);
        }

        public async Task<IReadOnlyList<Member>> GetTrackedMembersByUserIdAsync(string userId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(userId)) return Array.Empty<Member>();

            return await _context.Members
                .Where(m => m.ApplicationUserId == userId)
                .ToListAsync(ct);
        }

        /// <summary>
        /// SOLID Relocation: Adds batch members cleanly under the correct boundary context.
        /// </summary>
        public Task AddMembersAsync(IEnumerable<Member> members)
        {
            return _context.Members.AddRangeAsync(members);
        }

        /// <summary>
        /// SOLID Relocation: Scans member existences directly using the Member DbSet.
        /// </summary>
        public async Task<bool> MemberExistsAsync(int roomId, string username)
        {
            return await _context.Members
                .AnyAsync(m => m.RoomId == roomId && m.Name == username);
        }

        public async Task<IReadOnlyList<string?>> GetDeviceTokensAsync(int roomId, string? userId)
        {
            var activeMemberUserIds = _context.Members
                .AsNoTracking()
                .Where(m => m.RoomId == roomId
                            && m.ApplicationUserId != userId
                            && !m.IsPending
                            && m.LeftDate == null
                            && m.ApplicationUserId != null)
                .Select(m => m.ApplicationUserId!);

            var multiDeviceTokens = await _context.UserDevices
                .AsNoTracking()
                .Where(d => activeMemberUserIds.Contains(d.UserId))
                .Select(d => d.DeviceToken)
                .ToListAsync();

            var legacyTokens = await _context.Users
                .AsNoTracking()
                .Where(u => activeMemberUserIds.Contains(u.Id) && u.DeviceToken != null && u.DeviceToken != string.Empty)
                .Select(u => u.DeviceToken!)
                .ToListAsync();

            return multiDeviceTokens
                .Concat(legacyTokens)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .Distinct(StringComparer.Ordinal)
                .Cast<string?>()
                .ToList();
        }

        public Task<bool> IsActiveMemberAsync(int roomId, string? userId)
        {
            if (string.IsNullOrEmpty(userId))
                return Task.FromResult(false);

            return _context.Members
                .AsNoTracking()
                .AnyAsync(m => m.RoomId == roomId && m.ApplicationUserId == userId && !m.IsPending && m.LeftDate == null);
        }

        public async Task<IReadOnlyList<string>> GetActiveMemberApplicationUserIdsAsync(int roomId)
        {
            return await _context.Members
                .AsNoTracking()
                .Where(m => m.RoomId == roomId && !string.IsNullOrEmpty(m.ApplicationUserId) && !m.IsPending && m.LeftDate == null)
                .Select(m => m.ApplicationUserId!)
                .ToListAsync();
        }

        public Task<Member?> GetTrackedMembershipAsync(int roomId, int memberId)
        {
            return _context.Members
                .FirstOrDefaultAsync(rm => rm.RoomId == roomId && rm.MemberId == memberId);
        }

        public Task<Member?> GetTrackedInvitationMemberAsync(int roomId, string currentUserId, string normalizedEmail)
        {
            return _context.Members
                .Where(m => m.RoomId == roomId &&
                    (m.IsPending || m.LeftDate == null) &&
                    (m.ApplicationUserId == currentUserId ||
                     (m.Email != null && m.Email.ToLower() == normalizedEmail)))
                .OrderByDescending(m => m.IsPending)
                .ThenByDescending(m => m.LeftDate == null)
                .FirstOrDefaultAsync();
        }

        public async Task<IReadOnlyList<Member>> GetTrackedPendingMembersByEmailAsync(string normalizedEmail)
        {
            return await _context.Members
                .Where(m => m.Email != null && m.Email.ToLower() == normalizedEmail && string.IsNullOrEmpty(m.ApplicationUserId))
                .ToListAsync();
        }

        public async Task<IReadOnlyList<Member>> GetMembersForRoomsAsync(IReadOnlyCollection<int> roomIds, CancellationToken ct = default)
        {
            if (roomIds == null || roomIds.Count == 0)
                return Array.Empty<Member>();

            return await _context.Members
                .AsNoTracking()
                .Where(m => roomIds.Contains(m.RoomId) && !m.IsPending)
                .ToListAsync(ct);
        }

        public async Task<bool> HasFinancialRecordsAsync(int roomId, int memberId)
        {
            return await _context.Expenses
                       .IgnoreQueryFilters()
                       .AsNoTracking()
                       .AnyAsync(e => (e.MemberId == memberId || e.ExpenseSplits.Any(s => s.MemberId == memberId)) && e.RoomId == roomId)
                || await _context.Settlements
                       .AsNoTracking()
                       .AnyAsync(s => (s.MemberId == memberId || s.PaidToMemberId == memberId) && s.RoomId == roomId);
        }
    }
}