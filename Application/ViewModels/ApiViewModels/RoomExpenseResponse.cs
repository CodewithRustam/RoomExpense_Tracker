namespace Services.ViewModels.ApiViewModels
{
    public class RoomExpenseResponse
    {
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public List<string> AvailableMonths { get; set; } = new();
        public string SelectedMonth { get; set; } = string.Empty;
        public decimal TotalMonthlyExpense { get; set; }
        public string? CreatedByUserId { get; set; }
        public int TotalCount { get; set; }
        public int? Page { get; set; }
        public int? PageSize { get; set; }
        public bool HasMore { get; set; }
        public List<MemberExpenseSummary> MembersSummary { get; set; } = new();
        public List<ExpenseDetailResponse> Expenses { get; set; } = new();
    }

    public class ExpenseDetailResponse
    {
        public int ExpenseId { get; set; }
        public string Item { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public DateTime Date { get; set; }
        public string PayerName { get; set; } = string.Empty;
        public int PayerId { get; set; }
        public string Category { get; set; } = string.Empty;
        public string IconName { get; set; } = string.Empty;
        public bool IsEditShow { get; set; }
        public int SplitType { get; set; }
        public List<ExpenseSplitDto> Splits { get; set; } = new();
    }

    public class MemberExpenseSummary
    {
        public int MemberId { get; set; }
        public string MemberName { get; set; } = string.Empty;
        public DateTime JoinedDate { get; set; }
        public DateTime? LeftDate { get; set; }
        public bool IsPending { get; set; }
        public bool IsActive => LeftDate == null && !IsPending;
        public decimal TotalMemberExpense { get; set; }
        public decimal AmountReceived { get; set; }
        public decimal AmountPaid { get; set; }
        public decimal NetBalance { get; set; }
        public string BadgeText { get; set; } = string.Empty;
        public decimal BadgeAmount { get; set; }
        public bool IsSettleShow { get; set; }
    }
}
