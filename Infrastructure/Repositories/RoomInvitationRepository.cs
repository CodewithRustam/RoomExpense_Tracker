namespace Infrastructure.Repositories
{
    public class RoomInvitationRepository : Repository<RoomInvitation>, IRoomInvitationRepository
    {
        public RoomInvitationRepository(AppDbContext context) : base(context)
        {
        }

        public async Task<IReadOnlyList<RoomInvitation>> GetTrackedPendingInvitationsAsync(int roomId, string normalizedEmail)
        {
            return await _context.RoomInvitations
                .Where(i => i.RoomId == roomId && i.InvitedEmail == normalizedEmail && i.Status == InvitationStatus.Pending)
                .ToListAsync();
        }

        public async Task<RoomInvitation?> GetByTokenWithRoomAndCreatorAsync(string token)
        {
            return await _context.RoomInvitations
                .AsNoTracking()
                .Include(i => i.Room)
                    .ThenInclude(r => r.CreatedByUser)
                .FirstOrDefaultAsync(i => i.Token == token);
        }

        public async Task<RoomInvitation?> GetTrackedByTokenWithRoomAndMembersAsync(string token)
        {
            return await _context.RoomInvitations
                .Include(i => i.Room)
                    .ThenInclude(r => r.Members)
                .FirstOrDefaultAsync(i => i.Token == token);
        }
    }
}
