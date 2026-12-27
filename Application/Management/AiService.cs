using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Services.Management
{
    public class AiService : IAiService
    {
        private const int MaxItemLength = 20;
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private static readonly HashSet<string> KnownCategories = new(StringComparer.OrdinalIgnoreCase)
        {
            "Non-Veg", "Dairy", "Pulses", "Grains", "Cooking Essentials", "Vegetables",
            "Fruits", "Beverages", "Ready-made Food", "Prepared Food", "Household Supplies",
            "Utilities", "Desserts", "Miscellaneous", "Online Orders", "Home Care",
            "Personal Care", "Pharmacy / Medicines", "Baby Products", "Pet Supplies",
            "Stationery", "Electronics"
        };

        private readonly HttpClient _httpClient;
        private readonly IConfiguration _configuration;
        private readonly IExpenseServices _expenseServices;
        private readonly IRoomServices _roomServices;
        private readonly IMemberRepository _memberRepository;
        private readonly IExpenseCacheService _cacheService;
        private readonly ICurrentUserService _currentUser;
        private readonly ILogger<AiService> _logger;

        public AiService(
            HttpClient httpClient,
            IConfiguration configuration,
            IExpenseServices expenseServices,
            IRoomServices roomServices,
            IMemberRepository memberRepository,
            IExpenseCacheService cacheService,
            ICurrentUserService currentUser,
            ILogger<AiService> logger)
        {
            _httpClient = httpClient;
            _configuration = configuration;
            _expenseServices = expenseServices;
            _roomServices = roomServices;
            _memberRepository = memberRepository;
            _cacheService = cacheService;
            _currentUser = currentUser;
            _logger = logger;
        }

        public async Task<ApiResponse<ParsedExpenseAiResponse>> ParseExpenseAsync(
            ParseExpenseAiRequest request,
            CancellationToken ct = default)
        {
            var userId = _currentUser.UserId;
            if (string.IsNullOrWhiteSpace(userId))
                return ApiResponse<ParsedExpenseAiResponse>.Fail(null, "User is not authenticated.");

            if (request == null || string.IsNullOrWhiteSpace(request.Text))
                return ApiResponse<ParsedExpenseAiResponse>.Fail(null, "Please describe the expense to parse.");

            var rawText = request.Text.Trim();
            if (rawText.Length > 300)
                rawText = rawText[..300];

            // Resolve rooms/members from UI hints when present, otherwise fetch lightweight context safely.
            var rooms = request.Rooms?.Where(r => r.RoomId > 0 && !string.IsNullOrWhiteSpace(r.Name)).ToList();
            if (rooms == null || rooms.Count == 0)
            {
                var userRooms = await _roomServices.GetRoomsForCurrentUser(ct);
                rooms = userRooms
                    .Where(r => r.RoomId > 0 && !string.IsNullOrWhiteSpace(r.Name))
                    .Select(r => new AiRoomHint { RoomId = r.RoomId, Name = r.Name! })
                    .ToList();
            }

            var targetRoomId = request.RoomId ?? rooms.FirstOrDefault()?.RoomId;
            var localParsed = ParseLocally(rawText, targetRoomId, rooms, request.Members);

            // Re-resolve DB members only if UI did not provide members and target room is known
            var members = request.Members;
            if ((members == null || members.Count == 0) && localParsed.RoomId.HasValue && localParsed.RoomId.Value > 0)
            {
                var dbMembers = await _memberRepository.GetMembersByRoomId(localParsed.RoomId.Value, userId, ct);
                members = dbMembers.Select(m => new AiMemberHint
                {
                    MemberId = m.MemberId,
                    Name = m.Name ?? $"Member {m.MemberId}",
                    IsCurrentUser = string.Equals(m.ApplicationUserId, userId, StringComparison.Ordinal)
                }).ToList();

                if (members.Count > 0)
                {
                    localParsed = ParseLocally(rawText, localParsed.RoomId, rooms, members);
                }
            }

            if (!IsGeminiConfigured())
            {
                return ApiResponse<ParsedExpenseAiResponse>.SuccessRes(localParsed, "Parsed locally.");
            }

            var aiResult = await TryParseWithGeminiAsync(rawText, localParsed, rooms, members, ct);
            if (aiResult != null)
            {
                return ApiResponse<ParsedExpenseAiResponse>.SuccessRes(aiResult, "Parsed with AI.");
            }

            return ApiResponse<ParsedExpenseAiResponse>.SuccessRes(localParsed, "Parsed with smart fallback.");
        }

        public async Task<ApiResponse<AiInsightResponse>> GetDashboardInsightsAsync(
            int roomId,
            string range = "6m",
            bool forceRefresh = false,
            CancellationToken ct = default)
        {
            var userId = _currentUser.UserId;
            if (roomId <= 0 || string.IsNullOrWhiteSpace(userId))
                return ApiResponse<AiInsightResponse>.Fail(null, "Invalid room ID.");

            var normalizedRange = NormalizeRange(range);

            if (!forceRefresh &&
                _cacheService.TryGetAiInsights(roomId, userId, normalizedRange, out var cached) &&
                cached != null)
            {
                return ApiResponse<AiInsightResponse>.SuccessRes(cached, "Fetched AI insights.");
            }

            long epoch = _cacheService.GetAiInsightsEpoch(roomId, userId, normalizedRange);

            var analyticsApiRes = await _expenseServices.GetDashboardAnalyticsAsync(roomId, normalizedRange, false, ct);
            if (!analyticsApiRes.Success ||
                analyticsApiRes is not ApiResponse<DashboardAnalyticsResponse> typedAnalytics ||
                typedAnalytics.Data == null)
            {
                return ApiResponse<AiInsightResponse>.Fail(null, analyticsApiRes.Message ?? "Failed to compute analytics.");
            }

            var analytics = typedAnalytics.Data;
            var fallbackInsight = BuildLocalInsights(analytics);

            AiInsightResponse finalInsight = fallbackInsight;
            if (analytics.TotalSpent > 0 && IsGeminiConfigured())
            {
                var aiInsight = await TryGenerateInsightsWithGeminiAsync(analytics, fallbackInsight, ct);
                if (aiInsight != null)
                {
                    finalInsight = aiInsight;
                }
            }

            _cacheService.SetAiInsights(roomId, userId, normalizedRange, finalInsight, epoch);
            return ApiResponse<AiInsightResponse>.SuccessRes(finalInsight, "Generated dashboard insights.");
        }

        private bool IsGeminiConfigured()
        {
            bool enabled = _configuration.GetValue("AiSettings:Enabled", true);
            var apiKey = _configuration["AiSettings:ApiKey"];
            return enabled && !string.IsNullOrWhiteSpace(apiKey);
        }

        private string GetGeminiModel()
        {
            var model = _configuration["AiSettings:Model"];
            return string.IsNullOrWhiteSpace(model) ? "gemini-2.5-flash-lite" : model.Trim();
        }

        private async Task<ParsedExpenseAiResponse?> TryParseWithGeminiAsync(
            string rawText,
            ParsedExpenseAiResponse localBaseline,
            List<AiRoomHint>? rooms,
            List<AiMemberHint>? members,
            CancellationToken ct)
        {
            try
            {
                var todayIst = DateTimeProvider.TodayIST.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var roomNames = rooms?.Select(r => r.Name).Distinct().Take(15).ToList() ?? new List<string>();
                var memberFirstNames = members?.Select(m => GetFirstName(m.Name)).Distinct().Take(20).ToList() ?? new List<string>();
                var categoriesList = string.Join(", ", KnownCategories);

                var prompt = $$"""
You are a strict expense parser for an Indian roommate expense splitter (currency INR).
Today's date (IST) is {{todayIst}}.
Available group names: {{JsonSerializer.Serialize(roomNames)}}
Available roommate first names: {{JsonSerializer.Serialize(memberFirstNames)}}
Valid categories: {{categoriesList}}

Parse this expense note into JSON with exact keys:
{
  "item": "short concise item title, 3 to 20 characters max",
  "amount": number or null,
  "date": "YYYY-MM-DD",
  "category": "one of valid categories above",
  "roomName": "exact matching group name or null",
  "splitType": 0,
  "participantNames": ["matched first names, or empty array if everyone"],
  "exactShares": { "MemberFirstName": number } or null,
  "confidence": 0.0 to 1.0,
  "note": "brief 1-sentence summary <= 70 chars"
}
Rules:
- Keep "item" clean (no numbers, no dates, no 'paid', no 'split with'), max 20 chars.
- "splitType": 0 = equal, 1 = exact amounts (only if user specifies different numbers per person), 2 = percentage.
- For "me", "my", "myself" or solo expense ("just me", "only me"), include "ME_TOKEN" in participantNames.
- For everyone/all, keep participantNames empty.

Expense note: {{JsonSerializer.Serialize(rawText)}}
""";

                var rawJson = await CallGeminiJsonAsync(prompt, ct);
                if (string.IsNullOrWhiteSpace(rawJson))
                    return null;

                var parsed = JsonSerializer.Deserialize<GeminiParseDto>(rawJson, JsonOptions);
                if (parsed == null)
                    return null;

                var response = new ParsedExpenseAiResponse
                {
                    Item = ClampItem(string.IsNullOrWhiteSpace(parsed.Item) ? localBaseline.Item : parsed.Item!),
                    Amount = parsed.Amount is > 0 ? Math.Round(parsed.Amount.Value, 2) : localBaseline.Amount,
                    Date = NormalizeDateString(parsed.Date, localBaseline.Date),
                    RoomId = localBaseline.RoomId,
                    RoomName = localBaseline.RoomName,
                    SplitType = parsed.SplitType is >= 0 and <= 2 ? parsed.SplitType.Value : localBaseline.SplitType,
                    Confidence = Math.Clamp(parsed.Confidence ?? 0.9, 0.4, 0.99),
                    Source = "ai",
                    Note = !string.IsNullOrWhiteSpace(parsed.Note)
                        ? ClampString(parsed.Note!, 90)
                        : localBaseline.Note
                };

                // Category & icon verification
                if (!string.IsNullOrWhiteSpace(parsed.Category) && KnownCategories.TryGetValue(parsed.Category.Trim(), out var canonicalCat))
                {
                    response.Category = canonicalCat;
                }
                else
                {
                    response.Category = CategoryMapper.GetCategoryFromItem(response.Item);
                }
                response.IconName = CategoryMapper.GetIconForCategory(response.Category);

                // Room resolution
                if (!string.IsNullOrWhiteSpace(parsed.RoomName) && rooms != null)
                {
                    var matchedRoom = rooms.FirstOrDefault(r =>
                        string.Equals(r.Name.Trim(), parsed.RoomName.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (matchedRoom != null)
                    {
                        response.RoomId = matchedRoom.RoomId;
                        response.RoomName = matchedRoom.Name;
                    }
                }

                // Member & split resolution
                ResolveSplitsFromGemini(parsed, response, members, localBaseline);

                return response;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Gemini expense parsing failed; using local fallback.");
                return null;
            }
        }

        private async Task<AiInsightResponse?> TryGenerateInsightsWithGeminiAsync(
            DashboardAnalyticsResponse analytics,
            AiInsightResponse fallback,
            CancellationToken ct)
        {
            try
            {
                // Anonymize roommate names before sending to external free-tier LLM (no PII, emails, or real names).
                int otherCounter = 1;
                var anonymizedMembers = analytics.Members.Select(m => new
                {
                    role = m.IsCurrentUser ? "You" : $"Member {otherCounter++}",
                    paid = Math.Round(m.TotalPaid, 0),
                    fairShare = Math.Round(m.FairShare, 0),
                    net = Math.Round(m.NetAmount, 0)
                }).ToList();

                var anonymizedPayload = new
                {
                    period = analytics.PeriodLabel,
                    totalGroupSpendInr = Math.Round(analytics.TotalSpent, 0),
                    previousPeriodSpendInr = Math.Round(analytics.PreviousPeriodTotal, 0),
                    changePercent = analytics.PercentageChange,
                    yourPaidInr = Math.Round(analytics.YourTotalPaid, 0),
                    yourShareInr = Math.Round(analytics.YourTotalShare, 0),
                    yourNetPositionInr = Math.Round(analytics.YourPeriodNet, 0),
                    expenseCount = analytics.ExpenseCount,
                    avgPerMonthInr = Math.Round(analytics.AverageSpend, 0),
                    peakPeriod = analytics.PeakPeriodLabel,
                    peakAmountInr = Math.Round(analytics.PeakPeriodAmount, 0),
                    topCategories = analytics.Categories.Take(5).Select(c => new
                    {
                        c.CategoryName,
                        totalInr = Math.Round(c.TotalAmount, 0),
                        sharePct = c.Percentage,
                        count = c.Count
                    }),
                    members = anonymizedMembers
                };

                var prompt = $$"""
You are a concise personal finance coach inside an Indian roommate expense tracker (currency ₹ / INR).
Analyze this anonymized group summary and output JSON ONLY with exact keys:
{
  "headline": "punchy 4-8 word headline",
  "summary": "1 concise sentence <= 125 chars summarizing spend & your split status",
  "highlights": ["bullet 1 <= 75 chars", "bullet 2 <= 75 chars", "bullet 3 <= 75 chars"],
  "actionTip": "1 practical actionable saving or settlement tip <= 100 chars",
  "sentiment": "positive" | "warning" | "neutral"
}
Rules:
- Always format amounts with ₹ and comma separators where natural.
- Positive sentiment if spend decreased or you are balanced/ahead; warning if spend jumped > 20% or net deficit is high.
- Do not invent numbers not present in the payload.

Data: {{JsonSerializer.Serialize(anonymizedPayload)}}
""";

                var rawJson = await CallGeminiJsonAsync(prompt, ct);
                if (string.IsNullOrWhiteSpace(rawJson))
                    return null;

                var dto = JsonSerializer.Deserialize<GeminiInsightDto>(rawJson, JsonOptions);
                if (dto == null || string.IsNullOrWhiteSpace(dto.Headline) || string.IsNullOrWhiteSpace(dto.Summary))
                    return null;

                var highlights = (dto.Highlights ?? new List<string>())
                    .Where(h => !string.IsNullOrWhiteSpace(h))
                    .Select(h => ClampString(h.Trim(), 95))
                    .Take(3)
                    .ToList();

                if (highlights.Count == 0)
                    highlights = fallback.Highlights;

                var sentiment = (dto.Sentiment ?? fallback.Sentiment).Trim().ToLowerInvariant();
                if (sentiment != "positive" && sentiment != "warning" && sentiment != "neutral")
                    sentiment = fallback.Sentiment;

                return new AiInsightResponse
                {
                    RoomId = analytics.RoomId,
                    RoomName = analytics.RoomName,
                    Range = analytics.Range,
                    PeriodLabel = analytics.PeriodLabel,
                    Headline = ClampString(dto.Headline.Trim(), 70),
                    Summary = ClampString(dto.Summary.Trim(), 150),
                    Highlights = highlights,
                    ActionTip = !string.IsNullOrWhiteSpace(dto.ActionTip)
                        ? ClampString(dto.ActionTip.Trim(), 120)
                        : fallback.ActionTip,
                    Sentiment = sentiment,
                    Source = "ai",
                    GeneratedAt = DateTimeProvider.NowIST
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Gemini insight generation failed; using local analytics insights.");
                return null;
            }
        }

        private async Task<string?> CallGeminiJsonAsync(string prompt, CancellationToken ct)
        {
            var apiKey = _configuration["AiSettings:ApiKey"]?.Trim();
            if (string.IsNullOrWhiteSpace(apiKey))
                return null;

            var model = GetGeminiModel();
            var url = $"v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";

            var body = new
            {
                contents = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[] { new { text = prompt } }
                    }
                },
                generationConfig = new
                {
                    temperature = 0.2,
                    maxOutputTokens = 380,
                    responseMimeType = "application/json"
                }
            };

            using var response = await _httpClient.PostAsJsonAsync(url, body, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Gemini API returned HTTP {StatusCode} for model {Model}.", (int)response.StatusCode, model);
                return null;
            }

            var payload = await response.Content.ReadFromJsonAsync<GeminiGenerateContentResponse>(JsonOptions, ct);
            var text = payload?.Candidates?
                .FirstOrDefault()?
                .Content?
                .Parts?
                .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.Text))?
                .Text;

            if (string.IsNullOrWhiteSpace(text))
                return null;

            return StripMarkdownJsonFences(text);
        }

        private static string StripMarkdownJsonFences(string raw)
        {
            var trimmed = raw.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                trimmed = Regex.Replace(trimmed, @"^```(?:json)?\s*", "", RegexOptions.IgnoreCase);
                trimmed = Regex.Replace(trimmed, @"\s*```$", "");
            }
            return trimmed.Trim();
        }

        internal static ParsedExpenseAiResponse ParseLocally(
            string rawText,
            int? defaultRoomId,
            List<AiRoomHint>? rooms,
            List<AiMemberHint>? members)
        {
            var todayIst = DateTimeProvider.TodayIST;
            DateTime parsedDate = todayIst;
            string working = rawText;

            // 1. Extract date phrases
            var explicitIso = Regex.Match(working, @"\b(20\d{2}-\d{2}-\d{2})\b");
            var explicitDmy = Regex.Match(working, @"\b(\d{1,2})[/-](\d{1,2})(?:[/-](20\d{2}|\d{2}))?\b");
            if (explicitIso.Success && DateTime.TryParseExact(explicitIso.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var isoDate))
            {
                parsedDate = isoDate;
                working = working.Remove(explicitIso.Index, explicitIso.Length);
            }
            else if (explicitDmy.Success &&
                     int.TryParse(explicitDmy.Groups[1].Value, out int day) &&
                     int.TryParse(explicitDmy.Groups[2].Value, out int month))
            {
                int year = todayIst.Year;
                if (explicitDmy.Groups[3].Success && int.TryParse(explicitDmy.Groups[3].Value, out int y))
                    year = y < 100 ? 2000 + y : y;

                if (month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
                {
                    parsedDate = new DateTime(year, month, day);
                    working = working.Remove(explicitDmy.Index, explicitDmy.Length);
                }
            }
            else if (Regex.IsMatch(working, @"\bday before yesterday\b", RegexOptions.IgnoreCase))
            {
                parsedDate = todayIst.AddDays(-2);
                working = Regex.Replace(working, @"\bday before yesterday\b", " ", RegexOptions.IgnoreCase);
            }
            else if (Regex.IsMatch(working, @"\byesterday\b", RegexOptions.IgnoreCase))
            {
                parsedDate = todayIst.AddDays(-1);
                working = Regex.Replace(working, @"\byesterday\b", " ", RegexOptions.IgnoreCase);
            }
            else if (Regex.IsMatch(working, @"\btoday\b", RegexOptions.IgnoreCase))
            {
                parsedDate = todayIst;
                working = Regex.Replace(working, @"\btoday\b", " ", RegexOptions.IgnoreCase);
            }
            else
            {
                var weekdayMatch = Regex.Match(working, @"\b(?:last\s+)?(monday|tuesday|wednesday|thursday|friday|saturday|sunday)\b", RegexOptions.IgnoreCase);
                if (weekdayMatch.Success && Enum.TryParse<DayOfWeek>(weekdayMatch.Groups[1].Value, true, out var targetDow))
                {
                    int diff = ((int)todayIst.DayOfWeek - (int)targetDow + 7) % 7;
                    if (diff == 0 && weekdayMatch.Value.StartsWith("last", StringComparison.OrdinalIgnoreCase))
                        diff = 7;
                    parsedDate = todayIst.AddDays(-diff);
                    working = working.Remove(weekdayMatch.Index, weekdayMatch.Length);
                }
            }

            // 2. Match room name if mentioned
            int? resolvedRoomId = defaultRoomId;
            string? resolvedRoomName = rooms?.FirstOrDefault(r => r.RoomId == defaultRoomId)?.Name;
            if (rooms != null && rooms.Count > 0)
            {
                foreach (var room in rooms.OrderByDescending(r => r.Name.Length))
                {
                    if (room.Name.Length < 3) continue;
                    var roomRegex = new Regex($@"(?:\b(?:in|for|group|room)\s+)?\b{Regex.Escape(room.Name)}\b", RegexOptions.IgnoreCase);
                    if (roomRegex.IsMatch(working))
                    {
                        resolvedRoomId = room.RoomId;
                        resolvedRoomName = room.Name;
                        working = roomRegex.Replace(working, " ");
                        break;
                    }
                }
            }

            // 3. Detect participant names & split mode
            int splitType = 0;
            var participantIds = new List<int>();
            var splits = new List<AiParsedSplitItem>();

            bool soloExpense = Regex.IsMatch(working, @"\b(?:only\s+me|just\s+me|myself|solo|personal)\b", RegexOptions.IgnoreCase);
            if (soloExpense && members != null)
            {
                var self = members.FirstOrDefault(m => m.IsCurrentUser);
                if (self != null)
                    participantIds.Add(self.MemberId);
                working = Regex.Replace(working, @"\b(?:only\s+me|just\s+me|myself|solo|personal)\b", " ", RegexOptions.IgnoreCase);
            }
            else if (members != null && members.Count > 0)
            {
                // Look for explicit per-member exact amounts like "Rahul 200 me 300"
                foreach (var m in members)
                {
                    var first = GetFirstName(m.Name);
                    if (string.IsNullOrWhiteSpace(first)) continue;

                    var exactMemberAmt = Regex.Match(working, $@"\b{Regex.Escape(first)}\b\s*(?:₹|rs\.?)?\s*(\d+(?:\.\d{{1,2}})?)", RegexOptions.IgnoreCase);
                    if (exactMemberAmt.Success && decimal.TryParse(exactMemberAmt.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val > 0)
                    {
                        splits.Add(new AiParsedSplitItem { MemberId = m.MemberId, MemberName = m.Name, Value = val });
                        participantIds.Add(m.MemberId);
                    }
                    else if (Regex.IsMatch(working, $@"\b{Regex.Escape(first)}\b", RegexOptions.IgnoreCase))
                    {
                        participantIds.Add(m.MemberId);
                    }
                }

                // Check "me <amount>" when user mentions exact share for self
                var selfMember = members.FirstOrDefault(m => m.IsCurrentUser);
                if (selfMember != null)
                {
                    var meAmt = Regex.Match(working, @"\b(?:me|my|i)\b\s*(?:₹|rs\.?)?\s*(\d+(?:\.\d{1,2})?)", RegexOptions.IgnoreCase);
                    if (meAmt.Success && decimal.TryParse(meAmt.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var selfVal) && selfVal > 0)
                    {
                        if (!splits.Any(s => s.MemberId == selfMember.MemberId))
                            splits.Add(new AiParsedSplitItem { MemberId = selfMember.MemberId, MemberName = selfMember.Name, Value = selfVal });
                        if (!participantIds.Contains(selfMember.MemberId))
                            participantIds.Add(selfMember.MemberId);
                    }
                }

                if (splits.Count >= 2)
                {
                    splitType = 1;
                }
                else
                {
                    splits.Clear();
                    if (participantIds.Count > 0 && Regex.IsMatch(working, @"\b(?:split\s+with|with|between)\b", RegexOptions.IgnoreCase) && selfMember != null && !participantIds.Contains(selfMember.MemberId))
                    {
                        participantIds.Insert(0, selfMember.MemberId);
                    }
                }
            }

            // Strip member mentions & split words from item description
            if (members != null)
            {
                foreach (var m in members)
                {
                    var first = GetFirstName(m.Name);
                    if (first.Length >= 2)
                        working = Regex.Replace(working, $@"\b{Regex.Escape(first)}\b(?:\s*(?:₹|rs\.?)?\s*\d+(?:\.\d{{1,2}})?)?", " ", RegexOptions.IgnoreCase);
                }
            }
            working = Regex.Replace(working, @"\b(?:me|my)\b\s*(?:₹|rs\.?)?\s*\d+(?:\.\d{1,2})?", " ", RegexOptions.IgnoreCase);
            working = Regex.Replace(working, @"\b(?:split\s+equally|split\s+with|divided\s+by|equally|split|between|with\s+me)\b", " ", RegexOptions.IgnoreCase);

            // 4. Extract total Amount
            decimal? amount = null;
            var currencyMatch = Regex.Match(working, @"(?:₹|rs\.?|inr)\s*(\d+(?:,\d{3})*(?:\.\d{1,2})?)", RegexOptions.IgnoreCase);
            if (currencyMatch.Success)
            {
                var cleanNum = currencyMatch.Groups[1].Value.Replace(",", "");
                if (decimal.TryParse(cleanNum, NumberStyles.Any, CultureInfo.InvariantCulture, out var amt) && amt > 0)
                {
                    amount = Math.Round(amt, 2);
                    working = working.Remove(currencyMatch.Index, currencyMatch.Length);
                }
            }
            else
            {
                var numMatch = Regex.Match(working, @"\b(\d+(?:,\d{3})*(?:\.\d{1,2})?)\b");
                if (numMatch.Success)
                {
                    var cleanNum = numMatch.Groups[1].Value.Replace(",", "");
                    if (decimal.TryParse(cleanNum, NumberStyles.Any, CultureInfo.InvariantCulture, out var amt) && amt > 0)
                    {
                        amount = Math.Round(amt, 2);
                        working = working.Remove(numMatch.Index, numMatch.Length);
                    }
                }
            }

            // If user entered exact member amounts without a separate total ("Rahul 200 me 300 dinner"), sum them!
            if ((!amount.HasValue || amount <= 0) && splitType == 1 && splits.Count >= 2)
            {
                amount = splits.Sum(s => s.Value ?? 0m);
            }

            // Clean up remaining text for Item
            working = Regex.Replace(working, @"\b(?:paid|spent|bought|ordered|added|pay|cost|total|amount|rupees?|bucks|for|on|at|the|a|an|of|and|with|me|i)\b", " ", RegexOptions.IgnoreCase);
            working = Regex.Replace(working, @"[^\w\s&/+-]", " ");
            working = Regex.Replace(working, @"\s+", " ").Trim();

            var item = ClampItem(ToTitleCaseClean(string.IsNullOrWhiteSpace(working) ? "Expense" : working));
            if (item.Length < 3)
                item = "Expense";

            var category = CategoryMapper.GetCategoryFromItem(item);
            var icon = CategoryMapper.GetIconForCategory(category);

            double confidence = 0.45;
            if (amount.HasValue && amount > 0) confidence += 0.30;
            if (!string.Equals(item, "Expense", StringComparison.OrdinalIgnoreCase)) confidence += 0.15;
            if (!string.Equals(category, "Miscellaneous", StringComparison.OrdinalIgnoreCase)) confidence += 0.08;

            var noteParts = new List<string>();
            if (amount.HasValue) noteParts.Add($"₹{amount.Value:0.##}");
            if (!string.IsNullOrWhiteSpace(item)) noteParts.Add(item);
            if (participantIds.Count > 0) noteParts.Add($"{participantIds.Count} split");

            return new ParsedExpenseAiResponse
            {
                Item = item,
                Amount = amount,
                Date = parsedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Category = category,
                IconName = icon,
                RoomId = resolvedRoomId,
                RoomName = resolvedRoomName,
                SplitType = splitType,
                ParticipantMemberIds = participantIds.Distinct().ToList(),
                Splits = splits,
                Confidence = Math.Min(confidence, 0.96),
                Source = "local",
                Note = noteParts.Count > 0 ? $"Detected: {string.Join(" · ", noteParts)}" : "Parsed locally"
            };
        }

        private static void ResolveSplitsFromGemini(
            GeminiParseDto parsed,
            ParsedExpenseAiResponse response,
            List<AiMemberHint>? members,
            ParsedExpenseAiResponse localBaseline)
        {
            if (members == null || members.Count == 0)
            {
                response.ParticipantMemberIds = localBaseline.ParticipantMemberIds;
                response.Splits = localBaseline.Splits;
                return;
            }

            if (parsed.ParticipantNames != null && parsed.ParticipantNames.Count > 0)
            {
                var ids = new List<int>();
                foreach (var name in parsed.ParticipantNames)
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var clean = name.Trim();
                    if (clean.Equals("ME_TOKEN", StringComparison.OrdinalIgnoreCase) ||
                        clean.Equals("me", StringComparison.OrdinalIgnoreCase) ||
                        clean.Equals("you", StringComparison.OrdinalIgnoreCase))
                    {
                        var self = members.FirstOrDefault(m => m.IsCurrentUser);
                        if (self != null) ids.Add(self.MemberId);
                        continue;
                    }

                    var matched = members.FirstOrDefault(m =>
                        m.Name.Contains(clean, StringComparison.OrdinalIgnoreCase) ||
                        GetFirstName(m.Name).Equals(clean, StringComparison.OrdinalIgnoreCase));
                    if (matched != null)
                        ids.Add(matched.MemberId);
                }

                response.ParticipantMemberIds = ids.Distinct().ToList();
            }
            else
            {
                response.ParticipantMemberIds = localBaseline.ParticipantMemberIds;
            }

            if (parsed.ExactShares != null && parsed.ExactShares.Count > 0)
            {
                var exactSplits = new List<AiParsedSplitItem>();
                foreach (var kv in parsed.ExactShares)
                {
                    if (kv.Value <= 0) continue;
                    var matched = members.FirstOrDefault(m =>
                        m.Name.Contains(kv.Key, StringComparison.OrdinalIgnoreCase) ||
                        GetFirstName(m.Name).Equals(kv.Key, StringComparison.OrdinalIgnoreCase) ||
                        (kv.Key.Equals("me", StringComparison.OrdinalIgnoreCase) && m.IsCurrentUser));
                    if (matched != null)
                    {
                        exactSplits.Add(new AiParsedSplitItem
                        {
                            MemberId = matched.MemberId,
                            MemberName = matched.Name,
                            Value = Math.Round(kv.Value, 2)
                        });
                    }
                }

                if (exactSplits.Count > 0)
                {
                    response.Splits = exactSplits;
                    response.ParticipantMemberIds = exactSplits.Select(s => s.MemberId).Distinct().ToList();
                    if (response.SplitType == 0)
                        response.SplitType = 1;
                }
            }
        }

        internal static AiInsightResponse BuildLocalInsights(DashboardAnalyticsResponse analytics)
        {
            if (analytics.ExpenseCount == 0 || analytics.TotalSpent <= 0)
            {
                return new AiInsightResponse
                {
                    RoomId = analytics.RoomId,
                    RoomName = analytics.RoomName,
                    Range = analytics.Range,
                    PeriodLabel = analytics.PeriodLabel,
                    Headline = $"Quiet period in {analytics.RoomName}",
                    Summary = $"No expenses logged in {analytics.PeriodLabel.ToLowerInvariant()} yet.",
                    Highlights = new List<string>
                    {
                        "Use Quick Fill AI in + Add Expense to log bills in one sentence.",
                        "Category and member trends appear automatically as expenses are added."
                    },
                    ActionTip = "Try logging your next bill with natural text like 'Wifi bill 999 today'.",
                    Sentiment = "neutral",
                    Source = "local",
                    GeneratedAt = DateTimeProvider.NowIST
                };
            }

            var topCategory = analytics.Categories.OrderByDescending(c => c.TotalAmount).FirstOrDefault();
            string sentiment = "neutral";
            string headline;

            if (analytics.PercentageChange.HasValue)
            {
                var pct = analytics.PercentageChange.Value;
                if (pct <= -10m)
                {
                    sentiment = "positive";
                    headline = $"Spending dropped {Math.Abs(pct):0.#}% vs prior period";
                }
                else if (pct >= 20m)
                {
                    sentiment = "warning";
                    headline = $"Spending rose {pct:0.#}% vs prior period";
                }
                else
                {
                    sentiment = Math.Abs(analytics.YourPeriodNet) < 50 ? "positive" : "neutral";
                    headline = topCategory != null
                        ? $"{topCategory.CategoryName} leads your {analytics.PeriodLabel.ToLowerInvariant()} spend"
                        : $"{analytics.RoomName} spend stays steady";
                }
            }
            else
            {
                headline = topCategory != null
                    ? $"{topCategory.CategoryName} accounts for {topCategory.Percentage:0.#}% of spend"
                    : $"₹{analytics.TotalSpent:N0} spent across {analytics.ExpenseCount} expenses";
            }

            var absNet = Math.Abs(analytics.YourPeriodNet);
            string netPhrase = analytics.YourPeriodNet > 5
                ? $"you are ahead by ₹{absNet:N0}"
                : analytics.YourPeriodNet < -5
                    ? $"you owe ₹{absNet:N0} toward fair share"
                    : "your share is nearly balanced";

            var summary = $"₹{analytics.TotalSpent:N0} logged across {analytics.ExpenseCount} txn{(analytics.ExpenseCount == 1 ? "" : "s")}; {netPhrase}.";

            var highlights = new List<string>();
            if (topCategory != null)
            {
                highlights.Add($"Top category: {topCategory.CategoryName} at ₹{topCategory.TotalAmount:N0} ({topCategory.Percentage:0.#}%).");
            }
            if (analytics.PeakPeriodAmount > 0 && !string.IsNullOrWhiteSpace(analytics.PeakPeriodLabel))
            {
                highlights.Add($"Peak month was {analytics.PeakPeriodLabel} (₹{analytics.PeakPeriodAmount:N0} vs ₹{analytics.AverageSpend:N0} avg).");
            }
            if (analytics.PreviousPeriodTotal > 0 && analytics.PercentageChange.HasValue)
            {
                var dir = analytics.PercentageChange.Value >= 0 ? "up" : "down";
                highlights.Add($"Pace is {dir} {Math.Abs(analytics.PercentageChange.Value):0.#}% from prior ₹{analytics.PreviousPeriodTotal:N0}.");
            }

            string actionTip;
            if (analytics.YourPeriodNet < -100)
            {
                actionTip = $"Settle ₹{absNet:N0} on the Ledger page to balance out your group share.";
            }
            else if (topCategory != null && topCategory.Percentage >= 40m)
            {
                actionTip = $"{topCategory.CategoryName} takes {topCategory.Percentage:0.#}% of the budget — watch recurring orders there.";
            }
            else if (analytics.YourPeriodNet > 100)
            {
                actionTip = $"You fronted ₹{absNet:N0} extra this period; remind roommates before month-end.";
            }
            else
            {
                actionTip = "Your group spending and splits look well balanced across members.";
            }

            return new AiInsightResponse
            {
                RoomId = analytics.RoomId,
                RoomName = analytics.RoomName,
                Range = analytics.Range,
                PeriodLabel = analytics.PeriodLabel,
                Headline = headline,
                Summary = summary,
                Highlights = highlights.Take(3).ToList(),
                ActionTip = actionTip,
                Sentiment = sentiment,
                Source = "local",
                GeneratedAt = DateTimeProvider.NowIST
            };
        }

        private static string NormalizeRange(string? range)
        {
            return (range ?? "6m").Trim().ToLowerInvariant() switch
            {
                "9m" or "9" => "9m",
                "1y" or "12m" or "12" or "1" => "1y",
                _ => "6m"
            };
        }

        private static string NormalizeDateString(string? candidate, string fallback)
        {
            if (!string.IsNullOrWhiteSpace(candidate) &&
                DateTime.TryParseExact(candidate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                return parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            return fallback;
        }

        private static string GetFirstName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            var parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? parts[0] : name.Trim();
        }

        private static string ToTitleCaseClean(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "Expense";
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(w => char.ToUpperInvariant(w[0]) + (w.Length > 1 ? w[1..] : string.Empty));
            return string.Join(' ', words);
        }

        private static string ClampItem(string text)
        {
            var trimmed = Regex.Replace(text.Trim(), @"\s+", " ");
            if (trimmed.Length <= MaxItemLength)
                return trimmed;

            int lastSpace = trimmed.LastIndexOf(' ', MaxItemLength);
            if (lastSpace >= 6)
                return trimmed[..lastSpace].Trim();

            return trimmed[..MaxItemLength].Trim();
        }

        private static string ClampString(string text, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var clean = Regex.Replace(text.Trim(), @"\s+", " ");
            return clean.Length <= maxLen ? clean : clean[..(maxLen - 1)].TrimEnd() + "…";
        }

        private sealed class GeminiGenerateContentResponse
        {
            public List<GeminiCandidate>? Candidates { get; set; }
        }

        private sealed class GeminiCandidate
        {
            public GeminiContent? Content { get; set; }
        }

        private sealed class GeminiContent
        {
            public List<GeminiPart>? Parts { get; set; }
        }

        private sealed class GeminiPart
        {
            public string? Text { get; set; }
        }

        private sealed class GeminiParseDto
        {
            public string? Item { get; set; }
            public decimal? Amount { get; set; }
            public string? Date { get; set; }
            public string? Category { get; set; }
            public string? RoomName { get; set; }
            public int? SplitType { get; set; }
            public List<string>? ParticipantNames { get; set; }
            public Dictionary<string, decimal>? ExactShares { get; set; }
            public double? Confidence { get; set; }
            public string? Note { get; set; }
        }

        private sealed class GeminiInsightDto
        {
            public string? Headline { get; set; }
            public string? Summary { get; set; }
            public List<string>? Highlights { get; set; }
            public string? ActionTip { get; set; }
            public string? Sentiment { get; set; }
        }
    }
}
