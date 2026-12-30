namespace Services.ViewModels.ApiViewModels
{
    public class MonthlyExpensesTrendResponse
    {
        public List<string> Months { get; set; } = new();
        public string SelectedMonthCode { get; set; } = string.Empty;
        public string SelectedMonthLabel { get; set; } = string.Empty;
        public string PreviousMonthCode { get; set; } = string.Empty;
        public string PreviousMonthLabel { get; set; } = string.Empty;
        public string NextMonthCode { get; set; } = string.Empty;
        public string NextMonthLabel { get; set; } = string.Empty;
        public bool CanNavigateNext { get; set; }
        public List<MonthOptionDto> AvailableMonthOptions { get; set; } = new();
        public decimal MonthlyTotal { get; set; }
        public string? TopCategoryName { get; set; }
        public decimal TopCategoryAmount { get; set; }
        public string? TopCategoryIcon { get; set; }
        public string? TopSpenderName { get; set; }
        public decimal TopSpenderAmount { get; set; }
        public string? LatestActiveMonthCode { get; set; }
        public string? LatestActiveMonthLabel { get; set; }
        public bool HasData { get; set; }
        public bool IsRemovedMember { get; set; }
        public List<MemberExpenses> Members { get; set; } = new();
        public List<CategoryMonthlyExpense> CategoryExpenses { get; set; } = new();
        public List<TopSpend> TopSpends { get; set; } = new();
    }

    public class MemberExpenses
    {
        public string Name { get; set; } = string.Empty;
        public string Initials { get; set; } = "M";
        public decimal SharePercentage { get; set; }
        public string ColorHex { get; set; } = "#6366f1";
        public List<decimal> MonthlyExpenses { get; set; } = new();
    }

    public class CategoryMonthlyExpense
    {
        public string CategoryName { get; set; } = string.Empty;
        public List<decimal> MonthlyTotals { get; set; } = new();
        public decimal Percentage { get; set; }
        public string MonthLabel { get; set; } = string.Empty;
        public string IconName { get; set; } = string.Empty;
        public string ColorHex { get; set; } = "#6366f1";
        public string BadgeClass { get; set; } = "badge-default";
        public string GradientClass { get; set; } = "cat-grad-misc";
    }

    public class TopSpend
    {
        public string CategoryName { get; set; } = string.Empty;
        public List<decimal> MonthlyTotals { get; set; } = new();
        public decimal TotalAmount { get; set; }
        public decimal Percentage { get; set; }
        public string DateLabel { get; set; } = string.Empty;
        public string IconName { get; set; } = string.Empty;
        public string ColorHex { get; set; } = "#6366f1";
        public string BadgeClass { get; set; } = "badge-default";
        public string GradientClass { get; set; } = "cat-grad-misc";
    }
}