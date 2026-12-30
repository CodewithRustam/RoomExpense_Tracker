namespace Infrastructure.Repositories
{
    public class ExpensesRepository : Repository<Expense>, IExpenseRepository
    {
        public ExpensesRepository(AppDbContext context) : base(context)
        {
        }

        /// <summary>
        /// Optimized with a continuous range query instead of .Month/.Year to enable index usage.
        /// </summary>
        public async Task<IReadOnlyList<ExpenseRecordDto>> GetMonthlyExpenses(int roomId, DateTime selectedMonth, CancellationToken ct = default)
        {
            var startOfMonth = new DateTime(selectedMonth.Year, selectedMonth.Month, 1);
            var endOfMonth = startOfMonth.AddMonths(1);

            var expenses = await _context.Expenses.AsNoTracking()
                .Include(e => e.Member)
                .Include(e => e.ExpenseSplits)
                .ThenInclude(es => es.Member)
                .Where(exp => exp.RoomId == roomId
                              && exp.Date >= startOfMonth && exp.Date < endOfMonth)
                .OrderByDescending(exp => exp.ExpenseId)
                .ToListAsync(ct);

            return expenses.Select(exp => new ExpenseRecordDto
            {
                ApplicationUserId = exp.Member?.ApplicationUserId ?? string.Empty,
                PayerName = exp.Member?.Name ?? string.Empty,
                PayerId = exp.MemberId,
                ExpenseId = exp.ExpenseId,
                RoomId = exp.RoomId,
                Item = exp.Item ?? string.Empty,
                Amount = exp.Amount,
                Date = exp.Date,
                Category = exp.Category ?? string.Empty,
                SplitType = exp.SplitType,
                Splits = exp.ExpenseSplits?.Select(es => new ExpenseSplitRecordDto
                {
                    MemberId = es.MemberId,
                    MemberName = es.Member?.Name ?? string.Empty,
                    OwedAmount = es.OwedAmount,
                    Percentage = es.Percentage,
                    Shares = es.Shares
                }).ToList() ?? new List<ExpenseSplitRecordDto>()
            }).ToList();
        }

        public async Task<IReadOnlyList<UserExpenseDto>> GetUserExpenses(string userId, DateTime month, CancellationToken ct = default)
        {
            var startOfMonth = new DateTime(month.Year, month.Month, 1);
            var endOfMonth = startOfMonth.AddMonths(1);

            return await (from e in _context.Expenses.AsNoTracking()
                          join m in _context.Members.AsNoTracking() on e.MemberId equals m.MemberId
                          join r in _context.Rooms.AsNoTracking() on e.RoomId equals r.RoomId
                          where m.ApplicationUserId == userId
                                && e.Date >= startOfMonth && e.Date < endOfMonth
                          orderby e.Date descending, e.ExpenseId descending
                          select new UserExpenseDto
                          {
                              ExpenseId = e.ExpenseId,
                              RoomId = e.RoomId,
                              Item = e.Item ?? string.Empty,
                              Amount = e.Amount,
                              ExpenseDate = e.Date,
                              MemberName = m.Name!,
                              RoomName = r.Name!,
                              Category = e.Category,
                              IsRemovedRoom = m.LeftDate != null
                          }).ToListAsync(ct);
        }

        public async Task<IReadOnlyList<string>> GetUserActivityMonthsAsync(string userId, CancellationToken ct = default)
        {
            var memberIds = await _context.Members
                .AsNoTracking()
                .Where(m => m.ApplicationUserId == userId)
                .Select(m => m.MemberId)
                .ToListAsync(ct);

            if (memberIds.Count == 0)
                return Array.Empty<string>();

            var expenseMonths = await _context.Expenses
                .AsNoTracking()
                .Where(e => memberIds.Contains(e.MemberId))
                .Select(e => new { e.Date.Year, e.Date.Month })
                .Distinct()
                .ToListAsync(ct);

            var settlementMonths = await _context.Settlements
                .AsNoTracking()
                .Where(s => memberIds.Contains(s.MemberId) || memberIds.Contains(s.PaidToMemberId))
                .Select(s => new { s.SettlementDate.Year, s.SettlementDate.Month })
                .Distinct()
                .ToListAsync(ct);

            return expenseMonths
                .Concat(settlementMonths)
                .Select(x => (x.Year, x.Month))
                .Distinct()
                .OrderByDescending(x => x.Year)
                .ThenByDescending(x => x.Month)
                .Select(x => $"{x.Year:D4}-{x.Month:D2}")
                .ToList();
        }

        public async Task<UserLifetimeStatsDto> GetUserLifetimeStatsAsync(string userId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(userId))
                return new UserLifetimeStatsDto();

            var memberIds = await _context.Members
                .AsNoTracking()
                .Where(m => m.ApplicationUserId == userId)
                .Select(m => m.MemberId)
                .ToListAsync(ct);

            if (memberIds.Count == 0)
                return new UserLifetimeStatsDto();

            var stats = await _context.Expenses
                .AsNoTracking()
                .Where(e => memberIds.Contains(e.MemberId))
                .GroupBy(_ => 1)
                .Select(g => new UserLifetimeStatsDto
                {
                    ExpensesCount = g.Count(),
                    TotalPaid = g.Sum(e => e.Amount)
                })
                .FirstOrDefaultAsync(ct);

            return stats ?? new UserLifetimeStatsDto();
        }

        public async Task<IReadOnlyList<Expense>> GetRoomsExpensesSnapshotAsync(
            IReadOnlyCollection<int> roomIds,
            DateTime fromDate,
            CancellationToken ct = default)
        {
            if (roomIds == null || roomIds.Count == 0)
                return Array.Empty<Expense>();

            return await _context.Expenses
                .AsNoTracking()
                .Include(e => e.ExpenseSplits)
                .Where(e => roomIds.Contains(e.RoomId) && e.Date >= fromDate)
                .ToListAsync(ct);
        }

        public async Task<IReadOnlyList<Expense>> GetExpensesForMembers(int roomId, int payerMemberId, int receiverMemberId, DateTime monthStart, DateTime monthEnd)
        {
            return await _context.Expenses
                .AsNoTracking()
                .Where(e => e.RoomId == roomId
                            && (e.MemberId == payerMemberId || e.MemberId == receiverMemberId)
                            && e.Date >= monthStart
                            && e.Date <= monthEnd)
                .ToListAsync();
        }

        public async Task<IReadOnlyList<Expense>> GetRoomExpensesInRangeAsync(int roomId, DateTime startDate, DateTime endDateExclusive, CancellationToken ct = default)
        {
            return await _context.Expenses
                .AsNoTracking()
                .Include(e => e.Member)
                .Include(e => e.ExpenseSplits)
                .Where(e => e.RoomId == roomId &&
                            e.Date >= startDate && e.Date < endDateExclusive)
                .OrderByDescending(e => e.Date)
                .ThenByDescending(e => e.ExpenseId)
                .ToListAsync(ct);
        }

        public async Task<decimal> GetRoomTotalInRangeAsync(int roomId, DateTime startDate, DateTime endDateExclusive, CancellationToken ct = default)
        {
            return await _context.Expenses
                .AsNoTracking()
                .Where(e => e.RoomId == roomId && e.Date >= startDate && e.Date < endDateExclusive)
                .SumAsync(e => (decimal?)e.Amount, ct) ?? 0m;
        }

        public async Task<IReadOnlyList<string>> GetExpenseMonths(int roomId, DateTime? maxDateExclusive = null, CancellationToken ct = default)
        {
            return await _context.Expenses
                .AsNoTracking()
                .Where(e => e.RoomId == roomId && (!maxDateExclusive.HasValue || e.Date < maxDateExclusive.Value))
                .Select(e => new { e.Date.Year, e.Date.Month })
                .Distinct()
                .OrderByDescending(x => x.Year)
                .ThenByDescending(x => x.Month)
                .Select(x => $"{x.Year:D4}-{x.Month:D2}")
                .ToListAsync(ct);
        }

        public Task<DateTime?> GetLatestExpenseDateAsync(int roomId, DateTime? maxDateExclusive = null, CancellationToken ct = default)
        {
            return _context.Expenses.AsNoTracking()
                                    .Where(e => e.RoomId == roomId && (!maxDateExclusive.HasValue || e.Date < maxDateExclusive.Value))
                                    .MaxAsync(e => (DateTime?)e.Date, ct);
        }

        public async Task<IReadOnlyList<DateTime>> GetDistinctExpenseMonthsAsync(int roomId)
        {
            var months = await _context.Expenses
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(e => e.RoomId == roomId)
                .Select(e => new { e.Date.Year, e.Date.Month })
                .Distinct()
                .ToListAsync();

            return months.Select(m => new DateTime(m.Year, m.Month, 1)).ToList();
        }

        public async Task<IReadOnlyList<string>> GetExpenseMonthsByUserId(string userId, CancellationToken ct = default)
        {
            var memberIds = await _context.Members
                .AsNoTracking()
                .Where(m => m.ApplicationUserId == userId)
                .Select(m => m.MemberId)
                .ToListAsync(ct);

            if (memberIds.Count == 0)
                return Array.Empty<string>();

            return await _context.Expenses
                .AsNoTracking()
                .Where(e => memberIds.Contains(e.MemberId))
                .Select(e => new { e.Date.Year, e.Date.Month })
                .Distinct()
                .OrderByDescending(x => x.Year)
                .ThenByDescending(x => x.Month)
                .Select(x => $"{x.Year:D4}-{x.Month:D2}")
                .ToListAsync(ct);
        }

        /// <summary>
        /// Reuses the existing EF Db Connection for Dapper and handles clean mapping.
        /// </summary>
        public async Task<(IReadOnlyList<MemberExpensesDto> Members, IReadOnlyList<CategoryExpenseDto> Categories, IReadOnlyList<CategoryExpenseDto> TopSpends)> GetMonthlyExpensesTrendAsync(int roomId, DateTime targetMonth)
        {
            var connection = _context.Database.GetDbConnection();

            using var multi = await connection.QueryMultipleAsync(
                "GetMonthlyExpensesTrend",
                new { RoomId = roomId, MonthDate = targetMonth },
                commandType: CommandType.StoredProcedure);

            var members = (await multi.ReadAsync<MemberExpensesDto>()).ToList();
            var categories = (await multi.ReadAsync<CategoryExpenseDto>()).ToList();
            var topSpends = (await multi.ReadAsync<CategoryExpenseDto>()).ToList();

            return (members, categories, topSpends);
        }

        public async Task<decimal> GetTotalRoomExpenses(int roomId, DateTime start, DateTime end)
        {
            return await _context.Expenses
                .Where(e => e.RoomId == roomId && e.Date >= start && e.Date <= end)
                .SumAsync(e => e.Amount);
        }

        public Task<bool> IsExpenseExist(Expense expense)
        {
            return AnyAsync(e => e.RoomId == expense.RoomId &&
                                 e.MemberId == expense.MemberId &&
                                 e.Item == expense.Item &&
                                 e.Date == expense.Date &&
                                 e.Amount == expense.Amount);
        }

        public Task<bool> IsExpenseExistForUser(Expense expense)
        {
            return AnyAsync(x => x.ExpenseId == expense.ExpenseId && x.RoomId == expense.RoomId);
        }
    }
}