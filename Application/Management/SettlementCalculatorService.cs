namespace Services.Management
{
    public class SettlementCalculatorService : ISettlementCalculatorService
    {
        public List<SettlementDetail> ComputeSettlementsForMember(Dictionary<int, decimal> balancesDict, IReadOnlyList<Member> members, int targetMemberId)
        {
            var settlements = new List<SettlementDetail>();

            if (!balancesDict.TryGetValue(targetMemberId, out decimal targetBalance) || Math.Abs(targetBalance) < 0.5m)
                return settlements;

            var creditors = new List<(int Id, decimal Balance, string Name)>();
            var debtors = new List<(int Id, decimal Balance, string Name)>();

            foreach (var member in members)
            {
                if (member.MemberId == targetMemberId) continue;

                var memberName = member.Name ?? "Member";
                var balance = balancesDict.GetValueOrDefault(member.MemberId, 0m);
                if (balance > 0) creditors.Add((member.MemberId, balance, memberName));
                else if (balance < 0) debtors.Add((member.MemberId, Math.Abs(balance), memberName));
            }

            if (creditors.Count > 0) creditors.Sort((a, b) => b.Balance.CompareTo(a.Balance));
            if (debtors.Count > 0) debtors.Sort((a, b) => b.Balance.CompareTo(a.Balance));

            if (targetBalance < 0)
            {
                var amountToPay = Math.Abs(targetBalance);

                amountToPay = ProcessSettlements(amountToPay, creditors, settlements);
                if (amountToPay > 0)
                {
                    ProcessSettlements(amountToPay, debtors, settlements);
                }
            }

            return settlements;
        }

        private decimal ProcessSettlements(decimal amountToPay, List<(int Id, decimal Balance, string Name)> targets, List<SettlementDetail> settlements)
        {
            int i = 0;
            while (amountToPay > 0 && i < targets.Count)
            {
                var settleAmount = Math.Min(amountToPay, targets[i].Balance);
                if (settleAmount > 0)
                {
                    settlements.Add(new SettlementDetail
                    {
                        ToMemberId = targets[i].Id,
                        ToMemberName = targets[i].Name,
                        Amount = settleAmount
                    });
                    amountToPay -= settleAmount;
                }
                i++;
            }
            return amountToPay;
        }

        public List<MemberExpenseSummary> CalculateMemberExpenseSummary(IReadOnlyList<ExpenseRecordDto> expenses, IReadOnlyList<Settlement> settlements, IReadOnlyList<Member> members, string? currentUserId)
        {
            var summaries = new List<MemberExpenseSummary>();
            if (members == null || !members.Any()) return summaries;

            int totalMemberCount = members.Count;
            var memberOwedShares = new Dictionary<int, decimal>();
            foreach (var m in members) memberOwedShares[m.MemberId] = 0m;

            foreach (var exp in expenses)
            {
                if (exp.Splits != null && exp.Splits.Count > 0)
                {
                    foreach (var split in exp.Splits)
                    {
                        if (memberOwedShares.ContainsKey(split.MemberId))
                        {
                            memberOwedShares[split.MemberId] += split.OwedAmount;
                        }
                        else
                        {
                            memberOwedShares[split.MemberId] = split.OwedAmount;
                        }
                    }
                }
                else
                {
                    // Fallback for legacy expenses that have no write-time splits:
                    // Only divide among members who were in the room on this expense date!
                    var eligibleMembers = members.Where(m =>
                        !m.IsPending &&
                        m.JoinedDate.Date <= exp.Date.Date &&
                        (m.LeftDate == null || m.LeftDate.Value.Date >= exp.Date.Date)
                    ).ToList();
                    if (eligibleMembers.Count == 0) eligibleMembers = members.Where(m => !m.IsPending).ToList();
                    if (eligibleMembers.Count == 0) eligibleMembers = members.ToList();

                    int eligibleCount = eligibleMembers.Count;
                    decimal fallbackShare = eligibleCount > 0 ? Math.Round(exp.Amount / eligibleCount, 2) : 0m;
                    decimal totalAllocated = fallbackShare * eligibleCount;
                    decimal remainder = exp.Amount - totalAllocated;

                    for (int i = 0; i < eligibleMembers.Count; i++)
                    {
                        var mId = eligibleMembers[i].MemberId;
                        decimal mShare = fallbackShare + (i == 0 ? remainder : 0m);
                        if (memberOwedShares.ContainsKey(mId))
                        {
                            memberOwedShares[mId] += mShare;
                        }
                        else
                        {
                            memberOwedShares[mId] = mShare;
                        }
                    }
                }
            }

            foreach (var member in members)
            {
                var totalMemberExpense = expenses.Where(e => e.PayerId == member.MemberId).Sum(e => e.Amount);
                var amountPaid = settlements.Where(s => s.MemberId == member.MemberId).Sum(s => s.Amount);
                var amountReceived = settlements.Where(s => s.PaidToMemberId == member.MemberId).Sum(s => s.Amount);

                decimal memberOwedShare = memberOwedShares.GetValueOrDefault(member.MemberId, 0m);

                decimal netBalance = (totalMemberExpense + amountPaid) - amountReceived - memberOwedShare;

                bool isSettled = Math.Abs(netBalance) < 0.5m;
                bool isPendingInvite = member.IsPending && member.LeftDate == null;

                summaries.Add(new MemberExpenseSummary
                {
                    MemberId = member.MemberId,
                    MemberName = member.Name ?? "Member",
                    JoinedDate = member.JoinedDate,
                    LeftDate = member.LeftDate,
                    JoinedDateIst = member.JoinedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    LeftDateIst = member.LeftDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    IsPending = isPendingInvite,
                    TotalMemberExpense = totalMemberExpense,
                    AmountPaid = amountPaid,
                    AmountReceived = amountReceived,
                    NetBalance = isPendingInvite ? 0 : (isSettled ? 0 : netBalance),
                    BadgeText = isPendingInvite ? "Pending" : (isSettled ? "Settled up" : (netBalance > 0 ? "Owed" : "Owe")),
                    BadgeAmount = (isPendingInvite || isSettled) ? 0 : Math.Abs(netBalance),
                    IsSettleShow = !isPendingInvite && member.ApplicationUserId == currentUserId
                });
            }

            return summaries;
        }
    }
}