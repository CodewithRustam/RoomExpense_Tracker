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
            if (member == null || member.ApplicationUserId != userId)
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

        public async Task<IReadOnlyList<string>> GetExpenseMonthsByUserId()
        {
            return await _expenseRepo.GetExpenseMonthsByUserId(_currentUser.UserId!);
        }

        public async Task<ApiResponse> GetRoomExpensesForApi(int roomId, string? monthReq, bool includeRoomInfo = true)
        {
            if (!await IsCurrentUserMemberOfRoomAsync(roomId))
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            DateTime currentExpenseMonth;
            if (string.IsNullOrEmpty(monthReq))
            {
                currentExpenseMonth = await _expenseRepo.GetLatestExpenseDateAsync(roomId) ?? DateTimeProvider.NowIST;
            }
            else if (!DateTimeParser.ParseMonthYear(monthReq, out currentExpenseMonth))
            {
                return ApiResponse.Fail(ExpenseMessages.InvalidMonthFormat);
            }

            var expenses = await _expenseRepo.GetMonthlyExpenses(roomId, currentExpenseMonth);
            var settlements = await _settlementRepo.GetMonthlySettlements(roomId, currentExpenseMonth);
            var allMembers = await _memberRepo.GetMembersByRoomId(roomId, _currentUser.UserId);
            var isSettled = await _settlementRepo.IsMonthSettledForRoomAsync(roomId, currentExpenseMonth);

            var startOfMonth = new DateTime(currentExpenseMonth.Year, currentExpenseMonth.Month, 1);
            var endOfMonth = startOfMonth.AddMonths(1);

            var monthMembers = allMembers.Where(m =>
                (m.JoinedDate.Date < endOfMonth.Date && (m.LeftDate == null || m.LeftDate.Value.Date >= startOfMonth.Date)) ||
                expenses.Any(e => e.PayerId == m.MemberId || (e.Splits != null && e.Splits.Any(s => s.MemberId == m.MemberId))) ||
                settlements.Any(s => s.MemberId == m.MemberId || s.PaidToMemberId == m.MemberId)
            ).ToList();

            var response = new RoomExpenseResponse
            {
                RoomId = roomId,
                TotalMontlyExpense = expenses.Sum(e => e.Amount),
                SelectedMonth = $"{currentExpenseMonth.Year:D4}-{currentExpenseMonth.Month:D2}",
                Expenses = _mapper.MapToExpenseDetailResponses(expenses, _currentUser.UserId!, isSettled)
            };

            response.MembersSummary = _calculatorService.CalculateMemberExpenseSummary(
                expenses,
                settlements.ToList(),
                monthMembers,
                _currentUser.UserId);

            if (includeRoomInfo && allMembers.Count > 0)
            {
                var roomHeader = await _roomRepo.GetRoomHeaderInfoAsync(roomId);
                response.CreatedByUserId = roomHeader?.CreatedByUserId;
                response.RoomName = roomHeader?.Name ?? string.Empty;
                response.AvailableMonths = (await _expenseRepo.GetExpenseMonths(roomId)).ToList();
            }

            return ApiResponse<RoomExpenseResponse>.SuccessRes(response, ExpenseMessages.SuccessFetch);
        }
        public async Task<ApiResponse> GetMonthlyExpensesTrend(int roomId, string month)
        {
            if (!await IsCurrentUserMemberOfRoomAsync(roomId))
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            if (!DateTimeParser.ParseMonthYear(month, out var targetMonth))
                return ApiResponse.Fail(ExpenseMessages.InvalidMonthFormat);

            if (_cacheService.TryGetMonthlyTrend(roomId, targetMonth, out var cachedResponse))
                return ApiResponse<MonthlyExpensesTrendResponse>.SuccessRes(cachedResponse!, ExpenseMessages.SuccessFetch);

            long epoch = _cacheService.GetMonthlyTrendEpoch(roomId, targetMonth);

            var (memberDtos, categoryDtos, topSpendsDtos) = await _expenseRepo.GetMonthlyExpensesTrendAsync(roomId, targetMonth);

            if (memberDtos.Count == 0 && categoryDtos.Count == 0 && topSpendsDtos.Count == 0)
                return ApiResponse.Fail(ExpenseMessages.NoTrendData);

            // This mapping could also be moved to the IExpenseMapper for strict purity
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

        public async Task<ApiResponse> GetSettlementDetails(int roomId, int memberId, string month)
        {
            if (!DateTimeParser.ParseMonthYear(month, out var targetMonth))
                return ApiResponse.Fail(ExpenseMessages.InvalidMonthFormat);

            if (roomId <= 0 || !await _roomRepo.IsValidRoomAsync(roomId))
                return ApiResponse.Fail(ExpenseMessages.InvalidRoomId);

            var allMembers = await _memberRepo.GetMembersByRoomId(roomId, _currentUser.UserId);
            if (allMembers.Count == 0)
                return ApiResponse.Fail(ExpenseMessages.NoMembersFound);

            if (string.IsNullOrEmpty(_currentUser.UserId) || !allMembers.Any(m => m.ApplicationUserId == _currentUser.UserId))
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            var expenses = await _expenseRepo.GetMonthlyExpenses(roomId, targetMonth);
            var settlements = await _settlementRepo.GetMonthlySettlements(roomId, targetMonth);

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

        public async Task<ApiResponse> GetUserExpensesForApi(string month)
        {
            var targetMonth = ParseTargetMonth(month);
            var userId = _currentUser.UserId;

            if (string.IsNullOrEmpty(userId))
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            if (_cacheService.TryGetUserExpenses(userId, targetMonth, out var cachedExpenses))
                return ApiResponse<List<UserExpenseResponse>>.SuccessRes(cachedExpenses!, ExpenseMessages.SuccessFetch);

            long epoch = _cacheService.GetUserExpensesEpoch(userId, targetMonth);

            var expenses = await _expenseRepo.GetUserExpenses(userId, targetMonth);
            if (expenses.Count == 0)
                return ApiResponse.Fail(ExpenseMessages.ExpenseNotFound);

            var response = _mapper.MapToUserExpenseResponses(expenses, userId);

            _cacheService.SetUserExpenses(userId, targetMonth, response, epoch);
            return ApiResponse<List<UserExpenseResponse>>.SuccessRes(response, ExpenseMessages.SuccessFetch);
        }

        public async Task<ApiResponse> GetHomeExpenseTrends(int roomId)
        {
            if (!await IsCurrentUserMemberOfRoomAsync(roomId))
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            var today = DateTimeProvider.NowIST;
            var startDate = new DateTime(today.AddMonths(-5).Year, today.AddMonths(-5).Month, 1);

            var expenses = await _expenseRepo.GetHomeExpenseTrends(roomId, startDate);

            var trendData = expenses.GroupBy(e => (e.Date.Year, e.Date.Month))
                                    .ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

            var finalTrend = new List<MonthlyHomeTrendVM>(6);
            for (int i = -5; i <= 0; i++)
            {
                var targetDate = today.AddMonths(i);
                finalTrend.Add(new MonthlyHomeTrendVM
                {
                    MonthName = targetDate.ToString("MMM"),
                    Total = trendData.GetValueOrDefault((targetDate.Year, targetDate.Month), 0m)
                });
            }

            return ApiResponse<List<MonthlyHomeTrendVM>>.SuccessRes(finalTrend, ExpenseMessages.SuccessFetch);
        }

        public async Task<ApiResponse> GetDashboardAnalyticsAsync(int roomId, string range = "6m")
        {
            var userId = _currentUser.UserId;
            if (roomId <= 0 || !await _roomRepo.IsValidRoomAsync(roomId))
                return ApiResponse.Fail(ExpenseMessages.InvalidRoomId);

            var allMembers = await _memberRepo.GetMembersByRoomId(roomId, userId);
            var currentMember = allMembers.FirstOrDefault(m => m.ApplicationUserId == userId);
            if (currentMember == null)
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            var (normalizedRange, monthCount, periodLabel) = (range ?? "6m").Trim().ToLowerInvariant() switch
            {
                "9m" or "9" => ("9m", 9, "Last 9 Months"),
                "1y" or "12m" or "12" or "1" => ("1y", 12, "Last 1 Year"),
                _ => ("6m", 6, "Last 6 Months")
            };

            var todayIst = DateTimeProvider.NowIST;
            var currentMonthStart = new DateTime(todayIst.Year, todayIst.Month, 1);
            var currentStart = currentMonthStart.AddMonths(-(monthCount - 1));
            var endExclusive = currentMonthStart.AddMonths(1);
            var prevStart = currentStart.AddMonths(-monthCount);

            var allExpenses = await _expenseRepo.GetRoomExpensesInRangeAsync(roomId, prevStart, endExclusive);
            var currentExpenses = allExpenses.Where(e => e.Date >= currentStart && e.Date < endExclusive).ToList();
            var previousExpenses = allExpenses.Where(e => e.Date >= prevStart && e.Date < currentStart).ToList();

            decimal totalSpent = currentExpenses.Sum(e => e.Amount);
            decimal previousTotal = previousExpenses.Sum(e => e.Amount);
            decimal? percentageChange = previousTotal > 0
                ? Math.Round(((totalSpent - previousTotal) / previousTotal) * 100m, 1)
                : null;

            var trend = BuildTrendPoints(currentExpenses, currentStart, todayIst, monthCount, currentMember.MemberId);
            var categories = BuildCategoryBreakdown(currentExpenses, totalSpent);
            var members = BuildMemberBreakdown(currentExpenses, allMembers, currentMember.MemberId);

            var yourMemberStat = members.FirstOrDefault(m => m.IsCurrentUser);
            decimal yourTotalPaid = yourMemberStat?.TotalPaid ?? 0m;
            decimal yourTotalShare = yourMemberStat?.FairShare ?? 0m;

            var peakBucket = trend.Where(t => t.Total > 0).OrderByDescending(t => t.Total).FirstOrDefault();
            decimal divisor = monthCount;

            var recentExpenses = currentExpenses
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

            var roomName = (await _roomRepo.GetRoomNameAsync(roomId)) ?? string.Empty;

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
                Members = members,
                RecentExpenses = recentExpenses
            };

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

        private async Task<bool> IsCurrentUserMemberOfRoomAsync(int roomId)
        {
            return roomId > 0
                && !string.IsNullOrEmpty(_currentUser.UserId)
                && await _memberRepo.GetMemberIdAsync(_currentUser.UserId, roomId) > 0;
        }

        private DateTime ParseTargetMonth(string? month)
        {
            if (string.IsNullOrEmpty(month)) return new DateTime(DateTimeProvider.NowIST.Year, DateTimeProvider.NowIST.Month, 1);
            if (!DateTimeParser.ParseMonthYear(month, out var targetMonth)) throw new ArgumentException(ExpenseMessages.InvalidMonthFormat);
            return targetMonth;
        }
    }
}