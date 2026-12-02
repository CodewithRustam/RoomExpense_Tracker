namespace Services.ViewModels.ApiViewModels
{
    public class DashboardAnalyticsResponse
    {
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public string Range { get; set; } = "6m";
        public string PeriodLabel { get; set; } = "Last 6 Months";
        public decimal TotalSpent { get; set; }
        public decimal PreviousPeriodTotal { get; set; }
        public decimal? PercentageChange { get; set; }
        public decimal YourTotalPaid { get; set; }
        public decimal YourTotalShare { get; set; }
        public decimal YourPeriodNet { get; set; }
        public int ExpenseCount { get; set; }
        public decimal AverageSpend { get; set; }
        public string PeakPeriodLabel { get; set; } = string.Empty;
        public decimal PeakPeriodAmount { get; set; }
        public List<DashboardTrendPointVM> Trend { get; set; } = new();
        public List<DashboardCategoryVM> Categories { get; set; } = new();
        public List<DashboardMemberVM> Members { get; set; } = new();
        public List<DashboardRecentExpenseVM> RecentExpenses { get; set; } = new();
    }

    public class DashboardTrendPointVM
    {
        public string Label { get; set; } = string.Empty;
        public string TooltipLabel { get; set; } = string.Empty;
        public decimal Total { get; set; }
        public decimal YourPaid { get; set; }
        public int ExpenseCount { get; set; }
    }

    public class DashboardCategoryVM
    {
        public string CategoryName { get; set; } = string.Empty;
        public decimal TotalAmount { get; set; }
        public decimal Percentage { get; set; }
        public int Count { get; set; }
        public string IconName { get; set; } = string.Empty;
    }

    public class DashboardMemberVM
    {
        public int MemberId { get; set; }
        public string MemberName { get; set; } = string.Empty;
        public decimal TotalPaid { get; set; }
        public decimal FairShare { get; set; }
        public decimal NetAmount { get; set; }
        public int ExpenseCount { get; set; }
        public bool IsCurrentUser { get; set; }
    }

    public class DashboardRecentExpenseVM
    {
        public int ExpenseId { get; set; }
        public string Item { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string IconName { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public DateTime Date { get; set; }
        public string PayerName { get; set; } = string.Empty;
        public string SplitType { get; set; } = string.Empty;
    }
}
