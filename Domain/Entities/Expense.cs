using ExpenseTrakcerHepler;

namespace Domain.Entities
{
    public class Expense : IAuditableEntity
    {
        public int ExpenseId { get; set; }
        [Required]
        public int MemberId { get; set; }
        [Required]
        public string? Item { get; set; }
        [Required]
        [Range(0.01, double.MaxValue, ErrorMessage = "Amount must be greater than zero")]
        public decimal Amount { get; set; }
        public DateTime Date { get; set; }
        [Required]
        public int RoomId { get; set; }
        public bool? IsDeleted { get; set; } = false;
        public bool IsNonSplitExpense { get; set; }
        public int? OwedToMemberId { get; set; }
        public int? OweToMemberId { get; set; }
        public string? Category { get; set; }
        public SplitType SplitType { get; set; } = SplitType.Equal;
        public Room Room { get; set; }
        public Member Member { get; set; }
        public ICollection<ExpenseSplit> ExpenseSplits { get; set; } = new List<ExpenseSplit>();

        public DateTime CreatedDate { get; set; } = DateTimeProvider.NowIST;
        public string? CreatedByUserId { get; set; }
        public DateTime? UpdatedDate { get; set; }
        public string? UpdatedByUserId { get; set; }
    }
}