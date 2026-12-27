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
                .Where(r => r.Members.Any(m => m.ApplicationUserId == userId && !m.IsPending && m.LeftDate == null))
                .Include(r => r.Members)
                .Include(r => r.Expenses)
                .ToListAsync();
        }

        /// <summary>
        /// Retrieves lightweight projected room summaries using SQL aggregates instead of loading full expense histories.
        /// </summary>
        public async Task<IReadOnlyList<RoomSummaryDto>> GetRoomSummariesForUserAsync(string? userId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(userId))
                return Array.Empty<RoomSummaryDto>();

            DateTime nowIst = ExpenseTrakcerHepler.DateTimeProvider.NowIST;
            DateTime cutoff10Days = nowIst.AddDays(-10);
            DateTime cutoff30Days = nowIst.AddDays(-30);

            var rooms = await _context.Rooms
                .AsNoTracking()
                .Where(r => r.Members.Any(m => m.ApplicationUserId == userId && !m.IsPending))
                .Select(r => new
                {
                    r.RoomId,
                    Name = r.Name ?? string.Empty,
                    r.CreatedByUserId,
                    r.CreatedDate,
                    r.IsDeleted,
                    MyMembership = r.Members
                        .Where(m => m.ApplicationUserId == userId && !m.IsPending)
                        .OrderByDescending(m => m.LeftDate == null)
                        .Select(m => new { m.MemberId, m.LeftDate })
                        .FirstOrDefault(),
                    MemberNames = r.Members
                        .Where(m => m.Name != null && !m.IsPending && m.LeftDate == null)
                        .Select(m => m.Name!)
                        .ToList(),
                    Recent10DayExpenseCount = r.Expenses
                        .Count(e => e.Member.ApplicationUserId == userId && e.CreatedDate >= cutoff10Days),
                    UserExpenseCount = r.Expenses
                        .Count(e => e.Member.ApplicationUserId == userId && e.CreatedDate >= cutoff30Days),
                    LastUserExpenseDate = r.Expenses
                        .Where(e => e.Member.ApplicationUserId == userId)
                        .Max(e => (DateTime?)e.CreatedDate),
                    LatestExpenseDate = r.Expenses
                        .Max(e => (DateTime?)e.Date)
                })
                .ToListAsync(ct);

            if (rooms.Count == 0)
                return Array.Empty<RoomSummaryDto>();

            // Evaluate removed/left rooms: keep ONLY if the removed user still has an unsettled monthly balance.
            var removedEntries = rooms
                .Where(r => r.MyMembership != null && r.MyMembership.LeftDate.HasValue)
                .Select(r => new
                {
                    r.RoomId,
                    r.MyMembership!.MemberId,
                    MaxMonthExclusive = new DateTime(r.MyMembership.LeftDate!.Value.Year, r.MyMembership.LeftDate.Value.Month, 1).AddMonths(1)
                })
                .ToList();

            var unsettledRemovedRooms = new Dictionary<int, DateTime?>();
            if (removedEntries.Count > 0)
            {
                var removedRoomIds = removedEntries.Select(x => x.RoomId).Distinct().ToList();
                var removedExpenses = await _context.Expenses
                    .AsNoTracking()
                    .Where(e => removedRoomIds.Contains(e.RoomId))
                    .Select(e => new
                    {
                        e.RoomId,
                        e.MemberId,
                        e.Amount,
                        e.Date,
                        Splits = e.ExpenseSplits.Select(es => new { es.MemberId, es.OwedAmount }).ToList()
                    })
                    .ToListAsync(ct);

                var removedSettlements = await _context.Settlements
                    .AsNoTracking()
                    .Where(s => removedRoomIds.Contains(s.RoomId))
                    .Select(s => new { s.RoomId, s.MemberId, s.PaidToMemberId, s.Amount, s.SettlementForDate })
                    .ToListAsync(ct);

                var roomMembersList = await _context.Members
                    .AsNoTracking()
                    .Where(m => removedRoomIds.Contains(m.RoomId) && !m.IsPending)
                    .Select(m => new { m.RoomId, m.MemberId, m.JoinedDate, m.LeftDate })
                    .ToListAsync(ct);

                foreach (var entry in removedEntries)
                {
                    var roomExps = removedExpenses
                        .Where(e => e.RoomId == entry.RoomId && e.Date < entry.MaxMonthExclusive)
                        .ToList();
                    var roomSetts = removedSettlements
                        .Where(s => s.RoomId == entry.RoomId && s.SettlementForDate < entry.MaxMonthExclusive)
                        .ToList();
                    var roomMembers = roomMembersList
                        .Where(m => m.RoomId == entry.RoomId)
                        .ToList();

                    var distinctMonths = roomExps.Select(e => (e.Date.Year, e.Date.Month))
                        .Concat(roomSetts.Select(s => (s.SettlementForDate.Year, s.SettlementForDate.Month)))
                        .Distinct();

                    bool hasPendingBalance = false;
                    foreach (var (year, month) in distinctMonths)
                    {
                        decimal paid = roomExps.Where(e => e.Date.Year == year && e.Date.Month == month && e.MemberId == entry.MemberId).Sum(e => e.Amount);
                        decimal settledPaid = roomSetts.Where(s => s.SettlementForDate.Year == year && s.SettlementForDate.Month == month && s.MemberId == entry.MemberId).Sum(s => s.Amount);
                        decimal settledReceived = roomSetts.Where(s => s.SettlementForDate.Year == year && s.SettlementForDate.Month == month && s.PaidToMemberId == entry.MemberId).Sum(s => s.Amount);

                        decimal owedShare = 0m;
                        foreach (var exp in roomExps.Where(e => e.Date.Year == year && e.Date.Month == month))
                        {
                            if (exp.Splits.Count > 0)
                            {
                                owedShare += exp.Splits.Where(es => es.MemberId == entry.MemberId).Sum(es => es.OwedAmount);
                            }
                            else
                            {
                                var eligible = roomMembers.Where(m =>
                                    m.JoinedDate.Date <= exp.Date.Date &&
                                    (m.LeftDate == null || m.LeftDate.Value.Date >= exp.Date.Date)).ToList();
                                if (eligible.Count == 0) eligible = roomMembers;
                                int idx = eligible.FindIndex(m => m.MemberId == entry.MemberId);
                                if (idx >= 0 && eligible.Count > 0)
                                {
                                    decimal baseShare = Math.Round(exp.Amount / eligible.Count, 2);
                                    decimal rem = exp.Amount - (baseShare * eligible.Count);
                                    owedShare += baseShare + (idx == 0 ? rem : 0m);
                                }
                            }
                        }

                        decimal monthNet = (paid + settledPaid) - settledReceived - owedShare;
                        if (Math.Abs(monthNet) >= 0.5m)
                        {
                            hasPendingBalance = true;
                            break;
                        }
                    }

                    if (hasPendingBalance)
                    {
                        var latestVisibleDate = roomExps.Count > 0 ? roomExps.Max(e => (DateTime?)e.Date) : null;
                        unsettledRemovedRooms[entry.RoomId] = latestVisibleDate;
                    }
                }
            }

            var visibleRooms = rooms
                .Where(r => r.MyMembership != null &&
                            (!r.MyMembership.LeftDate.HasValue || unsettledRemovedRooms.ContainsKey(r.RoomId)))
                .Select(r => new
                {
                    r.RoomId,
                    r.Name,
                    r.CreatedByUserId,
                    r.CreatedDate,
                    r.IsDeleted,
                    IsRemoved = r.MyMembership!.LeftDate.HasValue,
                    r.UserExpenseCount,
                    r.Recent10DayExpenseCount,
                    r.LastUserExpenseDate,
                    r.MemberNames,
                    EffectiveLatestDate = r.MyMembership.LeftDate.HasValue
                        ? unsettledRemovedRooms[r.RoomId]
                        : r.LatestExpenseDate
                })
                .ToList();

            var roomsWithExpenses = visibleRooms.Where(r => r.EffectiveLatestDate.HasValue).ToList();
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
                    .ToListAsync(ct);

                foreach (var row in groupedSums)
                {
                    monthlyTotals[(row.RoomId, row.Year, row.Month)] = row.Total;
                }
            }

            return visibleRooms.Select(r =>
            {
                decimal totalAmount = 0m;
                string? monthLabel = null;

                if (r.EffectiveLatestDate.HasValue)
                {
                    var latestDate = r.EffectiveLatestDate.Value;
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
                    IsRemovedForCurrentUser = r.IsRemoved,
                    UserExpenseCount = r.UserExpenseCount,
                    Recent10DayExpenseCount = r.Recent10DayExpenseCount,
                    LastUserExpenseDate = r.LastUserExpenseDate,
                    MemberNames = r.MemberNames,
                    TotalAmount = totalAmount,
                    LatestMonthLabel = monthLabel
                };
            })
            .OrderBy(r => r.IsRemovedForCurrentUser)
            .ThenByDescending(r => r.UserExpenseCount + r.Recent10DayExpenseCount)
            .ThenByDescending(r => r.LastUserExpenseDate ?? DateTime.MinValue)
            .ThenByDescending(r => r.CreatedDate)
            .ToList();
        }

        /// <summary>
        /// Asynchronously fetches only the room's name projection.
        /// </summary>
        public async Task<string?> GetRoomNameAsync(int roomId, CancellationToken ct = default)
        {
            return await _context.Rooms
                .AsNoTracking()
                .Where(x => x.RoomId == roomId)
                .Select(x => x.Name)
                .FirstOrDefaultAsync(ct);
        }

        public async Task<(string? Name, string? CreatedByUserId)?> GetRoomHeaderInfoAsync(int roomId, CancellationToken ct = default)
        {
            var info = await _context.Rooms
                .AsNoTracking()
                .Where(r => r.RoomId == roomId)
                .Select(r => new { r.Name, r.CreatedByUserId })
                .FirstOrDefaultAsync(ct);

            return info == null ? null : (info.Name, info.CreatedByUserId);
        }

        /// <summary>
        /// Leverages the base repository's AnyAsync logic to validate room existence.
        /// </summary>
        public Task<bool> IsValidRoomAsync(int roomId, CancellationToken ct = default)
        {
            return _context.Rooms.AsNoTracking().AnyAsync(x => x.RoomId == roomId, ct);
        }

        public Task<bool> UserHasRoomWithNameAsync(string roomName, string userId, int? excludeRoomId = null)
        {
            string normalizedName = roomName.ToLower();
            return _context.Rooms
                .AsNoTracking()
                .AnyAsync(r => (!excludeRoomId.HasValue || r.RoomId != excludeRoomId.Value)
                               && r.Name != null
                               && r.Name.ToLower() == normalizedName
                               && r.Members.Any(m => m.ApplicationUserId == userId && !m.IsPending && m.LeftDate == null));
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