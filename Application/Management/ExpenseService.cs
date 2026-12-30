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
            _notificationService.FireAndForgetExpenseNotification(expense, userId, _currentUser.DisplayName ?? _currentUser.UserName ?? "Someone");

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
            _notificationService.FireAndForgetExpenseNotification(existingExpense, _currentUser.UserId!, _currentUser.DisplayName ?? _currentUser.UserName ?? "Someone", isUpdate: true);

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

            var monthMembers = FilterMembersForMonth(allMembers, expenses, settlements, startOfMonth, endOfMonth);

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
                SelectedMonthLabel = currentExpenseMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
                ServerTodayIst = DateTimeProvider.TodayIST.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                CurrentMemberId = membership.MemberId,
                IsCurrentUserRemoved = membership.LeftDate.HasValue,
                CanAddExpense = !membership.LeftDate.HasValue,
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
                response.IsRoomCreator = string.Equals(roomHeader?.CreatedByUserId, userId, StringComparison.Ordinal);
                response.RoomName = roomHeader?.Name ?? string.Empty;
                var availableMonths = (await _expenseRepo.GetExpenseMonths(roomId, maxMonthExclusive, ct)).ToList();
                response.AvailableMonths = availableMonths;
                response.AvailableMonthOptions = availableMonths
                    .Select(code =>
                    {
                        var label = DateTimeParser.ParseMonthYear(code, out var parsed)
                            ? parsed.ToString("MMMM yyyy", CultureInfo.InvariantCulture)
                            : code;
                        return new MonthOptionDto { Code = code, Label = label };
                    })
                    .ToList();
            }

            _cacheService.SetRoomLedger(roomId, userId!, currentExpenseMonth, response, epoch);

            return ApiResponse<RoomExpenseResponse>.SuccessRes(
                PaginateLedger(response, page, pageSize),
                ExpenseMessages.SuccessFetch);
        }

        public async Task<ApiResponse> GetMonthlyExpensesTrend(int roomId, string? month, CancellationToken ct = default)
        {
            string? userId = _currentUser.UserId;
            var membership = await _memberRepo.GetMembershipByRoomAndUserAsync(roomId, userId, ct);
            if (membership == null)
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            DateTime? maxMonthExclusive = membership.LeftDate.HasValue
                ? new DateTime(membership.LeftDate.Value.Year, membership.LeftDate.Value.Month, 1).AddMonths(1)
                : null;

            DateTime? latestActiveDate = await _expenseRepo.GetLatestExpenseDateAsync(roomId, maxMonthExclusive, ct);
            var availableMonthCodes = await _expenseRepo.GetExpenseMonths(roomId, maxMonthExclusive, ct);

            DateTime targetMonth;
            if (string.IsNullOrWhiteSpace(month))
            {
                DateTime latest = latestActiveDate ?? (membership.LeftDate ?? DateTimeProvider.NowIST);
                targetMonth = new DateTime(latest.Year, latest.Month, 1);
            }
            else if (!DateTimeParser.ParseMonthYear(month, out targetMonth))
            {
                return ApiResponse.Fail(ExpenseMessages.InvalidMonthFormat);
            }

            bool isRemoved = membership.LeftDate.HasValue;
            if (maxMonthExclusive.HasValue && targetMonth >= maxMonthExclusive.Value)
            {
                return ApiResponse<MonthlyExpensesTrendResponse>.SuccessRes(
                    BuildMonthlyTrendResponse(
                        targetMonth,
                        new List<MemberExpenses>(),
                        new List<CategoryMonthlyExpense>(),
                        new List<TopSpend>(),
                        latestActiveDate,
                        maxMonthExclusive,
                        availableMonthCodes,
                        isRemoved),
                    ExpenseMessages.SuccessFetch);
            }

            if (_cacheService.TryGetMonthlyTrend(roomId, targetMonth, out var cachedResponse) && cachedResponse != null)
            {
                return ApiResponse<MonthlyExpensesTrendResponse>.SuccessRes(
                    BuildMonthlyTrendResponse(
                        targetMonth,
                        cachedResponse.Members,
                        cachedResponse.CategoryExpenses,
                        cachedResponse.TopSpends,
                        latestActiveDate,
                        maxMonthExclusive,
                        availableMonthCodes,
                        isRemoved),
                    ExpenseMessages.SuccessFetch);
            }

            long epoch = _cacheService.GetMonthlyTrendEpoch(roomId, targetMonth);

            var (memberDtos, categoryDtos, topSpendsDtos) = await _expenseRepo.GetMonthlyExpensesTrendAsync(roomId, targetMonth);

            var mappedMembers = memberDtos.Select(m => new MemberExpenses
            {
                Name = m.Name,
                MonthlyExpenses = new List<decimal> { m.TotalExpense }
            }).ToList();

            var mappedCategories = categoryDtos.Select(c => new CategoryMonthlyExpense
            {
                CategoryName = c.Category,
                MonthlyTotals = new List<decimal> { c.TotalAmount },
                IconName = CategoryMapper.GetIconForCategory(c.Category)
            }).ToList();

            var mappedTopSpends = topSpendsDtos.Select(t => new TopSpend
            {
                CategoryName = t.Category,
                MonthlyTotals = new List<decimal> { t.TotalAmount },
                TotalAmount = t.TotalAmount,
                IconName = CategoryMapper.GetIconForCategory(t.Category)
            }).ToList();

            var response = BuildMonthlyTrendResponse(
                targetMonth,
                mappedMembers,
                mappedCategories,
                mappedTopSpends,
                latestActiveDate,
                maxMonthExclusive,
                availableMonthCodes,
                isRemoved);

            if (memberDtos.Count > 0 || categoryDtos.Count > 0 || topSpendsDtos.Count > 0)
            {
                _cacheService.SetMonthlyTrend(roomId, targetMonth, response, epoch);
            }
            return ApiResponse<MonthlyExpensesTrendResponse>.SuccessRes(response, ExpenseMessages.SuccessFetch);
        }

        private static readonly string[] ChartPalette =
        {
            "#6366f1", "#10b981", "#f59e0b", "#0ea5e9", "#ec4899", "#8b5cf6", "#64748b"
        };

        private static MonthlyExpensesTrendResponse BuildMonthlyTrendResponse(
            DateTime targetMonth,
            List<MemberExpenses> members,
            List<CategoryMonthlyExpense> categories,
            List<TopSpend> topSpends,
            DateTime? latestActiveDate,
            DateTime? maxMonthExclusive,
            IReadOnlyList<string> availableMonthCodes,
            bool isRemovedMember)
        {
            var topCat = categories
                .OrderByDescending(c => c.MonthlyTotals.FirstOrDefault())
                .FirstOrDefault();
            var topSpender = members
                .OrderByDescending(m => m.MonthlyExpenses.FirstOrDefault())
                .FirstOrDefault();
            decimal monthlyTotal = members.Sum(m => m.MonthlyExpenses.FirstOrDefault());
            if (monthlyTotal <= 0)
                monthlyTotal = categories.Sum(c => c.MonthlyTotals.FirstOrDefault());

            string monthShortLabel = targetMonth.ToString("MMM yyyy", CultureInfo.InvariantCulture);
            var prevMonth = targetMonth.AddMonths(-1);
            var nextMonth = targetMonth.AddMonths(1);
            var todayIst = DateTimeProvider.NowIST;
            var currentMonthStart = new DateTime(todayIst.Year, todayIst.Month, 1);

            bool canNavigateNext = nextMonth <= currentMonthStart
                && (!maxMonthExclusive.HasValue || nextMonth < maxMonthExclusive.Value)
                && (!isRemovedMember || !latestActiveDate.HasValue || nextMonth <= new DateTime(latestActiveDate.Value.Year, latestActiveDate.Value.Month, 1));

            var enrichedMembers = members.Select((m, idx) =>
            {
                decimal paid = m.MonthlyExpenses.FirstOrDefault();
                return new MemberExpenses
                {
                    Name = m.Name,
                    Initials = BuildInitials(m.Name),
                    SharePercentage = monthlyTotal > 0 ? Math.Round((paid / monthlyTotal) * 100m, 1) : 0m,
                    ColorHex = ChartPalette[idx % ChartPalette.Length],
                    MonthlyExpenses = m.MonthlyExpenses.ToList()
                };
            }).ToList();

            var enrichedCategories = categories.Select(c =>
            {
                decimal amt = c.MonthlyTotals.FirstOrDefault();
                string icon = string.IsNullOrWhiteSpace(c.IconName)
                    ? CategoryMapper.GetIconForCategory(c.CategoryName)
                    : c.IconName;
                return new CategoryMonthlyExpense
                {
                    CategoryName = c.CategoryName,
                    MonthlyTotals = c.MonthlyTotals.ToList(),
                    Percentage = monthlyTotal > 0 ? Math.Round((amt / monthlyTotal) * 100m, 1) : 0m,
                    MonthLabel = monthShortLabel,
                    IconName = icon,
                    ColorHex = CategoryMapper.GetColorHexForCategory(c.CategoryName),
                    BadgeClass = CategoryMapper.GetBadgeClassForCategory(c.CategoryName),
                    GradientClass = CategoryMapper.GetGradientClassForCategory(c.CategoryName)
                };
            }).ToList();

            var enrichedTopSpends = topSpends.Select(t =>
            {
                decimal amt = t.MonthlyTotals.FirstOrDefault();
                string icon = string.IsNullOrWhiteSpace(t.IconName)
                    ? CategoryMapper.GetIconForCategory(t.CategoryName)
                    : t.IconName;
                return new TopSpend
                {
                    CategoryName = t.CategoryName,
                    MonthlyTotals = t.MonthlyTotals.ToList(),
                    TotalAmount = t.TotalAmount > 0 ? t.TotalAmount : amt,
                    Percentage = monthlyTotal > 0 ? Math.Round((amt / monthlyTotal) * 100m, 1) : 0m,
                    DateLabel = monthShortLabel,
                    IconName = icon,
                    ColorHex = CategoryMapper.GetColorHexForCategory(t.CategoryName),
                    BadgeClass = CategoryMapper.GetBadgeClassForCategory(t.CategoryName),
                    GradientClass = CategoryMapper.GetGradientClassForCategory(t.CategoryName)
                };
            }).ToList();

            var monthOptions = availableMonthCodes
                .Select(code =>
                {
                    string lbl = DateTimeParser.ParseMonthYear(code, out var parsed)
                        ? parsed.ToString("MMM yyyy", CultureInfo.InvariantCulture)
                        : code;
                    return new MonthOptionDto { Code = code, Label = lbl };
                })
                .ToList();

            bool hasData = enrichedMembers.Any(m => m.MonthlyExpenses.FirstOrDefault() > 0)
                || enrichedCategories.Any(c => c.MonthlyTotals.FirstOrDefault() > 0);

            return new MonthlyExpensesTrendResponse
            {
                Months = new List<string> { targetMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture) },
                SelectedMonthCode = targetMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                SelectedMonthLabel = monthShortLabel,
                PreviousMonthCode = prevMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                PreviousMonthLabel = prevMonth.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                NextMonthCode = nextMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                NextMonthLabel = nextMonth.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                CanNavigateNext = canNavigateNext,
                AvailableMonthOptions = monthOptions,
                MonthlyTotal = Math.Round(monthlyTotal, 2),
                TopCategoryName = topCat?.CategoryName,
                TopCategoryAmount = topCat?.MonthlyTotals.FirstOrDefault() ?? 0m,
                TopCategoryIcon = topCat?.IconName,
                TopSpenderName = topSpender?.Name,
                TopSpenderAmount = topSpender?.MonthlyExpenses.FirstOrDefault() ?? 0m,
                LatestActiveMonthCode = latestActiveDate?.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                LatestActiveMonthLabel = latestActiveDate?.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                HasData = hasData,
                IsRemovedMember = isRemovedMember,
                Members = enrichedMembers,
                CategoryExpenses = enrichedCategories,
                TopSpends = enrichedTopSpends
            };
        }

        private static string BuildInitials(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "M";
            var parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1) return parts[0][..1].ToUpperInvariant();
            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[^1][0])}";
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

            var monthMembers = FilterMembersForMonth(allMembers, expenses, settlements, startOfMonth, endOfMonth);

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

        public async Task<ApiResponse> GetUserHistoryFeedAsync(
            string? month = null,
            string type = "all",
            int? roomId = null,
            string? search = null,
            CancellationToken ct = default)
        {
            var userId = _currentUser.UserId;
            if (string.IsNullOrEmpty(userId))
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            var activityMonths = await _expenseRepo.GetUserActivityMonthsAsync(userId, ct);
            var availableMonthOptions = activityMonths
                .Select(code =>
                {
                    string label = DateTimeParser.ParseMonthYear(code, out var parsed)
                        ? parsed.ToString("MMMM yyyy", CultureInfo.InvariantCulture)
                        : code;
                    return new MonthOptionDto { Code = code, Label = label };
                })
                .ToList();

            string normalizedType = (type ?? "all").Trim().ToLowerInvariant();
            if (normalizedType != "credit" && normalizedType != "debit")
                normalizedType = "all";

            string trimmedSearch = (search ?? string.Empty).Trim();

            if (availableMonthOptions.Count == 0 && string.IsNullOrWhiteSpace(month))
            {
                return ApiResponse<UserHistoryFeedResponse>.SuccessRes(new UserHistoryFeedResponse
                {
                    ActiveType = normalizedType,
                    SelectedRoomId = roomId,
                    SearchQuery = trimmedSearch
                }, "No history available yet.");
            }

            string selectedCode = string.IsNullOrWhiteSpace(month)
                ? availableMonthOptions[0].Code
                : month.Trim();

            if (!DateTimeParser.ParseMonthYear(selectedCode, out var targetMonth))
                return ApiResponse.Fail(ExpenseMessages.InvalidMonthFormat);

            if (availableMonthOptions.All(m => !string.Equals(m.Code, selectedCode, StringComparison.Ordinal)))
            {
                availableMonthOptions.Insert(0, new MonthOptionDto
                {
                    Code = selectedCode,
                    Label = targetMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture)
                });
                availableMonthOptions = availableMonthOptions
                    .OrderByDescending(m => m.Code, StringComparer.Ordinal)
                    .ToList();
            }

            if (!_cacheService.TryGetUserHistoryBase(userId, targetMonth, out var baseItems) || baseItems == null)
            {
                long epoch = _cacheService.GetUserHistoryBaseEpoch(userId, targetMonth);
                var expenseItems = await _expenseRepo.GetUserExpenses(userId, targetMonth, ct);
                var settlementItems = await _settlementRepo.GetUserSettlementActivityAsync(userId, targetMonth, ct);

                baseItems = expenseItems.Select(e => new HistoryFeedItemDto
                {
                    ExpenseId = e.ExpenseId,
                    RoomId = e.RoomId,
                    RoomName = string.IsNullOrWhiteSpace(e.RoomName) ? "Group" : e.RoomName,
                    Title = string.IsNullOrWhiteSpace(e.Item) ? "Expense" : e.Item.Trim(),
                    Subtitle = $"{(string.IsNullOrWhiteSpace(e.RoomName) ? "Group" : e.RoomName)} • {(string.IsNullOrWhiteSpace(e.Category) ? "General" : e.Category)}",
                    Category = string.IsNullOrWhiteSpace(e.Category) ? "Miscellaneous" : e.Category!,
                    IconName = CategoryMapper.GetIconForCategory(e.Category ?? string.Empty),
                    ColorHex = CategoryMapper.GetColorHexForCategory(e.Category),
                    BadgeClass = CategoryMapper.GetBadgeClassForCategory(e.Category),
                    GradientClass = CategoryMapper.GetGradientClassForCategory(e.Category),
                    Amount = Math.Round(e.Amount, 2),
                    Direction = "debit",
                    EntryType = "expense",
                    Date = e.ExpenseDate,
                    DateIso = e.ExpenseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    IsRemovedRoom = e.IsRemovedRoom
                })
                .Concat(settlementItems.Select(s => new HistoryFeedItemDto
                {
                    SettlementId = s.SettlementId,
                    RoomId = s.RoomId,
                    RoomName = s.RoomName,
                    Title = s.IsOutgoing ? $"Settled to {s.CounterpartyName}" : $"Received from {s.CounterpartyName}",
                    Subtitle = $"{s.RoomName} • Settlement",
                    Category = "Settlement",
                    IconName = "fa-solid fa-handshake",
                    ColorHex = s.IsOutgoing ? "#f43f5e" : "#10b981",
                    BadgeClass = "badge-utility",
                    GradientClass = "cat-grad-util",
                    Amount = Math.Round(s.Amount, 2),
                    Direction = s.IsOutgoing ? "debit" : "credit",
                    EntryType = "settlement",
                    Date = s.SettlementDate,
                    DateIso = s.SettlementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    IsRemovedRoom = s.IsRemovedRoom
                }))
                .OrderByDescending(i => i.Date)
                .ThenByDescending(i => i.ExpenseId ?? i.SettlementId ?? 0)
                .ToList();

                _cacheService.SetUserHistoryBase(userId, targetMonth, baseItems, epoch);
            }

            IEnumerable<HistoryFeedItemDto> preRoomQuery = baseItems;
            if (normalizedType != "all")
            {
                preRoomQuery = preRoomQuery.Where(i => string.Equals(i.Direction, normalizedType, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrEmpty(trimmedSearch))
            {
                string q = trimmedSearch.ToLowerInvariant();
                preRoomQuery = preRoomQuery.Where(i =>
                    i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    i.RoomName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    i.Category.Contains(q, StringComparison.OrdinalIgnoreCase));
            }

            var preRoomList = preRoomQuery.ToList();
            decimal preRoomVolume = preRoomList.Sum(i => Math.Abs(i.Amount));

            var roomBreakdown = preRoomList
                .GroupBy(i => new { i.RoomId, i.RoomName })
                .Select(g =>
                {
                    decimal roomAmt = Math.Round(g.Sum(x => Math.Abs(x.Amount)), 2);
                    return new HistoryRoomBreakdownDto
                    {
                        RoomId = g.Key.RoomId,
                        RoomName = g.Key.RoomName,
                        TotalAmount = roomAmt,
                        Percentage = preRoomVolume > 0 ? Math.Round((roomAmt / preRoomVolume) * 100m, 1) : 0m,
                        Count = g.Count()
                    };
                })
                .OrderByDescending(r => r.TotalAmount)
                .ToList();

            var filteredList = roomId.HasValue
                ? preRoomList.Where(i => i.RoomId == roomId.Value).ToList()
                : preRoomList;

            decimal totalSpent = Math.Round(filteredList.Where(i => i.Direction == "debit").Sum(i => i.Amount), 2);
            decimal totalReceived = Math.Round(filteredList.Where(i => i.Direction == "credit").Sum(i => i.Amount), 2);
            decimal totalActivity = normalizedType switch
            {
                "credit" => totalReceived,
                "debit" => totalSpent,
                _ => Math.Round(totalSpent + totalReceived, 2)
            };

            var todayDate = DateTimeProvider.TodayIST;
            var yesterdayDate = todayDate.AddDays(-1);

            var dateGroups = filteredList
                .GroupBy(i => i.Date.Date)
                .OrderByDescending(g => g.Key)
                .Select(g =>
                {
                    string dateLabel = g.Key == todayDate
                        ? "Today"
                        : g.Key == yesterdayDate
                        ? "Yesterday"
                        : g.Key.ToString("ddd, d MMM", CultureInfo.InvariantCulture);

                    return new HistoryDateGroupDto
                    {
                        DateKey = g.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        Label = dateLabel,
                        TotalAmount = Math.Round(g.Sum(x => x.Amount), 2),
                        Count = g.Count(),
                        Items = g.ToList()
                    };
                })
                .ToList();

            int idx = availableMonthOptions.FindIndex(m => string.Equals(m.Code, selectedCode, StringComparison.Ordinal));
            var prevOption = idx >= 0 && idx < availableMonthOptions.Count - 1 ? availableMonthOptions[idx + 1] : null;
            var nextOption = idx > 0 ? availableMonthOptions[idx - 1] : null;

            var feed = new UserHistoryFeedResponse
            {
                AvailableMonthOptions = availableMonthOptions,
                SelectedMonthCode = selectedCode,
                SelectedMonthLabel = targetMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
                PreviousMonthCode = prevOption?.Code ?? string.Empty,
                PreviousMonthLabel = prevOption?.Label ?? string.Empty,
                NextMonthCode = nextOption?.Code ?? string.Empty,
                NextMonthLabel = nextOption?.Label ?? string.Empty,
                HasPrevious = prevOption != null,
                HasNext = nextOption != null,
                ActiveType = normalizedType,
                SelectedRoomId = roomId,
                SearchQuery = trimmedSearch,
                TotalCount = filteredList.Count,
                TotalActivity = totalActivity,
                TotalSpent = totalSpent,
                TotalReceived = totalReceived,
                NetFlow = Math.Round(totalReceived - totalSpent, 2),
                LargestEntry = filteredList.OrderByDescending(i => i.Amount).FirstOrDefault(),
                RoomBreakdown = roomBreakdown,
                DateGroups = dateGroups
            };

            return ApiResponse<UserHistoryFeedResponse>.SuccessRes(feed, ExpenseMessages.SuccessFetch);
        }

        public async Task<ApiResponse> GetPortfolioOverviewAsync(CancellationToken ct = default)
        {
            var userId = _currentUser.UserId;
            if (string.IsNullOrEmpty(userId))
                return ApiResponse.Fail(ExpenseMessages.MemberNotFound);

            if (_cacheService.TryGetPortfolio(userId, out var cached) && cached != null)
            {
                cached.GreetingText = DateTimeProvider.GetGreetingIST();
                cached.ServerTodayIst = DateTimeProvider.TodayIST.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return ApiResponse<PortfolioOverviewResponse>.SuccessRes(cached, ExpenseMessages.SuccessFetch);
            }

            long epoch = _cacheService.GetPortfolioEpoch(userId);
            var todayIst = DateTimeProvider.NowIST;
            var currentMonthStart = new DateTime(todayIst.Year, todayIst.Month, 1);
            var currentMonthEnd = currentMonthStart.AddMonths(1);
            var windowStart = currentMonthStart.AddMonths(-5);

            var roomSummaries = await _roomRepo.GetRoomSummariesForUserAsync(userId, ct);
            int activeCount = roomSummaries.Count(r => !r.IsDeleted && !r.IsRemovedForCurrentUser);
            int removedCount = roomSummaries.Count(r => r.IsDeleted || r.IsRemovedForCurrentUser);
            decimal managedVolume = Math.Round(roomSummaries.Sum(r => r.TotalAmount), 2);

            decimal thisMonthGroupSpend = 0m;
            decimal thisMonthYourPaid = 0m;
            decimal owedToYouTotal = 0m;
            decimal youOweTotal = 0m;

            if (roomSummaries.Count > 0)
            {
                var roomIds = roomSummaries.Select(r => r.RoomId).Distinct().ToList();
                var queryStart = removedCount > 0 ? new DateTime(2000, 1, 1) : windowStart;
                var allMembers = await _memberRepo.GetMembersForRoomsAsync(roomIds, ct);
                var allExpenses = await _expenseRepo.GetRoomsExpensesSnapshotAsync(roomIds, queryStart, ct);
                var allSettlements = await _settlementRepo.GetRoomsSettlementsSnapshotAsync(roomIds, queryStart, ct);

                foreach (var room in roomSummaries)
                {
                    var roomMembers = allMembers.Where(m => m.RoomId == room.RoomId).ToList();
                    var currentMember = roomMembers
                        .OrderByDescending(m => m.LeftDate == null)
                        .FirstOrDefault(m => string.Equals(m.ApplicationUserId, userId, StringComparison.Ordinal));
                    if (currentMember == null) continue;

                    DateTime? maxMonthExclusive = currentMember.LeftDate.HasValue
                        ? new DateTime(currentMember.LeftDate.Value.Year, currentMember.LeftDate.Value.Month, 1).AddMonths(1)
                        : null;

                    var roomExpenses = allExpenses
                        .Where(e => e.RoomId == room.RoomId && (!maxMonthExclusive.HasValue || e.Date < maxMonthExclusive.Value))
                        .ToList();
                    var roomSettlements = allSettlements
                        .Where(s => s.RoomId == room.RoomId && (!maxMonthExclusive.HasValue || s.SettlementForDate < maxMonthExclusive.Value))
                        .ToList();

                    if (!room.IsRemovedForCurrentUser)
                    {
                        var currMonthExps = roomExpenses
                            .Where(e => e.Date >= currentMonthStart && e.Date < currentMonthEnd)
                            .ToList();
                        thisMonthGroupSpend += currMonthExps.Sum(e => e.Amount);
                        thisMonthYourPaid += currMonthExps.Where(e => e.MemberId == currentMember.MemberId).Sum(e => e.Amount);
                    }

                    var distinctMonths = roomExpenses
                        .Select(e => new DateTime(e.Date.Year, e.Date.Month, 1))
                        .Concat(roomSettlements.Select(s => new DateTime(s.SettlementForDate.Year, s.SettlementForDate.Month, 1)))
                        .Distinct();

                    foreach (var mStart in distinctMonths)
                    {
                        var mEnd = mStart.AddMonths(1);
                        var mExps = roomExpenses
                            .Where(e => e.Date >= mStart && e.Date < mEnd)
                            .Select(MapExpenseSnapshotToRecordDto)
                            .ToList();
                        var mSetts = roomSettlements
                            .Where(s => s.SettlementForDate >= mStart && s.SettlementForDate < mEnd)
                            .ToList();
                        var mMembers = FilterMembersForMonth(roomMembers, mExps, mSetts, mStart, mEnd);

                        var summaries = _calculatorService.CalculateMemberExpenseSummary(mExps, mSetts, mMembers, userId);
                        var me = summaries.FirstOrDefault(x => x.MemberId == currentMember.MemberId);
                        if (me != null && Math.Abs(me.NetBalance) >= 0.5m)
                        {
                            if (me.NetBalance > 0) owedToYouTotal += me.NetBalance;
                            else youOweTotal += Math.Abs(me.NetBalance);
                        }
                    }
                }
            }

            var overview = new PortfolioOverviewResponse
            {
                GreetingText = DateTimeProvider.GetGreetingIST(),
                ServerTodayIst = DateTimeProvider.TodayIST.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                CurrentMonthLabel = todayIst.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
                TotalManagedVolume = managedVolume,
                ThisMonthGroupSpend = Math.Round(thisMonthGroupSpend, 2),
                ThisMonthYourPaid = Math.Round(thisMonthYourPaid, 2),
                OwedToYouTotal = Math.Round(owedToYouTotal, 2),
                YouOweTotal = Math.Round(youOweTotal, 2),
                YourNetBalance = Math.Round(owedToYouTotal - youOweTotal, 2),
                ActiveGroupsCount = activeCount,
                RemovedGroupsCount = removedCount,
                TotalGroupsCount = roomSummaries.Count
            };

            _cacheService.SetPortfolio(userId, overview, epoch);
            return ApiResponse<PortfolioOverviewResponse>.SuccessRes(overview, ExpenseMessages.SuccessFetch);
        }

        private static ExpenseRecordDto MapExpenseSnapshotToRecordDto(Expense e) => new()
        {
            ExpenseId = e.ExpenseId,
            RoomId = e.RoomId,
            PayerId = e.MemberId,
            Item = e.Item ?? string.Empty,
            Amount = e.Amount,
            Date = e.Date,
            Category = e.Category ?? string.Empty,
            SplitType = e.SplitType,
            Splits = e.ExpenseSplits?.Select(es => new ExpenseSplitRecordDto
            {
                MemberId = es.MemberId,
                OwedAmount = es.OwedAmount,
                Percentage = es.Percentage,
                Shares = es.Shares
            }).ToList() ?? new List<ExpenseSplitRecordDto>()
        };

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

        private static List<Member> FilterMembersForMonth(
            IReadOnlyList<Member> allMembers,
            IReadOnlyList<ExpenseRecordDto> expenses,
            IReadOnlyList<Settlement> settlements,
            DateTime startOfMonth,
            DateTime endOfMonth)
        {
            return allMembers.Where(m =>
                (!m.IsPending && m.JoinedDate.Date < endOfMonth.Date && (m.LeftDate == null || m.LeftDate.Value.Date >= startOfMonth.Date)) ||
                (m.IsPending && m.LeftDate == null && m.JoinedDate.Date < endOfMonth.Date) ||
                expenses.Any(e => e.PayerId == m.MemberId || (e.Splits != null && e.Splits.Any(s => s.MemberId == m.MemberId))) ||
                settlements.Any(s => s.MemberId == m.MemberId || s.PaidToMemberId == m.MemberId)
            ).ToList();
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
            string todayIst = DateTimeProvider.TodayIST.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            if (!page.HasValue && !pageSize.HasValue)
            {
                source.ServerTodayIst = todayIst;
                return source;
            }

            int resolvedPage = Math.Max(1, page ?? 1);
            int resolvedSize = Math.Clamp(pageSize ?? 50, 1, 200);
            int skip = (resolvedPage - 1) * resolvedSize;

            var pagedItems = source.Expenses.Skip(skip).Take(resolvedSize).ToList();

            return new RoomExpenseResponse
            {
                RoomId = source.RoomId,
                RoomName = source.RoomName,
                AvailableMonths = source.AvailableMonths,
                AvailableMonthOptions = source.AvailableMonthOptions,
                SelectedMonth = source.SelectedMonth,
                SelectedMonthLabel = source.SelectedMonthLabel,
                ServerTodayIst = todayIst,
                TotalMonthlyExpense = source.TotalMonthlyExpense,
                CreatedByUserId = source.CreatedByUserId,
                CurrentMemberId = source.CurrentMemberId,
                IsRoomCreator = source.IsRoomCreator,
                IsCurrentUserRemoved = source.IsCurrentUserRemoved,
                CanAddExpense = source.CanAddExpense,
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

            var monthMembers = FilterMembersForMonth(allMembers, expenses, settlements, startOfMonth, endOfMonth);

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

            byte[] pdfBytes = RoomPdfReportBuilder.Build(roomName, targetMonth, expenses, settlements, memberSummaries, memberNames);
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
    }
}