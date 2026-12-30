namespace Services.ViewModels.ApiViewModels
{
    public class UserHistoryFeedResponse
    {
        public List<MonthOptionDto> AvailableMonthOptions { get; set; } = new();
        public string SelectedMonthCode { get; set; } = string.Empty;
        public string SelectedMonthLabel { get; set; } = string.Empty;
        public string PreviousMonthCode { get; set; } = string.Empty;
        public string PreviousMonthLabel { get; set; } = string.Empty;
        public string NextMonthCode { get; set; } = string.Empty;
        public string NextMonthLabel { get; set; } = string.Empty;
        public bool HasPrevious { get; set; }
        public bool HasNext { get; set; }
        public string ActiveType { get; set; } = "all";
        public int? SelectedRoomId { get; set; }
        public string SearchQuery { get; set; } = string.Empty;
        public int TotalCount { get; set; }
        public decimal TotalActivity { get; set; }
        public decimal TotalSpent { get; set; }
        public decimal TotalReceived { get; set; }
        public decimal NetFlow { get; set; }
        public HistoryFeedItemDto? LargestEntry { get; set; }
        public List<HistoryRoomBreakdownDto> RoomBreakdown { get; set; } = new();
        public List<HistoryDateGroupDto> DateGroups { get; set; } = new();
    }

    public class HistoryRoomBreakdownDto
    {
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public decimal TotalAmount { get; set; }
        public decimal Percentage { get; set; }
        public int Count { get; set; }
    }

    public class HistoryDateGroupDto
    {
        public string DateKey { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public decimal TotalAmount { get; set; }
        public int Count { get; set; }
        public List<HistoryFeedItemDto> Items { get; set; } = new();
    }

    public class HistoryFeedItemDto
    {
        public int? ExpenseId { get; set; }
        public int? SettlementId { get; set; }
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string IconName { get; set; } = string.Empty;
        public string ColorHex { get; set; } = "#6366f1";
        public string BadgeClass { get; set; } = "badge-default";
        public string GradientClass { get; set; } = "cat-grad-misc";
        public decimal Amount { get; set; }
        public string Direction { get; set; } = "debit"; // "debit" | "credit"
        public string EntryType { get; set; } = "expense"; // "expense" | "settlement"
        public DateTime Date { get; set; }
        public string DateIso { get; set; } = string.Empty;
        public bool IsRemovedRoom { get; set; }
    }
}
