namespace Services.Management
{
    public class ExpenseService : IExpenseServices
    {
        private readonly IUnitOfWork _uow;

        private readonly IExpenseRepository _expenseRepo;
        private readonly IMemberRepository _memberRepo;
        private readonly ISettlementRepository _settlementRepo;
        private readonly IRoomRepository _roomRepo;

        private readonly ICurrentUserService _currentUser;
        private readonly ILogger<ExpenseService> _logger;

        private readonly ISettlementCalculatorService _calculatorService;
        private readonly IExpenseCacheService _cacheService;
        private readonly IRateLimitService _rateLimitService;
        private readonly IExpenseNotificationService _notificationService;
        private readonly IExpenseMapper _mapper;

        public ExpenseService(
            IUnitOfWork uow,
            IExpenseRepository expenseRepo,
            IMemberRepository memberRepo,
            ISettlementRepository settlementRepo,
            IRoomRepository roomRepo,
            ICurrentUserService currentUser,
            ILogger<ExpenseService> logger,
            ISettlementCalculatorService calculatorService,
            IExpenseCacheService cacheService,
            IRateLimitService rateLimitService,
            IExpenseNotificationService notificationService,
            IExpenseMapper mapper)
        {
            _uow = uow;
            _expenseRepo = expenseRepo;
            _memberRepo = memberRepo;
            _settlementRepo = settlementRepo;
            _roomRepo = roomRepo;
            _currentUser = currentUser;
            _logger = logger;
            _calculatorService = calculatorService;
            _cacheService = cacheService;
            _rateLimitService = rateLimitService;
            _notificationService = notificationService;
            _mapper = mapper;
        }

        public async Task<ApiResponse> AddExpenses(ExpenseViewModel model)
        {
            var userId = _currentUser.UserId!;
            int memberId = await _memberRepo.GetMemberIdAsync(userId, model.RoomId);

            if (memberId == 0)
            {
                _logger.LogWarning("AddExpense failed: Member not found for UserId: {UserId}, RoomId: {RoomId}", userId, model.RoomId);
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);
            }

            if (_rateLimitService.IsRateLimited($"RateLimit_AddExpense_{userId}", 5, TimeSpan.FromMinutes(1)))
                return ApiResponse.Fail(ExpenseMessages.RateLimitExceeded);

            var expense = _mapper.MapToExpense(model, memberId);

            // Fetch room members to ensure splits are only created for members who were in the room on this expense date
            var roomMembers = await _memberRepo.GetMembersByRoomId(model.RoomId, userId);
            var eligibleMembers = ResolveEligibleMembers(roomMembers, model.Date);

            // If equal split, or if splits not provided: ensure write-time immutable splits are generated
            if (model.SplitType == (int)SplitType.Equal || expense.ExpenseSplits.Count == 0)
            {
                expense.ExpenseSplits.Clear();
                foreach (var split in BuildEqualSplits(model.Amount, eligibleMembers, model.Splits))
                {
                    expense.ExpenseSplits.Add(split);
                }
            }

            if (await _expenseRepo.IsExpenseExist(expense))
                return ApiResponse.Fail(ExpenseMessages.ExpenseExists);

            await _expenseRepo.AddAsync(expense);

            if (await _uow.SaveAsync() <= 0)
            {
                _logger.LogError("Database commit failed during AddExpense for UserId: {UserId}", userId);
                return ApiResponse.Fail(ExpenseMessages.SaveFailed);
            }

            _cacheService.ClearCachesOnAddOrUpdate(model.RoomId, model.Date, roomMembers.Select(m => m.ApplicationUserId).Append(userId));
            _notificationService.FireAndForgetExpenseNotification(expense, userId, _currentUser.UserName!);

            return ApiResponse.SuccessRes(ExpenseMessages.SuccessAdd);
        }

        public async Task<ApiResponse> UpdateExpenses(ExpenseViewModel model)
        {
            var existingExpense = await _expenseRepo.GetByIdAsync(model.ExpenseId ?? 0);
            if (existingExpense == null)
                return ApiResponse.Fail(ExpenseMessages.ExpenseNotFound);

            if (model.RoomId > 0 && model.RoomId != existingExpense.RoomId)
                return ApiResponse.Fail(ExpenseMessages.InvalidRoomId);

            int roomId = existingExpense.RoomId;
            if (!await IsCurrentUserMemberOfRoomAsync(roomId))
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            var previousDate = existingExpense.Date;

            if (await _settlementRepo.IsMonthSettledForRoomAsync(roomId, model.Date) ||
                await _settlementRepo.IsMonthSettledForRoomAsync(roomId, previousDate))
                return ApiResponse.Fail(ExpenseMessages.MonthSettled);

            existingExpense.Item = model.Item?.Trim();
            existingExpense.Amount = model.Amount;
            existingExpense.Date = model.Date.Date;
            existingExpense.SplitType = (SplitType)model.SplitType;
            existingExpense.Category = CategoryMapper.GetCategoryFromItem(model.Item ?? string.Empty);

            var splitRepo = _uow.Repository<ExpenseSplit>();

            var oldSplits = await splitRepo.GetAllAsync(es => es.ExpenseId == existingExpense.ExpenseId);
            foreach (var oldSplit in oldSplits)
            {
                splitRepo.Delete(oldSplit);
            }

            var roomMembers = await _memberRepo.GetMembersByRoomId(roomId, _currentUser.UserId);
            var eligibleMembers = ResolveEligibleMembers(roomMembers, model.Date);

            if (model.SplitType == (int)SplitType.Equal || model.Splits == null || model.Splits.Count == 0)
            {
                foreach (var split in BuildEqualSplits(model.Amount, eligibleMembers, model.Splits, existingExpense.ExpenseId))
                {
                    await splitRepo.AddAsync(split);
                }
            }
            else
            {
                foreach (var split in model.Splits)
                {
                    await splitRepo.AddAsync(new ExpenseSplit
                    {
                        ExpenseId = existingExpense.ExpenseId,
                        MemberId = split.MemberId,
                        OwedAmount = Math.Round(split.OwedAmount, 2),
                        Percentage = split.Percentage,
                        Shares = split.Shares
                    });
                }
            }

            _expenseRepo.Update(existingExpense);

            if (await _uow.SaveAsync() <= 0)
                return ApiResponse.Fail(ExpenseMessages.UpdateFailed);

            _cacheService.ClearCachesOnAddOrUpdate(
                roomId,
                model.Date,
                roomMembers.Select(m => m.ApplicationUserId).Append(_currentUser.UserId),
                previousDate);
            _notificationService.FireAndForgetExpenseNotification(existingExpense, _currentUser.UserId!, _currentUser.UserName!, isUpdate: true);

            return ApiResponse.SuccessRes(ExpenseMessages.SuccessUpdate);
        }

        public async Task<ApiResponse> DeleteExpense(int expenseId)
        {
            var userId = _currentUser.UserId!;

            if (_rateLimitService.ReachedDailyDeleteLimit(userId))
                return ApiResponse.Fail(ExpenseMessages.DailyDeleteLimit);

            var expense = await _expenseRepo.GetByIdAsync(expenseId);
            if (expense == null)
                return ApiResponse.Fail(ExpenseMessages.ExpenseNotFound);

            var member = await _memberRepo.GetByIdAsync(expense.MemberId);
            if (member == null || member.ApplicationUserId != userId || member.LeftDate != null)
                return ApiResponse.Fail(ExpenseMessages.ExpenseNotFound);

            if (await _settlementRepo.IsMonthSettledForRoomAsync(expense.RoomId, expense.Date))
                return ApiResponse.Fail(ExpenseMessages.MonthSettled);

            expense.IsDeleted = true;
            _expenseRepo.Update(expense);

            if (await _uow.SaveAsync() <= 0)
                return ApiResponse.Fail(ExpenseMessages.DeleteFailed);

            var roomMembers = await _memberRepo.GetMembersByRoomId(expense.RoomId, userId);

            _rateLimitService.IncrementDailyDeleteLimit(userId);
            _cacheService.ClearCachesOnDelete(expense.RoomId, expense.Date, roomMembers.Select(m => m.ApplicationUserId).Append(userId));

            return ApiResponse.SuccessRes(ExpenseMessages.SuccessDelete);
        }

        public async Task<IReadOnlyList<string>> GetExpenseMonthsByUserId(CancellationToken ct = default)
        {
            return await _expenseRepo.GetExpenseMonthsByUserId(_currentUser.UserId!, ct);
        }

        public async Task<ApiResponse> GetRoomExpensesForApi(
            int roomId,
            string? monthReq,
            bool includeRoomInfo = true,
            int? page = null,
            int? pageSize = null,
            CancellationToken ct = default)
        {
            string? userId = _currentUser.UserId;
            var membership = await _memberRepo.GetMembershipByRoomAndUserAsync(roomId, userId, ct);
            if (membership == null)
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            DateTime? maxMonthExclusive = membership.LeftDate.HasValue
                ? new DateTime(membership.LeftDate.Value.Year, membership.LeftDate.Value.Month, 1).AddMonths(1)
                : null;

            DateTime currentExpenseMonth;
            if (string.IsNullOrEmpty(monthReq))
            {
                currentExpenseMonth = await _expenseRepo.GetLatestExpenseDateAsync(roomId, maxMonthExclusive, ct)
                    ?? (membership.LeftDate ?? DateTimeProvider.NowIST);
            }
            else if (!DateTimeParser.ParseMonthYear(monthReq, out currentExpenseMonth))
            {
                return ApiResponse.Fail(ExpenseMessages.InvalidMonthFormat);
            }

            if (maxMonthExclusive.HasValue && currentExpenseMonth >= maxMonthExclusive.Value)
                return ApiResponse.Fail("You can only view months up to your removal date.");

            if (_cacheService.TryGetRoomLedger(roomId, userId!, currentExpenseMonth, out var cachedLedger) && cachedLedger != null)
            {
                return ApiResponse<RoomExpenseResponse>.SuccessRes(
                    PaginateLedger(cachedLedger, page, pageSize),
                    ExpenseMessages.SuccessFetch);
            }

            long epoch = _cacheService.GetRoomLedgerEpoch(roomId, userId!, currentExpenseMonth);

            var expenses = await _expenseRepo.GetMonthlyExpenses(roomId, currentExpenseMonth, ct);
            var settlements = await _settlementRepo.GetMonthlySettlements(roomId, currentExpenseMonth, ct);
            var allMembers = await _memberRepo.GetMembersByRoomId(roomId, userId, ct);
            var isSettled = await _settlementRepo.IsMonthSettledForRoomAsync(roomId, currentExpenseMonth, ct);

            var startOfMonth = new DateTime(currentExpenseMonth.Year, currentExpenseMonth.Month, 1);
            var endOfMonth = startOfMonth.AddMonths(1);

            var monthMembers = allMembers.Where(m =>
                (m.JoinedDate.Date < endOfMonth.Date && (m.LeftDate == null || m.LeftDate.Value.Date >= startOfMonth.Date)) ||
                expenses.Any(e => e.PayerId == m.MemberId || (e.Splits != null && e.Splits.Any(s => s.MemberId == m.MemberId))) ||
                settlements.Any(s => s.MemberId == m.MemberId || s.PaidToMemberId == m.MemberId)
            ).ToList();

            var mappedExpenses = _mapper.MapToExpenseDetailResponses(expenses, userId!, isSettled);
            if (membership.LeftDate.HasValue)
            {
                foreach (var mapped in mappedExpenses)
                {
                    mapped.IsEditShow = false;
                }
            }

            var response = new RoomExpenseResponse
            {
                RoomId = roomId,
                TotalMonthlyExpense = expenses.Sum(e => e.Amount),
                SelectedMonth = $"{currentExpenseMonth.Year:D4}-{currentExpenseMonth.Month:D2}",
                TotalCount = mappedExpenses.Count,
                Expenses = mappedExpenses
            };

            response.MembersSummary = _calculatorService.CalculateMemberExpenseSummary(
                expenses,
                settlements.ToList(),
                monthMembers,
                userId);

            if (allMembers.Count > 0)
            {
                var roomHeader = await _roomRepo.GetRoomHeaderInfoAsync(roomId, ct);
                response.CreatedByUserId = roomHeader?.CreatedByUserId;
                response.RoomName = roomHeader?.Name ?? string.Empty;
                response.AvailableMonths = (await _expenseRepo.GetExpenseMonths(roomId, maxMonthExclusive, ct)).ToList();
            }

            _cacheService.SetRoomLedger(roomId, userId!, currentExpenseMonth, response, epoch);

            return ApiResponse<RoomExpenseResponse>.SuccessRes(
                PaginateLedger(response, page, pageSize),
                ExpenseMessages.SuccessFetch);
        }

        public async Task<ApiResponse> GetMonthlyExpensesTrend(int roomId, string month, CancellationToken ct = default)
        {
            if (!await IsCurrentUserMemberOfRoomAsync(roomId, ct))
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            if (!DateTimeParser.ParseMonthYear(month, out var targetMonth))
                return ApiResponse.Fail(ExpenseMessages.InvalidMonthFormat);

            if (_cacheService.TryGetMonthlyTrend(roomId, targetMonth, out var cachedResponse))
                return ApiResponse<MonthlyExpensesTrendResponse>.SuccessRes(cachedResponse!, ExpenseMessages.SuccessFetch);

            long epoch = _cacheService.GetMonthlyTrendEpoch(roomId, targetMonth);

            var (memberDtos, categoryDtos, topSpendsDtos) = await _expenseRepo.GetMonthlyExpensesTrendAsync(roomId, targetMonth);

            if (memberDtos.Count == 0 && categoryDtos.Count == 0 && topSpendsDtos.Count == 0)
                return ApiResponse.Fail(ExpenseMessages.NoTrendData);

            var response = new MonthlyExpensesTrendResponse
            {
                Months = new List<string> { targetMonth.ToString("MMMM yyyy") },
                Members = memberDtos.Select(m => new MemberExpenses { Name = m.Name, MonthlyExpenses = new List<decimal> { m.TotalExpense } }).ToList(),
                CategoryExpenses = categoryDtos.Select(c => new CategoryMonthlyExpense { CategoryName = c.Category, MonthlyTotals = new List<decimal> { c.TotalAmount }, IconName = CategoryMapper.GetIconForCategory(c.Category) }).ToList(),
                TopSpends = topSpendsDtos.Select(t => new TopSpend { CategoryName = t.Category, MonthlyTotals = new List<decimal> { t.TotalAmount }, TotalAmount = t.TotalAmount, IconName = CategoryMapper.GetIconForCategory(t.Category) }).ToList()
            };

            _cacheService.SetMonthlyTrend(roomId, targetMonth, response, epoch);
            return ApiResponse<MonthlyExpensesTrendResponse>.SuccessRes(response, ExpenseMessages.SuccessFetch);
        }

        public async Task<ApiResponse> GetSettlementDetails(int roomId, int memberId, string month, CancellationToken ct = default)
        {
            if (!DateTimeParser.ParseMonthYear(month, out var targetMonth))
                return ApiResponse.Fail(ExpenseMessages.InvalidMonthFormat);

            if (roomId <= 0 || !await _roomRepo.IsValidRoomAsync(roomId, ct))
                return ApiResponse.Fail(ExpenseMessages.InvalidRoomId);

            var allMembers = await _memberRepo.GetMembersByRoomId(roomId, _currentUser.UserId, ct);
            if (allMembers.Count == 0)
                return ApiResponse.Fail(ExpenseMessages.NoMembersFound);

            var currentMember = allMembers.FirstOrDefault(m => m.ApplicationUserId == _currentUser.UserId && !m.IsPending);
            if (currentMember == null)
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            if (currentMember.LeftDate.HasValue)
            {
                var maxMonthExclusive = new DateTime(currentMember.LeftDate.Value.Year, currentMember.LeftDate.Value.Month, 1).AddMonths(1);
                if (targetMonth >= maxMonthExclusive)
                    return ApiResponse.Fail("You can only view settlements up to your removal date.");
            }

            var expenses = await _expenseRepo.GetMonthlyExpenses(roomId, targetMonth, ct);
            var settlements = await _settlementRepo.GetMonthlySettlements(roomId, targetMonth, ct);

            if (expenses.Count == 0 && settlements.Count == 0)
                return ApiResponse.Fail(ExpenseMessages.NoSettlementData);

            var startOfMonth = new DateTime(targetMonth.Year, targetMonth.Month, 1);
            var endOfMonth = startOfMonth.AddMonths(1);

            var monthMembers = allMembers.Where(m =>
                (m.JoinedDate.Date < endOfMonth.Date && (m.LeftDate == null || m.LeftDate.Value.Date >= startOfMonth.Date)) ||
                expenses.Any(e => e.PayerId == m.MemberId || (e.Splits != null && e.Splits.Any(s => s.MemberId == m.MemberId))) ||
                settlements.Any(s => s.MemberId == m.MemberId || s.PaidToMemberId == m.MemberId)
            ).ToList();

            var memberSummaries = _calculatorService.CalculateMemberExpenseSummary(
                expenses,
                settlements.ToList(),
                monthMembers,
                _currentUser.UserId);

            var balancesDict = memberSummaries.ToDictionary(m => m.MemberId, m => m.NetBalance);

            var settlementDetails = _calculatorService.ComputeSettlementsForMember(balancesDict, monthMembers, memberId);

            return ApiResponse<SettlementData>.SuccessRes(new SettlementData
            {
                NetBalance = balancesDict.GetValueOrDefault(memberId, 0m),
                Settlements = settlementDetails
            }, ExpenseMessages.SuccessFetch);
        }

        public async Task<ApiResponse> GetUserExpensesForApi(string month, CancellationToken ct = default)
        {
            var targetMonth = ParseTargetMonth(month);
            var userId = _currentUser.UserId;

            if (string.IsNullOrEmpty(userId))
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            if (_cacheService.TryGetUserExpenses(userId, targetMonth, out var cachedExpenses))
                return ApiResponse<List<UserExpenseResponse>>.SuccessRes(cachedExpenses!, ExpenseMessages.SuccessFetch);

            long epoch = _cacheService.GetUserExpensesEpoch(userId, targetMonth);

            var expenses = await _expenseRepo.GetUserExpenses(userId, targetMonth, ct);
            if (expenses.Count == 0)
                return ApiResponse.Fail(ExpenseMessages.ExpenseNotFound);

            var response = _mapper.MapToUserExpenseResponses(expenses);

            _cacheService.SetUserExpenses(userId, targetMonth, response, epoch);
            return ApiResponse<List<UserExpenseResponse>>.SuccessRes(response, ExpenseMessages.SuccessFetch);
        }

        public async Task<ApiResponse> GetDashboardAnalyticsAsync(
            int roomId,
            string range = "6m",
            bool summaryOnly = false,
            CancellationToken ct = default)
        {
            var userId = _currentUser.UserId;
            if (roomId <= 0 || string.IsNullOrEmpty(userId))
                return ApiResponse.Fail(ExpenseMessages.InvalidRoomId);

            var allMembers = await _memberRepo.GetMembersByRoomId(roomId, userId, ct);
            var currentMember = allMembers.FirstOrDefault(m => m.ApplicationUserId == userId && !m.IsPending);
            if (currentMember == null)
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            var (normalizedRange, monthCount, periodLabel) = (range ?? "6m").Trim().ToLowerInvariant() switch
            {
                "9m" or "9" => ("9m", 9, "Last 9 Months"),
                "1y" or "12m" or "12" or "1" => ("1y", 12, "Last 1 Year"),
                _ => ("6m", 6, "Last 6 Months")
            };

            if (_cacheService.TryGetDashboardAnalytics(roomId, userId, normalizedRange, summaryOnly, out var cachedAnalytics) && cachedAnalytics != null)
            {
                return ApiResponse<DashboardAnalyticsResponse>.SuccessRes(cachedAnalytics, ExpenseMessages.SuccessFetch);
            }

            long epoch = _cacheService.GetDashboardAnalyticsEpoch(roomId, userId, normalizedRange, summaryOnly);

            var todayIst = DateTimeProvider.NowIST;
            var currentMonthStart = new DateTime(todayIst.Year, todayIst.Month, 1);
            var currentStart = currentMonthStart.AddMonths(-(monthCount - 1));
            var endExclusive = currentMonthStart.AddMonths(1);
            if (currentMember.LeftDate.HasValue)
            {
                var maxMonthExclusive = new DateTime(currentMember.LeftDate.Value.Year, currentMember.LeftDate.Value.Month, 1).AddMonths(1);
                if (maxMonthExclusive < endExclusive)
                    endExclusive = maxMonthExclusive;
            }
            var prevStart = currentStart.AddMonths(-monthCount);

            var currentExpenses = endExclusive > currentStart
                ? (await _expenseRepo.GetRoomExpensesInRangeAsync(roomId, currentStart, endExclusive, ct)).ToList()
                : new List<Expense>();
            var prevEndExclusive = currentStart < endExclusive ? currentStart : endExclusive;
            decimal previousTotal = prevEndExclusive > prevStart
                ? await _expenseRepo.GetRoomTotalInRangeAsync(roomId, prevStart, prevEndExclusive, ct)
                : 0m;

            decimal totalSpent = currentExpenses.Sum(e => e.Amount);
            decimal? percentageChange = previousTotal > 0
                ? Math.Round(((totalSpent - previousTotal) / previousTotal) * 100m, 1)
                : null;

            var trend = BuildTrendPoints(currentExpenses, currentStart, todayIst, monthCount, currentMember.MemberId);
            var members = BuildMemberBreakdown(currentExpenses, allMembers, currentMember.MemberId);

            var yourMemberStat = members.FirstOrDefault(m => m.IsCurrentUser);
            decimal yourTotalPaid = yourMemberStat?.TotalPaid ?? 0m;
            decimal yourTotalShare = yourMemberStat?.FairShare ?? 0m;

            var peakBucket = trend.Where(t => t.Total > 0).OrderByDescending(t => t.Total).FirstOrDefault();
            decimal divisor = monthCount;

            var categories = summaryOnly
                ? new List<DashboardCategoryVM>()
                : BuildCategoryBreakdown(currentExpenses, totalSpent);

            var recentExpenses = summaryOnly
                ? new List<DashboardRecentExpenseVM>()
                : currentExpenses
                    .Take(8)
                    .Select(e => new DashboardRecentExpenseVM
                    {
                        ExpenseId = e.ExpenseId,
                        Item = e.Item ?? string.Empty,
                        Category = string.IsNullOrWhiteSpace(e.Category) ? "General" : e.Category!,
                        IconName = CategoryMapper.GetIconForCategory(e.Category ?? string.Empty),
                        Amount = e.Amount,
                        Date = e.Date,
                        PayerName = e.Member?.Name ?? "Unknown",
                        SplitType = e.SplitType.ToString()
                    })
                    .ToList();

            var roomName = (await _roomRepo.GetRoomNameAsync(roomId, ct)) ?? string.Empty;

            var response = new DashboardAnalyticsResponse
            {
                RoomId = roomId,
                RoomName = roomName,
                Range = normalizedRange,
                PeriodLabel = periodLabel,
                TotalSpent = Math.Round(totalSpent, 2),
                PreviousPeriodTotal = Math.Round(previousTotal, 2),
                PercentageChange = percentageChange,
                YourTotalPaid = Math.Round(yourTotalPaid, 2),
                YourTotalShare = Math.Round(yourTotalShare, 2),
                YourPeriodNet = Math.Round(yourTotalPaid - yourTotalShare, 2),
                ExpenseCount = currentExpenses.Count,
                AverageSpend = Math.Round(totalSpent / divisor, 2),
                PeakPeriodLabel = peakBucket?.TooltipLabel ?? string.Empty,
                PeakPeriodAmount = peakBucket?.Total ?? 0m,
                Trend = trend,
                Categories = categories,
                Members = summaryOnly ? new List<DashboardMemberVM>() : members,
                RecentExpenses = recentExpenses
            };

            _cacheService.SetDashboardAnalytics(roomId, userId, normalizedRange, summaryOnly, response, epoch);

            return ApiResponse<DashboardAnalyticsResponse>.SuccessRes(response, ExpenseMessages.SuccessFetch);
        }

        private static List<DashboardTrendPointVM> BuildTrendPoints(
            List<Expense> expenses,
            DateTime currentStart,
            DateTime todayIst,
            int monthCount,
            int currentMemberId)
        {
            var points = new List<DashboardTrendPointVM>(monthCount);
            bool spansMultipleYears = currentStart.Year != todayIst.Year;
            var groupedMonths = expenses
                .GroupBy(e => (e.Date.Year, e.Date.Month))
                .ToDictionary(g => g.Key, g => g.ToList());

            for (int i = 0; i < monthCount; i++)
            {
                var monthDate = currentStart.AddMonths(i);
                groupedMonths.TryGetValue((monthDate.Year, monthDate.Month), out var monthExpenses);
                points.Add(new DashboardTrendPointVM
                {
                    Label = spansMultipleYears
                        ? monthDate.ToString("MMM ''yy", CultureInfo.InvariantCulture)
                        : monthDate.ToString("MMM", CultureInfo.InvariantCulture),
                    TooltipLabel = monthDate.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
                    Total = monthExpenses?.Sum(e => e.Amount) ?? 0m,
                    YourPaid = monthExpenses?.Where(e => e.MemberId == currentMemberId).Sum(e => e.Amount) ?? 0m,
                    ExpenseCount = monthExpenses?.Count ?? 0
                });
            }

            return points;
        }

        private static List<DashboardCategoryVM> BuildCategoryBreakdown(List<Expense> expenses, decimal totalSpent)
        {
            if (expenses.Count == 0)
                return new List<DashboardCategoryVM>();

            return expenses
                .GroupBy(e => string.IsNullOrWhiteSpace(e.Category) ? "General" : e.Category!.Trim())
                .Select(g =>
                {
                    decimal catTotal = g.Sum(e => e.Amount);
                    return new DashboardCategoryVM
                    {
                        CategoryName = g.Key,
                        TotalAmount = Math.Round(catTotal, 2),
                        Percentage = totalSpent > 0 ? Math.Round((catTotal / totalSpent) * 100m, 1) : 0m,
                        Count = g.Count(),
                        IconName = CategoryMapper.GetIconForCategory(g.Key)
                    };
                })
                .OrderByDescending(c => c.TotalAmount)
                .ToList();
        }

        private static List<DashboardMemberVM> BuildMemberBreakdown(
            List<Expense> expenses,
            IReadOnlyList<Member> allMembers,
            int currentMemberId)
        {
            var paidByMember = new Dictionary<int, decimal>();
            var countByMember = new Dictionary<int, int>();
            var fairShareByMember = new Dictionary<int, decimal>();

            foreach (var m in allMembers)
            {
                paidByMember[m.MemberId] = 0m;
                countByMember[m.MemberId] = 0;
                fairShareByMember[m.MemberId] = 0m;
            }

            foreach (var exp in expenses)
            {
                paidByMember[exp.MemberId] = paidByMember.GetValueOrDefault(exp.MemberId) + exp.Amount;
                countByMember[exp.MemberId] = countByMember.GetValueOrDefault(exp.MemberId) + 1;

                if (exp.ExpenseSplits != null && exp.ExpenseSplits.Count > 0)
                {
                    foreach (var split in exp.ExpenseSplits)
                    {
                        fairShareByMember[split.MemberId] = fairShareByMember.GetValueOrDefault(split.MemberId) + split.OwedAmount;
                    }
                }
                else
                {
                    var eligible = ResolveEligibleMembers(allMembers, exp.Date);

                    int count = eligible.Count;
                    if (count > 0)
                    {
                        decimal equalShare = Math.Round(exp.Amount / count, 2);
                        decimal remainder = exp.Amount - (equalShare * count);
                        for (int i = 0; i < count; i++)
                        {
                            int mId = eligible[i].MemberId;
                            fairShareByMember[mId] = fairShareByMember.GetValueOrDefault(mId) + equalShare + (i == 0 ? remainder : 0m);
                        }
                    }
                }
            }

            return allMembers
                .Where(m => !m.IsPending || paidByMember.GetValueOrDefault(m.MemberId) > 0 || fairShareByMember.GetValueOrDefault(m.MemberId) > 0)
                .Select(m =>
                {
                    decimal paid = Math.Round(paidByMember.GetValueOrDefault(m.MemberId), 2);
                    decimal share = Math.Round(fairShareByMember.GetValueOrDefault(m.MemberId), 2);
                    return new DashboardMemberVM
                    {
                        MemberId = m.MemberId,
                        MemberName = m.Name ?? "Member",
                        TotalPaid = paid,
                        FairShare = share,
                        NetAmount = Math.Round(paid - share, 2),
                        ExpenseCount = countByMember.GetValueOrDefault(m.MemberId),
                        IsCurrentUser = m.MemberId == currentMemberId
                    };
                })
                .OrderByDescending(m => m.TotalPaid)
                .ThenBy(m => m.MemberName)
                .ToList();
        }

        private static List<Member> ResolveEligibleMembers(IReadOnlyList<Member> roomMembers, DateTime expenseDate)
        {
            var eligibleMembers = roomMembers.Where(m =>
                !m.IsPending &&
                m.JoinedDate.Date <= expenseDate.Date &&
                (m.LeftDate == null || m.LeftDate.Value.Date >= expenseDate.Date)
            ).ToList();

            if (eligibleMembers.Count == 0)
                eligibleMembers = roomMembers.Where(m => !m.IsPending).ToList();

            if (eligibleMembers.Count == 0)
                eligibleMembers = roomMembers.ToList();

            return eligibleMembers;
        }

        private static List<ExpenseSplit> BuildEqualSplits(
            decimal totalAmount,
            IReadOnlyList<Member> eligibleMembers,
            IReadOnlyCollection<ExpenseSplitDto>? requestedSplits,
            int expenseId = 0)
        {
            var selectedEligible = (requestedSplits != null && requestedSplits.Count > 0)
                ? eligibleMembers.Where(m => requestedSplits.Any(s => s.MemberId == m.MemberId)).ToList()
                : eligibleMembers.ToList();

            if (selectedEligible.Count == 0)
                selectedEligible = eligibleMembers.ToList();

            var splits = new List<ExpenseSplit>(selectedEligible.Count);
            if (selectedEligible.Count == 0)
                return splits;

            decimal baseShare = Math.Round(totalAmount / selectedEligible.Count, 2);
            decimal remainder = totalAmount - (baseShare * selectedEligible.Count);
            decimal percentage = Math.Round(100m / selectedEligible.Count, 2);

            for (int i = 0; i < selectedEligible.Count; i++)
            {
                splits.Add(new ExpenseSplit
                {
                    ExpenseId = expenseId,
                    MemberId = selectedEligible[i].MemberId,
                    OwedAmount = baseShare + (i == 0 ? remainder : 0m),
                    Percentage = percentage,
                    Shares = 1
                });
            }

            return splits;
        }

        private static RoomExpenseResponse PaginateLedger(RoomExpenseResponse source, int? page, int? pageSize)
        {
            if (!page.HasValue && !pageSize.HasValue)
                return source;

            int resolvedPage = Math.Max(1, page ?? 1);
            int resolvedSize = Math.Clamp(pageSize ?? 50, 1, 200);
            int skip = (resolvedPage - 1) * resolvedSize;

            var pagedItems = source.Expenses.Skip(skip).Take(resolvedSize).ToList();

            return new RoomExpenseResponse
            {
                RoomId = source.RoomId,
                RoomName = source.RoomName,
                AvailableMonths = source.AvailableMonths,
                SelectedMonth = source.SelectedMonth,
                TotalMonthlyExpense = source.TotalMonthlyExpense,
                CreatedByUserId = source.CreatedByUserId,
                TotalCount = source.Expenses.Count,
                Page = resolvedPage,
                PageSize = resolvedSize,
                HasMore = skip + pagedItems.Count < source.Expenses.Count,
                MembersSummary = source.MembersSummary,
                Expenses = pagedItems
            };
        }

        private async Task<bool> IsCurrentUserMemberOfRoomAsync(int roomId, CancellationToken ct = default)
        {
            return roomId > 0
                && !string.IsNullOrEmpty(_currentUser.UserId)
                && await _memberRepo.GetMemberIdAsync(_currentUser.UserId, roomId, ct) > 0;
        }

        private DateTime ParseTargetMonth(string? month)
        {
            if (string.IsNullOrEmpty(month)) return new DateTime(DateTimeProvider.NowIST.Year, DateTimeProvider.NowIST.Month, 1);
            if (!DateTimeParser.ParseMonthYear(month, out var targetMonth)) throw new ArgumentException(ExpenseMessages.InvalidMonthFormat);
            return targetMonth;
        }

        public async Task<ApiResponse<ExportFileResult>> ExportRoomReportAsync(
            int roomId,
            string? month,
            string format,
            CancellationToken ct = default)
        {
            string? userId = _currentUser.UserId;
            var membership = await _memberRepo.GetMembershipByRoomAndUserAsync(roomId, userId, ct);
            if (membership == null)
                return ApiResponse<ExportFileResult>.Fail(null, ExpenseMessages.MemberNotFound);

            DateTime? maxMonthExclusive = membership.LeftDate.HasValue
                ? new DateTime(membership.LeftDate.Value.Year, membership.LeftDate.Value.Month, 1).AddMonths(1)
                : null;

            string normalizedFormat = (format ?? "csv").Trim().ToLowerInvariant();
            if (normalizedFormat != "csv" && normalizedFormat != "pdf")
                return ApiResponse<ExportFileResult>.Fail(null, "Unsupported export format. Use 'pdf' or 'csv'.");

            DateTime targetMonth;
            if (string.IsNullOrWhiteSpace(month))
            {
                targetMonth = await _expenseRepo.GetLatestExpenseDateAsync(roomId, maxMonthExclusive, ct)
                    ?? (membership.LeftDate ?? DateTimeProvider.NowIST);
            }
            else if (!DateTimeParser.ParseMonthYear(month, out targetMonth))
            {
                return ApiResponse<ExportFileResult>.Fail(null, ExpenseMessages.InvalidMonthFormat);
            }

            if (maxMonthExclusive.HasValue && targetMonth >= maxMonthExclusive.Value)
                return ApiResponse<ExportFileResult>.Fail(null, "You can only export reports up to your removal date.");

            string roomName = await _roomRepo.GetRoomNameAsync(roomId, ct) ?? $"Room_{roomId}";
            var expenses = await _expenseRepo.GetMonthlyExpenses(roomId, targetMonth, ct);
            var settlements = await _settlementRepo.GetMonthlySettlements(roomId, targetMonth, ct);
            var allMembers = await _memberRepo.GetMembersByRoomId(roomId, userId, ct);

            var startOfMonth = new DateTime(targetMonth.Year, targetMonth.Month, 1);
            var endOfMonth = startOfMonth.AddMonths(1);

            var monthMembers = allMembers.Where(m =>
                (m.JoinedDate.Date < endOfMonth.Date && (m.LeftDate == null || m.LeftDate.Value.Date >= startOfMonth.Date)) ||
                expenses.Any(e => e.PayerId == m.MemberId || (e.Splits != null && e.Splits.Any(s => s.MemberId == m.MemberId))) ||
                settlements.Any(s => s.MemberId == m.MemberId || s.PaidToMemberId == m.MemberId)
            ).ToList();

            var memberSummaries = _calculatorService.CalculateMemberExpenseSummary(
                expenses,
                settlements.ToList(),
                monthMembers,
                userId);

            var memberNames = allMembers.ToDictionary(m => m.MemberId, m => m.Name ?? "Member");
            string monthLabel = targetMonth.ToString("yyyy-MMM", CultureInfo.InvariantCulture);
            string safeRoom = string.Concat(roomName.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_')).Trim('_');
            if (string.IsNullOrEmpty(safeRoom)) safeRoom = $"Room_{roomId}";

            if (normalizedFormat == "csv")
            {
                byte[] csvBytes = BuildRoomCsvReport(roomName, monthLabel, expenses, settlements, memberSummaries, memberNames);
                return ApiResponse<ExportFileResult>.SuccessRes(new ExportFileResult
                {
                    Content = csvBytes,
                    ContentType = "text/csv; charset=utf-8",
                    FileName = $"{safeRoom}_{monthLabel}.csv"
                }, "CSV report generated successfully.");
            }

            byte[] pdfBytes = BuildRoomPdfReport(roomName, monthLabel, expenses, settlements, memberSummaries, memberNames);
            return ApiResponse<ExportFileResult>.SuccessRes(new ExportFileResult
            {
                Content = pdfBytes,
                ContentType = "application/pdf",
                FileName = $"{safeRoom}_{monthLabel}.pdf"
            }, "PDF report generated successfully.");
        }

        private static byte[] BuildRoomCsvReport(
            string roomName,
            string monthLabel,
            IReadOnlyList<ExpenseRecordDto> expenses,
            IReadOnlyList<Settlement> settlements,
            List<MemberExpenseSummary> memberSummaries,
            Dictionary<int, string> memberNames)
        {
            var sb = new System.Text.StringBuilder();
            decimal totalSpend = expenses.Sum(e => e.Amount);

            sb.AppendLine($"Room,{EscapeCsv(roomName)}");
            sb.AppendLine($"Month,{EscapeCsv(monthLabel)}");
            sb.AppendLine($"Total Spend,{totalSpend.ToString("F2", CultureInfo.InvariantCulture)}");
            sb.AppendLine();

            sb.AppendLine("Member Balances");
            sb.AppendLine("Member,Paid,Received,Settled Paid,Net Balance");
            foreach (var ms in memberSummaries)
            {
                sb.AppendLine(string.Join(",",
                    EscapeCsv(ms.MemberName),
                    ms.TotalMemberExpense.ToString("F2", CultureInfo.InvariantCulture),
                    ms.AmountReceived.ToString("F2", CultureInfo.InvariantCulture),
                    ms.AmountPaid.ToString("F2", CultureInfo.InvariantCulture),
                    ms.NetBalance.ToString("F2", CultureInfo.InvariantCulture)));
            }

            sb.AppendLine();
            sb.AppendLine("Expenses");
            sb.AppendLine("Date,Item,Category,Paid By,Amount,Split Type");
            foreach (var exp in expenses.OrderBy(e => e.Date))
            {
                sb.AppendLine(string.Join(",",
                    exp.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    EscapeCsv(exp.Item ?? string.Empty),
                    EscapeCsv(exp.Category ?? "General"),
                    EscapeCsv(exp.PayerName ?? "Member"),
                    exp.Amount.ToString("F2", CultureInfo.InvariantCulture),
                    ((SplitType)exp.SplitType).ToString()));
            }

            if (settlements.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Settlements");
                sb.AppendLine("Date,From,To,Amount");
                foreach (var s in settlements.OrderBy(s => s.SettlementDate))
                {
                    sb.AppendLine(string.Join(",",
                        s.SettlementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        EscapeCsv(memberNames.GetValueOrDefault(s.MemberId, "Member")),
                        EscapeCsv(memberNames.GetValueOrDefault(s.PaidToMemberId, "Member")),
                        s.Amount.ToString("F2", CultureInfo.InvariantCulture)));
                }
            }

            return System.Text.Encoding.UTF8.GetPreamble()
                .Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString()))
                .ToArray();
        }

        private static string EscapeCsv(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            // Neutralize spreadsheet formula injection when opened in Excel
            if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            {
                value = "'" + value;
            }

            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        private static byte[] BuildRoomPdfReport(
            string roomName,
            string monthLabel,
            IReadOnlyList<ExpenseRecordDto> expenses,
            IReadOnlyList<Settlement> settlements,
            List<MemberExpenseSummary> memberSummaries,
            Dictionary<int, string> memberNames)
        {
            QuestPDF.Settings.License = LicenseType.Community;
            decimal totalSpend = expenses.Sum(e => e.Amount);

            using var ms = new System.IO.MemoryStream();
            Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Margin(36);
                    page.DefaultTextStyle(x => x.FontSize(10));

                    page.Header().Column(col =>
                    {
                        col.Item().Text($"{roomName} — Expense Report ({monthLabel})").FontSize(16).Bold();
                        col.Item().Text($"Total Group Spend: INR {totalSpend:N2}  |  Transactions: {expenses.Count}").FontSize(10).FontColor(Colors.Grey.Darken1);
                    });

                    page.Content().PaddingVertical(12).Column(col =>
                    {
                        col.Spacing(14);

                        col.Item().Text("Member Balances").FontSize(12).Bold();
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.RelativeColumn(2);
                                columns.RelativeColumn(1);
                                columns.RelativeColumn(1);
                                columns.RelativeColumn(1);
                            });

                            table.Header(h =>
                            {
                                h.Cell().Element(CellStyle).Text("Member").Bold();
                                h.Cell().Element(CellStyle).Text("Paid").Bold();
                                h.Cell().Element(CellStyle).Text("Settled Net").Bold();
                                h.Cell().Element(CellStyle).Text("Balance").Bold();
                            });

                            foreach (var m in memberSummaries)
                            {
                                table.Cell().Element(CellStyle).Text(m.MemberName);
                                table.Cell().Element(CellStyle).Text($"{m.TotalMemberExpense:N2}");
                                table.Cell().Element(CellStyle).Text($"{m.AmountPaid - m.AmountReceived:N2}");
                                table.Cell().Element(CellStyle).Text($"{m.NetBalance:N2}");
                            }
                        });

                        col.Item().Text("Expenses").FontSize(12).Bold();
                        if (expenses.Count == 0)
                        {
                            col.Item().Text("No expenses recorded for this month.").FontColor(Colors.Grey.Darken1);
                        }
                        else
                        {
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(columns =>
                                {
                                    columns.ConstantColumn(75);
                                    columns.RelativeColumn(2);
                                    columns.RelativeColumn(1);
                                    columns.RelativeColumn(1);
                                    columns.ConstantColumn(75);
                                });

                                table.Header(h =>
                                {
                                    h.Cell().Element(CellStyle).Text("Date").Bold();
                                    h.Cell().Element(CellStyle).Text("Item").Bold();
                                    h.Cell().Element(CellStyle).Text("Category").Bold();
                                    h.Cell().Element(CellStyle).Text("Paid By").Bold();
                                    h.Cell().Element(CellStyle).Text("Amount").Bold();
                                });

                                foreach (var exp in expenses.OrderBy(e => e.Date))
                                {
                                    table.Cell().Element(CellStyle).Text(exp.Date.ToString("dd MMM yy", CultureInfo.InvariantCulture));
                                    table.Cell().Element(CellStyle).Text(exp.Item ?? string.Empty);
                                    table.Cell().Element(CellStyle).Text(exp.Category ?? "General");
                                    table.Cell().Element(CellStyle).Text(exp.PayerName ?? "Member");
                                    table.Cell().Element(CellStyle).Text($"{exp.Amount:N2}");
                                }
                            });
                        }

                        if (settlements.Count > 0)
                        {
                            col.Item().Text("Settlements").FontSize(12).Bold();
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(columns =>
                                {
                                    columns.ConstantColumn(80);
                                    columns.RelativeColumn(1);
                                    columns.RelativeColumn(1);
                                    columns.ConstantColumn(80);
                                });

                                table.Header(h =>
                                {
                                    h.Cell().Element(CellStyle).Text("Date").Bold();
                                    h.Cell().Element(CellStyle).Text("From").Bold();
                                    h.Cell().Element(CellStyle).Text("To").Bold();
                                    h.Cell().Element(CellStyle).Text("Amount").Bold();
                                });

                                foreach (var s in settlements.OrderBy(s => s.SettlementDate))
                                {
                                    table.Cell().Element(CellStyle).Text(s.SettlementDate.ToString("dd MMM yy", CultureInfo.InvariantCulture));
                                    table.Cell().Element(CellStyle).Text(memberNames.GetValueOrDefault(s.MemberId, "Member"));
                                    table.Cell().Element(CellStyle).Text(memberNames.GetValueOrDefault(s.PaidToMemberId, "Member"));
                                    table.Cell().Element(CellStyle).Text($"{s.Amount:N2}");
                                }
                            });
                        }
                    });

                    page.Footer().AlignCenter().Text($"Generated on {DateTimeProvider.NowIST:dd MMM yyyy HH:mm} IST").FontSize(9).FontColor(Colors.Grey.Darken1);
                });
            })
            .GeneratePdf(ms);

            return ms.ToArray();

            static QuestPDF.Infrastructure.IContainer CellStyle(QuestPDF.Infrastructure.IContainer container)
                => container.Padding(5).Border(1).BorderColor(Colors.Grey.Lighten2);
        }
    }
}