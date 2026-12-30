namespace Services.ViewModels.ApiViewModels
{
    public class MonthlyExpensesTrendResponse
    {
        public List<string> Months { get; set; } = new();
        public string SelectedMonthCode { get; set; } = string.Empty;
        public string SelectedMonthLabel { get; set; } = string.Empty;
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
        public List<decimal> MonthlyExpenses { get; set; } = new();
    }

    public class CategoryMonthlyExpense
    {
        public string CategoryName { get; set; } = string.Empty;
        public List<decimal> MonthlyTotals { get; set; } = new();
        public string IconName { get; set; } = string.Empty; // Added icon name
    }

    public class TopSpend
    {
        public string CategoryName { get; set; } = string.Empty;
        public List<decimal> MonthlyTotals { get; set; } = new();
        public decimal TotalAmount { get; set; }
        public string IconName { get; set; } = string.Empty; // Added icon name
    }
}