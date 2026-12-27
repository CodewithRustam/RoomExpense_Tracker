namespace Services.ViewModels.ApiViewModels
{
    public class UserExpenseResponse
    {
        public string Item { get; set; } = string.Empty;
        public string RoomName { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public DateTime ExpenseDate { get; set; }
        public string IconName { get; set; } = string.Empty;
    }
}
