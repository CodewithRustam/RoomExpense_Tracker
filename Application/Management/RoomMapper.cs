namespace Services.Management
{
    public class RoomMapper : IRoomMapper
    {
        public IReadOnlyList<RoomResponse> MapToRoomResponses(IReadOnlyList<RoomSummaryDto> rooms)
        {
            if (rooms == null || rooms.Count == 0)
                return Array.Empty<RoomResponse>();

            var mapped = rooms.Select(r =>
            {
                bool isDisabled = r.IsDeleted || r.IsRemovedForCurrentUser;
                string? latestMonthCode = null;
                if (!string.IsNullOrWhiteSpace(r.LatestMonthLabel) &&
                    DateTime.TryParseExact(r.LatestMonthLabel.Trim(), "yyyy-MMM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedMonth))
                {
                    latestMonthCode = parsedMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                }

                return new RoomResponse
                {
                    RoomId = r.RoomId,
                    Name = r.Name,
                    CreatedByUserId = r.CreatedByUserId,
                    CreatedDate = r.CreatedDate,
                    MemberNames = string.Join(", ", r.MemberNames),
                    TotalAmount = r.TotalAmount,
                    UserExpenseCount = r.UserExpenseCount,
                    Recent10DayExpenseCount = r.Recent10DayExpenseCount,
                    LastUserExpenseDate = r.LastUserExpenseDate,
                    Type = "Private",
                    IconName = string.Empty,
                    Status = r.IsDeleted ? "Deleted" : (r.IsRemovedForCurrentUser ? "Removed" : "Active"),
                    Month = r.LatestMonthLabel,
                    LatestActiveMonthCode = latestMonthCode,
                    IsDisabled = isDisabled,
                    CanAddExpense = !isDisabled
                };
            })
            .OrderBy(r => r.IsDisabled ? 1 : 0)
            .ThenByDescending(r => r.UserExpenseCount + r.Recent10DayExpenseCount)
            .ThenByDescending(r => r.LastUserExpenseDate ?? DateTime.MinValue)
            .ThenByDescending(r => r.RoomId)
            .ToList();

            var preferred = mapped.FirstOrDefault(r => !r.IsDisabled) ?? mapped.FirstOrDefault();
            if (preferred != null)
            {
                preferred.IsPreferred = true;
            }

            return mapped;
        }

        public IReadOnlyList<RoomResponse> MapToRoomResponses(IReadOnlyList<Room> rooms)
        {
            if (rooms == null || !rooms.Any()) return Array.Empty<RoomResponse>();

            return rooms.Select(r =>
            {
                if (r.Expenses == null || !r.Expenses.Any())
                {
                    return new RoomResponse
                    {
                        RoomId = r.RoomId,
                        Name = r.Name ?? string.Empty,
                        CreatedByUserId = r.CreatedByUserId,
                        CreatedDate = r.CreatedDate,
                        MemberNames = string.Join(", ", r.Members.Select(m => m.Name)),
                        TotalAmount = 0,
                        Type = "Private", // Consider moving this to an Enum in the future
                        IconName = string.Empty,
                        Status = r.IsDeleted ? "Deleted" : "Active"
                    };
                }

                var lastExpenseDate = r.Expenses.Max(e => e.Date);

                var totalAmount = r.Expenses
                    .Where(e => e.Date.Month == lastExpenseDate.Month &&
                                e.Date.Year == lastExpenseDate.Year &&
                                e.IsDeleted != true)
                    .Sum(e => e.Amount);

                return new RoomResponse
                {
                    RoomId = r.RoomId,
                    Name = r.Name ?? string.Empty,
                    CreatedByUserId = r.CreatedByUserId,
                    CreatedDate = r.CreatedDate,
                    MemberNames = string.Join(", ", r.Members.Select(m => m.Name)),
                    TotalAmount = totalAmount,
                    Type = "Private",
                    IconName = string.Empty,
                    Status = r.IsDeleted ? "Deleted" : "Active",
                    Month = new DateTime(lastExpenseDate.Year, lastExpenseDate.Month, 1).ToString("yyyy-MMM")
                };
            }).ToList();
        }
    }
}
