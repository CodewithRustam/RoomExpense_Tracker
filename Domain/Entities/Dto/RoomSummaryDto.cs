namespace Domain.Entities.Dto
{
    public class RoomSummaryDto
    {
        public int RoomId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? CreatedByUserId { get; set; }
        public DateTime CreatedDate { get; set; }
        public bool IsDeleted { get; set; }
        public bool IsRemovedForCurrentUser { get; set; }
        public int UserExpenseCount { get; set; }
        public int Recent10DayExpenseCount { get; set; }
        public DateTime? LastUserExpenseDate { get; set; }
        public IReadOnlyList<string> MemberNames { get; set; } = Array.Empty<string>();
        public decimal TotalAmount { get; set; }
        public string? LatestMonthLabel { get; set; }
    }
}
