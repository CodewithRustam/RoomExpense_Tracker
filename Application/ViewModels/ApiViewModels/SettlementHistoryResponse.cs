namespace Services.ViewModels.ApiViewModels
{
    public class SettlementHistoryResponse
    {
        public int SettlementId { get; set; }
        public int RoomId { get; set; }
        public int PayerMemberId { get; set; }
        public string PayerName { get; set; } = string.Empty;
        public int PaidToMemberId { get; set; }
        public string ReceiverName { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public DateTime SettlementDate { get; set; }
        public DateTime SettlementForDate { get; set; }
        public string MonthLabel { get; set; } = string.Empty;
        public bool CanDelete { get; set; }
    }

    public class ExportFileResult
    {
        public byte[] Content { get; set; } = Array.Empty<byte>();
        public string ContentType { get; set; } = "application/octet-stream";
        public string FileName { get; set; } = string.Empty;
    }
}
