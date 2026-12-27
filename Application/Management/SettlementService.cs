namespace Services.Management
{
    public class SettlementService : ISettlementServices
    {
        private readonly IUnitOfWork _uow;
        private readonly IMemberRepository _memberRepo;
        private readonly IExpenseRepository _expenseRepo;
        private readonly ISettlementRepository _settlementRepo;
        private readonly IRoomRepository _roomRepo;

        private readonly ICurrentUserService _currentUser;
        private readonly ILogger<SettlementService> _logger;
        private readonly ISettlementCacheService _cacheService;
        private readonly ISettlementNotificationService _notificationService;
        private readonly ISettlementCalculatorService _calculatorService;

        public SettlementService(
            IMemberRepository memberRepo,
            IExpenseRepository expenseRepo,
            ISettlementRepository settlementRepo,
            IRoomRepository roomRepo,
            ICurrentUserService currentUser,
            ILogger<SettlementService> logger,
            ISettlementCacheService cacheService,
            ISettlementNotificationService notificationService,
            ISettlementCalculatorService calculatorService,
            IUnitOfWork uow)
        {
            _memberRepo = memberRepo;
            _expenseRepo = expenseRepo;
            _settlementRepo = settlementRepo;
            _roomRepo = roomRepo;
            _currentUser = currentUser;
            _logger = logger;
            _cacheService = cacheService;
            _notificationService = notificationService;
            _calculatorService = calculatorService;
            _uow = uow;
        }

        public async Task<(bool Success, string Message)> SettleExpenseAsync(SettlementRequest request)
        {
            try
            {
                // 1. Fast, memory-only validation
                if (request.RoomId <= 0) return (false, SettlementMessages.InvalidRoomId);
                if (string.IsNullOrWhiteSpace(request.ReceiverName)) return (false, SettlementMessages.InvalidReceiver);
                if (request.SettlementAmount <= 0) return (false, SettlementMessages.InvalidAmount);

                var userId = _currentUser.UserId;
                if (string.IsNullOrEmpty(userId)) return (false, SettlementMessages.PayerNotFound);

                var roomId = request.RoomId;
                var settlementMonth = request.SettlementMonth ?? DateTimeProvider.NowIST;

                // 2. Authorize payer strictly by authenticated userId (allows active OR soft-removed members settling past dues)
                var payer = await _memberRepo.GetMembershipByRoomAndUserAsync(roomId, userId);
                var receiver = await _memberRepo.GetRecipientMemberDetails(roomId, request.ReceiverName);

                // Note: We removed the Room Exists check because if members exist, the room exists.
                if (payer == null) return (false, SettlementMessages.PayerNotFound);
                if (receiver == null) return (false, SettlementMessages.ReceiverNotFound);
                if (payer.MemberId == receiver.MemberId) return (false, SettlementMessages.SelfSettlement);

                if (payer.LeftDate.HasValue)
                {
                    var maxMonthExclusive = new DateTime(payer.LeftDate.Value.Year, payer.LeftDate.Value.Month, 1).AddMonths(1);
                    if (settlementMonth >= maxMonthExclusive)
                        return (false, "Cannot record settlements for months after you left this room.");
                }

                // 3. Fetch monthly expenses, settlements, and room members
                var expenses = await _expenseRepo.GetMonthlyExpenses(roomId, settlementMonth);
                var settlements = await _settlementRepo.GetMonthlySettlements(roomId, settlementMonth);
                var allMembers = await _memberRepo.GetMembersByRoomId(roomId, userId);

                if (allMembers.Count <= 0) return (false, SettlementMessages.NoMembers);

                var startOfMonth = new DateTime(settlementMonth.Year, settlementMonth.Month, 1);
                var endOfMonth = startOfMonth.AddMonths(1);

                var monthMembers = allMembers.Where(m =>
                    (m.JoinedDate.Date < endOfMonth.Date && (m.LeftDate == null || m.LeftDate.Value.Date >= startOfMonth.Date)) ||
                    expenses.Any(e => e.PayerId == m.MemberId || (e.Splits != null && e.Splits.Any(s => s.MemberId == m.MemberId))) ||
                    settlements.Any(s => s.MemberId == m.MemberId || s.PaidToMemberId == m.MemberId)
                ).ToList();

                // 4. Calculate member expense summary using split ledger and joined dates
                var memberSummaries = _calculatorService.CalculateMemberExpenseSummary(
                    expenses,
                    settlements.ToList(),
                    monthMembers,
                    userId);

                var payerSummary = memberSummaries.FirstOrDefault(m => m.MemberId == payer.MemberId);
                var receiverSummary = memberSummaries.FirstOrDefault(m => m.MemberId == receiver.MemberId);

                if (payerSummary == null || payerSummary.NetBalance >= 0)
                    return (false, SettlementMessages.PayerDoesNotOwe);

                if (receiverSummary == null || receiverSummary.NetBalance <= 0)
                    return (false, SettlementMessages.ReceiverNotOwed);

                decimal payerOwes = Math.Abs(payerSummary.NetBalance);
                decimal receiverIsOwed = receiverSummary.NetBalance;

                // 5. Direct comparison with a 1-cent grace buffer to avoid floating point strictness
                decimal allowedMaxSettlement = Math.Min(payerOwes, receiverIsOwed);

                if (request.SettlementAmount > allowedMaxSettlement + 0.01m)
                    return (false, SettlementMessages.ExceedsMax(allowedMaxSettlement));

                // 6. Persistence
                var newSettlement = new Settlement
                {
                    MemberId = payer.MemberId,
                    PaidToMemberId = receiver.MemberId,
                    RoomId = roomId,
                    Amount = request.SettlementAmount,
                    SettlementDate = DateTimeProvider.NowIST,
                    SettlementForDate = settlementMonth
                };

                await _settlementRepo.AddAsync(newSettlement);
                await _uow.SaveAsync();

                if (newSettlement.SettlementId > 0)
                {
                    _cacheService.ClearCachesAfterSettlement(roomId, allMembers.Select(m => m.ApplicationUserId).Append(userId), settlementMonth);

                    _notificationService.FireAndForgetSettlementEmail(
                        roomId,
                        payer.ApplicationUserId!,
                        payer.Name ?? request.PayerName,
                        receiver.ApplicationUserId!,
                        receiver.Name ?? request.ReceiverName,
                        request.SettlementAmount,
                        settlementMonth);

                    return (true, SettlementMessages.Success(request.SettlementAmount, request.ReceiverName));
                }

                return (false, SettlementMessages.Failed(request.SettlementAmount, request.ReceiverName));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to settle expense for RoomId: {RoomId}", request.RoomId);
                return (false, SettlementMessages.UnexpectedError);
            }
        }

        public async Task<ApiResponse<List<SettlementHistoryResponse>>> GetRoomSettlementsAsync(
            int roomId,
            string? month = null,
            CancellationToken ct = default)
        {
            string? userId = _currentUser.UserId;
            if (roomId <= 0 || string.IsNullOrEmpty(userId))
                return ApiResponse<List<SettlementHistoryResponse>>.Fail(null, SettlementMessages.InvalidRoomId);

            var membership = await _memberRepo.GetMembershipByRoomAndUserAsync(roomId, userId, ct);
            if (membership == null)
                return ApiResponse<List<SettlementHistoryResponse>>.Fail(null, "You are not authorized to view settlements for this room.");

            DateTime? maxMonthExclusive = membership.LeftDate.HasValue
                ? new DateTime(membership.LeftDate.Value.Year, membership.LeftDate.Value.Month, 1).AddMonths(1)
                : null;

            DateTime? startOfMonth = null;
            DateTime? endOfMonthExclusive = maxMonthExclusive;
            if (!string.IsNullOrWhiteSpace(month))
            {
                if (!DateTimeParser.ParseMonthYear(month, out var parsedMonth))
                    return ApiResponse<List<SettlementHistoryResponse>>.Fail(null, ExpenseMessages.InvalidMonthFormat);

                startOfMonth = new DateTime(parsedMonth.Year, parsedMonth.Month, 1);
                if (maxMonthExclusive.HasValue && startOfMonth.Value >= maxMonthExclusive.Value)
                    return ApiResponse<List<SettlementHistoryResponse>>.Fail(null, "You can only view settlements up to your removal date.");

                endOfMonthExclusive = startOfMonth.Value.AddMonths(1);
            }

            var header = await _roomRepo.GetRoomHeaderInfoAsync(roomId, ct);
            if (header == null)
                return ApiResponse<List<SettlementHistoryResponse>>.Fail(null, "Room not found.");

            var members = await _memberRepo.GetMembersByRoomId(roomId, userId, ct);
            var settlements = await _settlementRepo.GetRoomSettlementsAsync(roomId, startOfMonth, endOfMonthExclusive, ct);

            var memberNames = members.ToDictionary(m => m.MemberId, m => m.Name ?? "Member");
            int currentMemberId = members.FirstOrDefault(m => m.ApplicationUserId == userId)?.MemberId ?? 0;
            bool isRoomCreator = string.Equals(header.Value.CreatedByUserId, userId, StringComparison.Ordinal);

            var items = settlements.Select(s => new SettlementHistoryResponse
            {
                SettlementId = s.SettlementId,
                RoomId = s.RoomId,
                PayerMemberId = s.MemberId,
                PayerName = memberNames.GetValueOrDefault(s.MemberId, "Former Member"),
                PaidToMemberId = s.PaidToMemberId,
                ReceiverName = memberNames.GetValueOrDefault(s.PaidToMemberId, "Former Member"),
                Amount = s.Amount,
                SettlementDate = s.SettlementDate,
                SettlementForDate = s.SettlementForDate,
                MonthLabel = s.SettlementForDate.ToString("yyyy-MMM", CultureInfo.InvariantCulture),
                CanDelete = !membership.LeftDate.HasValue && (isRoomCreator || s.MemberId == currentMemberId || s.PaidToMemberId == currentMemberId)
            }).ToList();

            return ApiResponse<List<SettlementHistoryResponse>>.SuccessRes(items, "Settlements retrieved successfully.");
        }

        public async Task<ApiResponse> DeleteSettlementAsync(int settlementId, CancellationToken ct = default)
        {
            string? userId = _currentUser.UserId;
            if (string.IsNullOrEmpty(userId))
                return ApiResponse.Fail("User is not authenticated.");

            if (settlementId <= 0)
                return ApiResponse.Fail("Invalid settlement ID.");

            var settlement = await _settlementRepo.GetByIdAsync(settlementId);
            if (settlement == null)
                return ApiResponse.Fail("Settlement not found.");

            var header = await _roomRepo.GetRoomHeaderInfoAsync(settlement.RoomId, ct);
            if (header == null)
                return ApiResponse.Fail("Room not found.");

            int currentMemberId = await _memberRepo.GetMemberIdAsync(userId, settlement.RoomId, ct);
            bool isRoomCreator = string.Equals(header.Value.CreatedByUserId, userId, StringComparison.Ordinal);

            if (currentMemberId == 0 && !isRoomCreator)
                return ApiResponse.Fail("You are not authorized to delete settlements in this room.");

            if (!isRoomCreator && settlement.MemberId != currentMemberId && settlement.PaidToMemberId != currentMemberId)
                return ApiResponse.Fail("Only the payer, receiver, or room creator can delete this settlement.");

            var roomId = settlement.RoomId;
            var settlementMonth = settlement.SettlementForDate;

            _settlementRepo.Delete(settlement);
            if (await _uow.SaveAsync() <= 0)
                return ApiResponse.Fail("Failed to delete settlement.");

            var members = await _memberRepo.GetMembersByRoomId(roomId, userId, ct);
            _cacheService.ClearCachesAfterSettlement(roomId, members.Select(m => m.ApplicationUserId).Append(userId), settlementMonth);

            return ApiResponse.SuccessRes("Settlement deleted successfully.");
        }
    }
}