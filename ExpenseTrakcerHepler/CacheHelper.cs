namespace ExpenseTrakcerHepler
{
    public static class CacheHelper
    {
        public static string GetRoomsUserKey(string? userId) => $"RoomsForUser_{userId}";
        public static string GetUserExpensesKey(string? userId, DateTime targetMonth) => $"UserExpenses_{userId}_{targetMonth:yyyyMM}";
        public static string GetMonthlyExpenseTrendKey(int roomId, DateTime targetMonth) => $"MonthlyExpensesTrend_Room_{roomId}_{targetMonth:yyyyMM}";
    }
}
