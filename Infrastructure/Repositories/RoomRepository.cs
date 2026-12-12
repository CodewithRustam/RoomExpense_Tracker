namespace Infrastructure.Repositories
{
    public class RoomRepository : Repository<Room>, IRoomRepository
    {
        public RoomRepository(AppDbContext context) : base(context)
        {
        }

        /// <summary>
        /// Retrieves all non-deleted rooms for a specific user with members and expenses eagerly loaded.
        /// </summary>
        public async Task<IReadOnlyList<Room>> GetRoomsForCurrentUser(string? userId)
        {
            if (string.IsNullOrEmpty(userId)) return Array.Empty<Room>();

            return await _context.Rooms
                .AsNoTracking()
                .Where(r => r.Members.Any(m => m.ApplicationUserId == userId))
                .Include(r => r.Members)
                .Include(r => r.Expenses)
                .ToListAsync();
        }

        /// <summary>
        /// Retrieves lightweight projected room summaries using SQL aggregates instead of loading full expense histories.
        /// </summary>
        public async Task<IReadOnlyList<RoomSummaryDto>> GetRoomSummariesForUserAsync(string? userId)
        {
            if (string.IsNullOrEmpty(userId))
                return Array.Empty<RoomSummaryDto>();

            var rooms = await _context.Rooms
                .AsNoTracking()
                .Where(r => r.Members.Any(m => m.ApplicationUserId == userId))
                .Select(r => new
                {
                    r.RoomId,
                    Name = r.Name ?? string.Empty,
                    r.CreatedByUserId,
                    r.CreatedDate,
                    r.IsDeleted,
                    MemberNames = r.Members
                        .Where(m => m.Name != null)
                        .Select(m => m.Name!)
                        .ToList(),
                    LatestExpenseDate = r.Expenses
                        .Max(e => (DateTime?)e.Date)
                })
                .ToListAsync();

            if (rooms.Count == 0)
                return Array.Empty<RoomSummaryDto>();

            var roomsWithExpenses = rooms.Where(r => r.LatestExpenseDate.HasValue).ToList();
            var monthlyTotals = new Dictionary<(int RoomId, int Year, int Month), decimal>();

            if (roomsWithExpenses.Count > 0)
            {
                var roomIds = roomsWithExpenses.Select(r => r.RoomId).ToList();

                var groupedSums = await _context.Expenses
                    .AsNoTracking()
                    .Where(e => roomIds.Contains(e.RoomId))
                    .GroupBy(e => new { e.RoomId, e.Date.Year, e.Date.Month })
                    .Select(g => new
                    {
                        g.Key.RoomId,
                        g.Key.Year,
                        g.Key.Month,
                        Total = g.Sum(e => e.Amount)
                    })
                    .ToListAsync();

                foreach (var row in groupedSums)
                {
                    monthlyTotals[(row.RoomId, row.Year, row.Month)] = row.Total;
                }
            }

            return rooms.Select(r =>
            {
                decimal totalAmount = 0m;
                string? monthLabel = null;

                if (r.LatestExpenseDate.HasValue)
                {
                    var latestDate = r.LatestExpenseDate.Value;
                    totalAmount = monthlyTotals.GetValueOrDefault((r.RoomId, latestDate.Year, latestDate.Month), 0m);
                    monthLabel = new DateTime(latestDate.Year, latestDate.Month, 1).ToString("yyyy-MMM");
                }

                return new RoomSummaryDto
                {
                    RoomId = r.RoomId,
                    Name = r.Name,
                    CreatedByUserId = r.CreatedByUserId,
                    CreatedDate = r.CreatedDate,
                    IsDeleted = r.IsDeleted,
                    MemberNames = r.MemberNames,
                    TotalAmount = totalAmount,
                    LatestMonthLabel = monthLabel
                };
            }).ToList();
        }

        /// <summary>
        /// Gets room details including member data and related expense mappings.
        /// </summary>
        public async Task<Room?> GetRoomDetails(int roomId, string? userId)
        {
            if (string.IsNullOrEmpty(userId)) return null;

            return await _context.Rooms
                .AsNoTracking()
                .Include(r => r.Members)
                .Include(r => r.Expenses)
                    .ThenInclude(e => e.Member)
                .FirstOrDefaultAsync(r => r.RoomId == roomId && r.Members.Any(m => m.ApplicationUserId == userId));
        }

        /// <summary>
        /// Asynchronously fetches only the room's name projection.
        /// </summary>
        public async Task<string?> GetRoomNameAsync(int roomId)
        {
            return await _context.Rooms
                .AsNoTracking()
                .Where(x => x.RoomId == roomId)
                .Select(x => x.Name)
                .FirstOrDefaultAsync();
        }

        public async Task<(string? Name, string? CreatedByUserId)?> GetRoomHeaderInfoAsync(int roomId)
        {
            var info = await _context.Rooms
                .AsNoTracking()
                .Where(r => r.RoomId == roomId)
                .Select(r => new { r.Name, r.CreatedByUserId })
                .FirstOrDefaultAsync();

            return info == null ? null : (info.Name, info.CreatedByUserId);
        }

        /// <summary>
        /// Leverages the base repository's AnyAsync logic to validate room existence.
        /// </summary>
        public Task<bool> IsValidRoomAsync(int roomId)
        {
            return AnyAsync(x => x.RoomId == roomId);
        }

        public Task<bool> UserHasRoomWithNameAsync(string roomName, string userId)
        {
            string normalizedName = roomName.ToLower();
            return _context.Rooms
                .AsNoTracking()
                .AnyAsync(r => r.Name != null
                               && r.Name.ToLower() == normalizedName
                               && r.Members.Any(m => m.ApplicationUserId == userId));
        }

        public async Task<Room?> GetTrackedRoomWithMembersAsync(int roomId, bool includeDeleted = false)
        {
            IQueryable<Room> query = _context.Rooms.Include(r => r.Members);
            if (includeDeleted)
            {
                query = query.IgnoreQueryFilters();
            }

            return await query.FirstOrDefaultAsync(r => r.RoomId == roomId);
        }
    }
}