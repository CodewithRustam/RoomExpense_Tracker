namespace Services.ViewModels.ApiViewModels
{
    public class ParseExpenseAiRequest
    {
        public string Text { get; set; } = string.Empty;
        public int? RoomId { get; set; }
        public List<AiRoomHint>? Rooms { get; set; }
        public List<AiMemberHint>? Members { get; set; }
    }

    public class AiRoomHint
    {
        public int RoomId { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class AiMemberHint
    {
        public int MemberId { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool IsCurrentUser { get; set; }
    }

    public class AiParsedSplitItem
    {
        public int MemberId { get; set; }
        public string MemberName { get; set; } = string.Empty;
        public decimal? Value { get; set; }
    }

    public class ParsedExpenseAiResponse
    {
        public string Item { get; set; } = string.Empty;
        public decimal? Amount { get; set; }
        public string Date { get; set; } = string.Empty;
        public string Category { get; set; } = "Miscellaneous";
        public string IconName { get; set; } = string.Empty;
        public int? RoomId { get; set; }
        public string? RoomName { get; set; }
        public int SplitType { get; set; } = 0;
        public List<int> ParticipantMemberIds { get; set; } = new();
        public List<AiParsedSplitItem> Splits { get; set; } = new();
        public double Confidence { get; set; }
        public string Source { get; set; } = "local";
        public string Note { get; set; } = string.Empty;
    }

    public class AiInsightResponse
    {
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public string Range { get; set; } = "6m";
        public string PeriodLabel { get; set; } = string.Empty;
        public string Headline { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public List<string> Highlights { get; set; } = new();
        public string ActionTip { get; set; } = string.Empty;
        public string Sentiment { get; set; } = "neutral";
        public string Source { get; set; } = "local";
        public DateTime GeneratedAt { get; set; }
    }
}
