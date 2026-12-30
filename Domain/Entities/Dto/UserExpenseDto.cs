namespace Domain.Entities.Dto
{
    public class UserExpenseDto
    {
        public int ExpenseId { get; set; }
        public int RoomId { get; set; }
        public string Item { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public DateTime ExpenseDate { get; set; }
        public string? MemberName { get; set; }
        public string? RoomName { get; set; }
        public string? Category { get; set; }
        public bool IsRemovedRoom { get; set; }
    }

    public class UserSettlementActivityDto
    {
        public int SettlementId { get; set; }
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public DateTime SettlementDate { get; set; }
        public DateTime SettlementForDate { get; set; }
        public string CounterpartyName { get; set; } = string.Empty;
        public bool IsOutgoing { get; set; }
        public bool IsRemovedRoom { get; set; }
    }

    public class UserLifetimeStatsDto
    {
        public int ExpensesCount { get; set; }
        public decimal TotalPaid { get; set; }
    }
}
