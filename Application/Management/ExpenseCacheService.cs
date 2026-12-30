namespace Services.Management
{
    public class ExpenseCacheService : IExpenseCacheService
    {
        private static readonly TimeSpan PastMonthlyTrendTtl = TimeSpan.FromHours(12);
        private static readonly TimeSpan UserExpensesTtl = TimeSpan.FromDays(30);
        private static readonly TimeSpan RoomLedgerTtl = TimeSpan.FromHours(6);
        private static readonly TimeSpan DashboardAnalyticsTtl = TimeSpan.FromHours(6);
        private static readonly string[] DashboardRanges = { "6m", "9m", "1y" };
        private readonly IAppCacheStore _cacheStore;

        public ExpenseCacheService(IAppCacheStore cacheStore)
        {
            _cacheStore = cacheStore ?? throw new ArgumentNullException(nameof(cacheStore));
        }

        public void ClearCachesOnAddOrUpdate(int roomId, DateTime date, IEnumerable<string?> affectedUserIds, DateTime? previousDate = null)
        {
            var userIds = NormalizeUserIds(affectedUserIds);
            ClearRoomAndUserMonthCaches(_cacheStore, roomId, date, userIds);

            if (previousDate.HasValue &&
                (previousDate.Value.Year != date.Year || previousDate.Value.Month != date.Month))
            {
                ClearRoomAndUserMonthCaches(_cacheStore, roomId, previousDate.Value, userIds);
            }
        }

        public void ClearCachesOnDelete(int roomId, DateTime date, IEnumerable<string?> affectedUserIds)
        {
            ClearRoomAndUserMonthCaches(_cacheStore, roomId, date, NormalizeUserIds(affectedUserIds));
        }

        public void ClearCachesOnRoomDeleted(int roomId, IEnumerable<string?> affectedUserIds, IEnumerable<DateTime> affectedMonths)
        {
            var userIds = NormalizeUserIds(affectedUserIds);
            var keysToInvalidate = new List<string>();

            foreach (var uid in userIds)
            {
                keysToInvalidate.Add(CacheHelper.GetRoomsUserKey(uid));
                keysToInvalidate.Add(CacheHelper.GetPortfolioKey(uid));
                AddDashboardInvalidationKeys(keysToInvalidate, roomId, uid);
            }

            if (affectedMonths != null)
            {
                var distinctMonths = affectedMonths
                    .Select(m => new DateTime(m.Year, m.Month, 1))
                    .Distinct();

                foreach (var month in distinctMonths)
                {
                    keysToInvalidate.Add(CacheHelper.GetMonthlyExpenseTrendKey(roomId, month));

                    foreach (var uid in userIds)
                    {
                        keysToInvalidate.Add(CacheHelper.GetUserExpensesKey(uid, month));
                        keysToInvalidate.Add(CacheHelper.GetUserHistoryBaseKey(uid, month));
                        keysToInvalidate.Add(CacheHelper.GetRoomLedgerKey(roomId, uid, month));
                    }
                }
            }

            _cacheStore.InvalidateRange(keysToInvalidate);
        }

        public long GetMonthlyTrendEpoch(int roomId, DateTime targetMonth)
        {
            if (!IsPastMonth(targetMonth))
                return 0;

            return _cacheStore.GetEpoch(CacheHelper.GetMonthlyExpenseTrendKey(roomId, targetMonth));
        }

        public bool TryGetMonthlyTrend(int roomId, DateTime targetMonth, out MonthlyExpensesTrendResponse? response)
        {
            if (!IsPastMonth(targetMonth))
            {
                response = null;
                return false;
            }

            return _cacheStore.TryGetValue(CacheHelper.GetMonthlyExpenseTrendKey(roomId, targetMonth), out response);
        }

        public void SetMonthlyTrend(int roomId, DateTime targetMonth, MonthlyExpensesTrendResponse response, long? expectedEpoch = null)
        {
            if (!IsPastMonth(targetMonth) || response == null)
                return;

            _cacheStore.Set(
                CacheHelper.GetMonthlyExpenseTrendKey(roomId, targetMonth),
                response,
                PastMonthlyTrendTtl,
                expectedEpoch);
        }

        public long GetUserExpensesEpoch(string userId, DateTime targetMonth)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return 0;

            return _cacheStore.GetEpoch(CacheHelper.GetUserExpensesKey(userId, targetMonth));
        }

        public bool TryGetUserExpenses(string userId, DateTime targetMonth, out List<UserExpenseResponse>? response)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                response = null;
                return false;
            }

            if (_cacheStore.TryGetValue<IReadOnlyList<UserExpenseResponse>>(CacheHelper.GetUserExpensesKey(userId, targetMonth), out var cached) && cached != null)
            {
                response = cached.ToList();
                return true;
            }

            response = null;
            return false;
        }

        public void SetUserExpenses(string userId, DateTime targetMonth, List<UserExpenseResponse> response, long? expectedEpoch = null)
        {
            if (string.IsNullOrWhiteSpace(userId) || response == null)
                return;

            var snapshot = response.ToList().AsReadOnly();
            _cacheStore.Set(
                CacheHelper.GetUserExpensesKey(userId, targetMonth),
                (IReadOnlyList<UserExpenseResponse>)snapshot,
                UserExpensesTtl,
                expectedEpoch);
        }

        public long GetRoomLedgerEpoch(int roomId, string userId, DateTime targetMonth)
        {
            if (roomId <= 0 || string.IsNullOrWhiteSpace(userId))
                return 0;

            return _cacheStore.GetEpoch(CacheHelper.GetRoomLedgerKey(roomId, userId, targetMonth));
        }

        public bool TryGetRoomLedger(int roomId, string userId, DateTime targetMonth, out RoomExpenseResponse? response)
        {
            if (roomId <= 0 || string.IsNullOrWhiteSpace(userId))
            {
                response = null;
                return false;
            }

            return _cacheStore.TryGetValue(CacheHelper.GetRoomLedgerKey(roomId, userId, targetMonth), out response);
        }

        public void SetRoomLedger(int roomId, string userId, DateTime targetMonth, RoomExpenseResponse response, long? expectedEpoch = null)
        {
            if (roomId <= 0 || string.IsNullOrWhiteSpace(userId) || response == null)
                return;

            _cacheStore.Set(
                CacheHelper.GetRoomLedgerKey(roomId, userId, targetMonth),
                response,
                RoomLedgerTtl,
                expectedEpoch);
        }

        public long GetDashboardAnalyticsEpoch(int roomId, string userId, string range, bool summaryOnly)
        {
            if (roomId <= 0 || string.IsNullOrWhiteSpace(userId))
                return 0;

            return _cacheStore.GetEpoch(CacheHelper.GetDashboardAnalyticsKey(roomId, userId, range, summaryOnly));
        }

        public bool TryGetDashboardAnalytics(int roomId, string userId, string range, bool summaryOnly, out DashboardAnalyticsResponse? response)
        {
            if (roomId <= 0 || string.IsNullOrWhiteSpace(userId))
            {
                response = null;
                return false;
            }

            return _cacheStore.TryGetValue(CacheHelper.GetDashboardAnalyticsKey(roomId, userId, range, summaryOnly), out response);
        }

        public void SetDashboardAnalytics(int roomId, string userId, string range, bool summaryOnly, DashboardAnalyticsResponse response, long? expectedEpoch = null)
        {
            if (roomId <= 0 || string.IsNullOrWhiteSpace(userId) || response == null)
                return;

            _cacheStore.Set(
                CacheHelper.GetDashboardAnalyticsKey(roomId, userId, range, summaryOnly),
                response,
                DashboardAnalyticsTtl,
                expectedEpoch);
        }

        public long GetAiInsightsEpoch(int roomId, string userId, string range)
        {
            if (roomId <= 0 || string.IsNullOrWhiteSpace(userId))
                return 0;

            return _cacheStore.GetEpoch(CacheHelper.GetAiInsightsKey(roomId, userId, range));
        }

        public bool TryGetAiInsights(int roomId, string userId, string range, out AiInsightResponse? response)
        {
            if (roomId <= 0 || string.IsNullOrWhiteSpace(userId))
            {
                response = null;
                return false;
            }

            return _cacheStore.TryGetValue(CacheHelper.GetAiInsightsKey(roomId, userId, range), out response);
        }

        public void SetAiInsights(int roomId, string userId, string range, AiInsightResponse response, long? expectedEpoch = null)
        {
            if (roomId <= 0 || string.IsNullOrWhiteSpace(userId) || response == null)
                return;

            _cacheStore.Set(
                CacheHelper.GetAiInsightsKey(roomId, userId, range),
                response,
                DashboardAnalyticsTtl,
                expectedEpoch);
        }

        public long GetPortfolioEpoch(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return 0;

            return _cacheStore.GetEpoch(CacheHelper.GetPortfolioKey(userId));
        }

        public bool TryGetPortfolio(string userId, out PortfolioOverviewResponse? response)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                response = null;
                return false;
            }

            return _cacheStore.TryGetValue(CacheHelper.GetPortfolioKey(userId), out response);
        }

        public void SetPortfolio(string userId, PortfolioOverviewResponse response, long? expectedEpoch = null)
        {
            if (string.IsNullOrWhiteSpace(userId) || response == null)
                return;

            _cacheStore.Set(
                CacheHelper.GetPortfolioKey(userId),
                response,
                DashboardAnalyticsTtl,
                expectedEpoch);
        }

        public long GetUserHistoryBaseEpoch(string userId, DateTime targetMonth)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return 0;

            return _cacheStore.GetEpoch(CacheHelper.GetUserHistoryBaseKey(userId, targetMonth));
        }

        public bool TryGetUserHistoryBase(string userId, DateTime targetMonth, out List<HistoryFeedItemDto>? response)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                response = null;
                return false;
            }

            if (_cacheStore.TryGetValue<IReadOnlyList<HistoryFeedItemDto>>(CacheHelper.GetUserHistoryBaseKey(userId, targetMonth), out var cached) && cached != null)
            {
                response = cached.ToList();
                return true;
            }

            response = null;
            return false;
        }

        public void SetUserHistoryBase(string userId, DateTime targetMonth, List<HistoryFeedItemDto> response, long? expectedEpoch = null)
        {
            if (string.IsNullOrWhiteSpace(userId) || response == null)
                return;

            var snapshot = response.ToList().AsReadOnly();
            _cacheStore.Set(
                CacheHelper.GetUserHistoryBaseKey(userId, targetMonth),
                (IReadOnlyList<HistoryFeedItemDto>)snapshot,
                UserExpensesTtl,
                expectedEpoch);
        }

        internal static void ClearRoomAndUserMonthCaches(IAppCacheStore cacheStore, int roomId, DateTime month, IEnumerable<string?> affectedUserIds)
        {
            var keysToInvalidate = new List<string>
            {
                CacheHelper.GetMonthlyExpenseTrendKey(roomId, month)
            };

            foreach (var uid in NormalizeUserIds(affectedUserIds))
            {
                keysToInvalidate.Add(CacheHelper.GetRoomsUserKey(uid));
                keysToInvalidate.Add(CacheHelper.GetPortfolioKey(uid));
                keysToInvalidate.Add(CacheHelper.GetUserExpensesKey(uid, month));
                keysToInvalidate.Add(CacheHelper.GetUserHistoryBaseKey(uid, month));
                keysToInvalidate.Add(CacheHelper.GetRoomLedgerKey(roomId, uid, month));
                AddDashboardInvalidationKeys(keysToInvalidate, roomId, uid);
            }

            cacheStore.InvalidateRange(keysToInvalidate);
        }

        private static void AddDashboardInvalidationKeys(List<string> keys, int roomId, string userId)
        {
            foreach (var range in DashboardRanges)
            {
                keys.Add(CacheHelper.GetDashboardAnalyticsKey(roomId, userId, range, false));
                keys.Add(CacheHelper.GetDashboardAnalyticsKey(roomId, userId, range, true));
                keys.Add(CacheHelper.GetAiInsightsKey(roomId, userId, range));
            }
        }

        private static List<string> NormalizeUserIds(IEnumerable<string?>? affectedUserIds)
        {
            if (affectedUserIds == null)
                return new List<string>();

            return affectedUserIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id!)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        private static bool IsPastMonth(DateTime targetMonth)
        {
            var now = DateTimeProvider.NowIST;
            return targetMonth.Year < now.Year || (targetMonth.Year == now.Year && targetMonth.Month < now.Month);
        }
    }
}
