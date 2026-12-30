namespace Services.ViewModels.ApiViewModels
{
    public class PortfolioOverviewResponse
    {
        public string GreetingText { get; set; } = "Hello,";
        public string ServerTodayIst { get; set; } = string.Empty;
        public string CurrentMonthLabel { get; set; } = string.Empty;
        public decimal TotalManagedVolume { get; set; }
        public decimal ThisMonthGroupSpend { get; set; }
        public decimal ThisMonthYourPaid { get; set; }
        public decimal YourNetBalance { get; set; }
        public decimal OwedToYouTotal { get; set; }
        public decimal YouOweTotal { get; set; }
        public int ActiveGroupsCount { get; set; }
        public int RemovedGroupsCount { get; set; }
        public int TotalGroupsCount { get; set; }
        public int PendingInvitationsCount { get; set; }
    }
}
