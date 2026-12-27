namespace Services.Management
{
    internal static class RoomPdfReportBuilder
    {
        private static readonly CultureInfo InCulture = CultureInfo.GetCultureInfo("en-IN");

        // Cohesive corporate fintech palette
        private const string BrandDark = "#0F172A";       // Slate 900
        private const string TableHeaderBg = "#1E293B";   // Slate 800
        private const string AccentIndigo = "#4F46E5";    // Indigo 600
        private const string AccentSoftBg = "#EEF2FF";    // Indigo 50
        private const string SurfaceTint = "#F8FAFC";     // Slate 50
        private const string SurfaceMuted = "#F1F5F9";    // Slate 100
        private const string BorderLight = "#E2E8F0";     // Slate 200
        private const string BorderMedium = "#CBD5E1";    // Slate 300
        private const string TextPrimary = "#0F172A";     // Slate 900
        private const string TextSecondary = "#475569";   // Slate 600
        private const string TextMuted = "#64748B";       // Slate 500
        private const string PositiveText = "#047857";    // Emerald 700
        private const string PositiveBg = "#ECFDF5";      // Emerald 50
        private const string NegativeText = "#BE123C";    // Rose 700
        private const string NegativeBg = "#FFF1F2";      // Rose 50

        public static byte[] Build(
            string roomName,
            DateTime targetMonth,
            IReadOnlyList<ExpenseRecordDto> expenses,
            IReadOnlyList<Settlement> settlements,
            List<MemberExpenseSummary> memberSummaries,
            Dictionary<int, string> memberNames)
        {
            QuestPDF.Settings.License = LicenseType.Community;

            string displayPeriod = targetMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
            string shortPeriod = targetMonth.ToString("yyyy-MMM", CultureInfo.InvariantCulture);
            string generatedAt = $"{DateTimeProvider.NowIST:dd MMM yyyy, HH:mm} IST";

            var orderedExpenses = expenses
                .OrderBy(e => e.Date)
                .ThenBy(e => e.ExpenseId)
                .ToList();

            var orderedSettlements = settlements
                .OrderBy(s => s.SettlementDate)
                .ThenBy(s => s.SettlementId)
                .ToList();

            decimal totalSpend = orderedExpenses.Sum(e => e.Amount);
            int txnCount = orderedExpenses.Count;
            decimal avgPerTxn = txnCount > 0 ? totalSpend / txnCount : 0m;
            int memberCount = memberSummaries.Count;
            decimal avgPerMember = memberCount > 0 ? totalSpend / memberCount : 0m;
            decimal unsettledVolume = memberSummaries
                .Where(m => m.NetBalance > 0.01m)
                .Sum(m => m.NetBalance);

            var categoryStats = orderedExpenses
                .GroupBy(e => string.IsNullOrWhiteSpace(e.Category) ? "General" : e.Category.Trim())
                .Select(g => new CategoryBreakdownItem(
                    g.Key,
                    g.Count(),
                    g.Sum(x => x.Amount),
                    totalSpend > 0 ? (double)(g.Sum(x => x.Amount) / totalSpend) : 0d))
                .OrderByDescending(c => c.Total)
                .ToList();

            var suggestedSettlements = BuildSuggestedSettlements(memberSummaries);

            using var ms = new MemoryStream();
            Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(26);
                    page.PageColor(Colors.White);
                    page.DefaultTextStyle(x => x.FontSize(9).FontColor(TextPrimary));

                    page.Header().Column(headerCol =>
                    {
                        // Page 1 Hero Header
                        headerCol.Item().ShowOnce().Column(hero =>
                        {
                            hero.Item().Height(3).Background(AccentIndigo);
                            hero.Item().Background(BrandDark).PaddingVertical(13).PaddingHorizontal(16).Row(row =>
                            {
                                row.RelativeItem().Column(left =>
                                {
                                    left.Item().Text("MONTHLY EXPENSE STATEMENT")
                                        .FontSize(7.5f)
                                        .SemiBold()
                                        .LetterSpacing(0.08f)
                                        .FontColor("#94A3B8");
                                    left.Item().PaddingTop(3).Text(roomName)
                                        .FontSize(17)
                                        .Bold()
                                        .FontColor(Colors.White);
                                    left.Item().PaddingTop(3).Text($"Statement Period: {displayPeriod} ({shortPeriod})  ·  Currency: INR")
                                        .FontSize(8.5f)
                                        .FontColor("#CBD5E1");
                                });

                                row.ConstantItem(120).AlignRight().AlignMiddle().Column(right =>
                                {
                                    right.Item().AlignRight().Background(AccentIndigo).CornerRadius(4).PaddingVertical(5).PaddingHorizontal(10)
                                        .Text(displayPeriod.ToUpperInvariant())
                                        .FontSize(8)
                                        .Bold()
                                        .FontColor(Colors.White);
                                    right.Item().PaddingTop(5).AlignRight()
                                        .Text($"{memberCount} Members  ·  {txnCount} Txns")
                                        .FontSize(7.5f)
                                        .FontColor("#94A3B8");
                                });
                            });
                            hero.Item().Height(10);
                        });

                        // Page 2+ Compact Continuation Header
                        headerCol.Item().SkipOnce().PaddingBottom(8).Column(cont =>
                        {
                            cont.Item().Row(row =>
                            {
                                row.RelativeItem().Text(text =>
                                {
                                    text.Span(roomName).SemiBold().FontSize(9.5f).FontColor(TextPrimary);
                                    text.Span("  ·  Expense Statement").FontSize(8.5f).FontColor(TextMuted);
                                });
                                row.ConstantItem(130).AlignRight()
                                    .Text(displayPeriod)
                                    .SemiBold()
                                    .FontSize(8.5f)
                                    .FontColor(AccentIndigo);
                            });
                            cont.Item().PaddingTop(5).LineHorizontal(0.75f).LineColor(BorderMedium);
                        });
                    });

                    page.Content().Column(col =>
                    {
                        col.Spacing(11);

                        // KPI Summary Strip
                        col.Item().Row(row =>
                        {
                            row.Spacing(8);
                            row.RelativeItem().Element(c => RenderKpiCard(
                                c,
                                "TOTAL GROUP SPEND",
                                $"INR {FormatAmt(totalSpend)}",
                                $"{txnCount} recorded {(txnCount == 1 ? "expense" : "expenses")}",
                                AccentIndigo));

                            row.RelativeItem().Element(c => RenderKpiCard(
                                c,
                                "PER MEMBER AVG",
                                $"INR {FormatAmt(avgPerMember)}",
                                $"Across {memberCount} {(memberCount == 1 ? "member" : "members")}",
                                "#0EA5E9"));

                            row.RelativeItem().Element(c => RenderKpiCard(
                                c,
                                "AVG TRANSACTION",
                                $"INR {FormatAmt(avgPerTxn)}",
                                categoryStats.Count > 0 ? $"Top: {categoryStats[0].Category}" : "No categories",
                                "#8B5CF6"));

                            bool isAllSettled = unsettledVolume <= 0.01m;
                            row.RelativeItem().Element(c => RenderKpiCard(
                                c,
                                "PENDING SETTLEMENT",
                                isAllSettled ? "Settled" : $"INR {FormatAmt(unsettledVolume)}",
                                isAllSettled ? "All balances cleared" : $"{suggestedSettlements.Count} {(suggestedSettlements.Count == 1 ? "transfer" : "transfers")} needed",
                                isAllSettled ? PositiveText : "#F59E0B"));
                        });

                        // Section 1: Member Balances
                        col.Item().Column(sec =>
                        {
                            sec.Item().Element(c => RenderSectionHeading(c, "Member Balances", "Individual outlays, settlements, and net position"));
                            sec.Item().PaddingTop(6).Element(c => RenderMemberBalancesTable(c, memberSummaries, totalSpend));

                            if (suggestedSettlements.Count > 0)
                            {
                                sec.Item().PaddingTop(7).Background(AccentSoftBg).Border(0.75f).BorderColor("#C7D2FE").CornerRadius(4).PaddingVertical(7).PaddingHorizontal(10).Row(r =>
                                {
                                    r.ConstantItem(132).AlignMiddle().Text("SETTLEMENT GUIDE")
                                        .FontSize(7.5f)
                                        .Bold()
                                        .LetterSpacing(0.05f)
                                        .FontColor(AccentIndigo);
                                    r.RelativeItem().AlignMiddle().Text(string.Join("    •    ",
                                        suggestedSettlements.Select(s => $"{s.FromName} -> {s.ToName}: INR {FormatAmt(s.Amount)}")))
                                        .FontSize(8.5f)
                                        .SemiBold()
                                        .FontColor(TextPrimary);
                                });
                            }
                        });

                        // Section 2: Category Breakdown
                        if (categoryStats.Count > 0)
                        {
                            col.Item().Column(sec =>
                            {
                                sec.Item().Element(c => RenderSectionHeading(c, "Category Breakdown", "Share of total monthly spend"));
                                sec.Item().PaddingTop(6).Element(c => RenderCategoryBreakdown(c, categoryStats));
                            });
                        }

                        // Section 3: Detailed Expense Ledger
                        col.Item().Column(sec =>
                        {
                            sec.Item().Element(c => RenderSectionHeading(
                                c,
                                "Detailed Expense Ledger",
                                txnCount > 0 ? $"{txnCount} transactions sorted chronologically" : "No transactions"));

                            if (orderedExpenses.Count == 0)
                            {
                                sec.Item().PaddingTop(6).Background(SurfaceTint).Border(0.75f).BorderColor(BorderLight).CornerRadius(4).Padding(16)
                                    .AlignCenter().Text("No expenses recorded for this month.")
                                    .FontSize(9.5f).FontColor(TextMuted);
                            }
                            else
                            {
                                sec.Item().PaddingTop(6).Element(c => RenderExpensesTable(c, orderedExpenses, totalSpend));
                            }
                        });

                        // Section 4: Recorded Settlements
                        if (orderedSettlements.Count > 0)
                        {
                            col.Item().Column(sec =>
                            {
                                sec.Item().Element(c => RenderSectionHeading(
                                    c,
                                    "Settlement History",
                                    $"{orderedSettlements.Count} recorded {(orderedSettlements.Count == 1 ? "payment" : "payments")}"));
                                sec.Item().PaddingTop(6).Element(c => RenderSettlementsTable(c, orderedSettlements, memberNames));
                            });
                        }
                    });

                    page.Footer().PaddingTop(8).Column(footer =>
                    {
                        footer.Item().LineHorizontal(0.5f).LineColor(BorderMedium);
                        footer.Item().PaddingTop(5).Row(row =>
                        {
                            row.RelativeItem().Text($"RoomExpense Tracker  ·  Generated on {generatedAt}")
                                .FontSize(7.5f)
                                .FontColor(TextMuted);

                            row.ConstantItem(90).AlignRight().Text(text =>
                            {
                                text.Span("Page ").FontSize(7.5f).FontColor(TextMuted);
                                text.CurrentPageNumber().FontSize(7.5f).SemiBold().FontColor(TextSecondary);
                                text.Span(" of ").FontSize(7.5f).FontColor(TextMuted);
                                text.TotalPages().FontSize(7.5f).SemiBold().FontColor(TextSecondary);
                            });
                        });
                    });
                });
            })
            .GeneratePdf(ms);

            return ms.ToArray();
        }

        private static void RenderKpiCard(
            IContainer container,
            string label,
            string value,
            string subtitle,
            string accentColor)
        {
            container
                .Background(SurfaceTint)
                .Border(0.75f)
                .BorderColor(BorderLight)
                .CornerRadius(6)
                .PaddingVertical(9)
                .PaddingHorizontal(10)
                .Column(inner =>
                {
                    inner.Item().Row(r =>
                    {
                        r.ConstantItem(20).Height(2.5f).Background(accentColor).CornerRadius(1.5f);
                        r.RelativeItem();
                    });
                    inner.Item().PaddingTop(5).Text(label)
                        .FontSize(6.8f)
                        .SemiBold()
                        .LetterSpacing(0.05f)
                        .FontColor(TextMuted);
                    inner.Item().PaddingTop(3).Text(value)
                        .FontSize(11.5f)
                        .Bold()
                        .FontColor(TextPrimary);
                    inner.Item().PaddingTop(2).Text(subtitle)
                        .FontSize(7.2f)
                        .FontColor(TextSecondary);
                });
        }

        private static void RenderSectionHeading(IContainer container, string title, string subtitle)
        {
            container.Row(row =>
            {
                row.ConstantItem(3).Height(14).Background(AccentIndigo);
                row.RelativeItem().PaddingLeft(7).AlignMiddle().Row(r =>
                {
                    r.RelativeItem().Text(title)
                        .FontSize(10.5f)
                        .Bold()
                        .FontColor(TextPrimary);
                    r.ConstantItem(220).AlignRight().AlignMiddle().Text(subtitle)
                        .FontSize(7.8f)
                        .FontColor(TextMuted);
                });
            });
        }

        private static void RenderMemberBalancesTable(
            IContainer container,
            List<MemberExpenseSummary> memberSummaries,
            decimal totalSpend)
        {
            container.Border(0.75f).BorderColor(BorderLight).Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(2.1f);
                    columns.ConstantColumn(84);
                    columns.ConstantColumn(84);
                    columns.ConstantColumn(88);
                    columns.ConstantColumn(82);
                });

                table.Header(h =>
                {
                    h.Cell().Element(HeaderCell).Text("MEMBER").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).AlignRight().Text("PAID (INR)").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).AlignRight().Text("SETTLED NET").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).AlignRight().Text("BALANCE (INR)").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).AlignCenter().Text("STATUS").Style(HeaderTextStyle());
                });

                decimal totalSettledNet = 0m;
                decimal totalBalance = 0m;

                for (int i = 0; i < memberSummaries.Count; i++)
                {
                    var m = memberSummaries[i];
                    decimal settledNet = m.AmountPaid - m.AmountReceived;
                    totalSettledNet += settledNet;
                    totalBalance += m.NetBalance;

                    string rowBg = i % 2 == 1 ? SurfaceTint : Colors.White;
                    bool receives = m.NetBalance > 0.01m;
                    bool owes = m.NetBalance < -0.01m;

                    string balanceColor = receives ? PositiveText : owes ? NegativeText : TextSecondary;
                    string balanceText = receives
                        ? $"+{FormatAmt(m.NetBalance)}"
                        : owes
                            ? $"-{FormatAmt(Math.Abs(m.NetBalance))}"
                            : "0.00";

                    string statusLabel = receives ? "Receives" : owes ? "Owes" : "Settled";
                    string statusBg = receives ? PositiveBg : owes ? NegativeBg : SurfaceMuted;
                    string statusFg = receives ? PositiveText : owes ? NegativeText : TextSecondary;

                    table.Cell().Element(c => BodyCell(c, rowBg)).AlignMiddle().Text(m.MemberName).SemiBold().FontColor(TextPrimary);
                    table.Cell().Element(c => BodyCell(c, rowBg)).AlignMiddle().AlignRight().Text(FormatAmt(m.TotalMemberExpense)).FontColor(TextPrimary);
                    table.Cell().Element(c => BodyCell(c, rowBg)).AlignMiddle().AlignRight().Text(FormatSigned(settledNet)).FontColor(TextSecondary);
                    table.Cell().Element(c => BodyCell(c, rowBg)).AlignMiddle().AlignRight().Text(balanceText).SemiBold().FontColor(balanceColor);
                    table.Cell().Element(c => BodyCell(c, rowBg)).AlignMiddle().AlignCenter()
                        .Background(statusBg).CornerRadius(3).PaddingVertical(2).PaddingHorizontal(7)
                        .Text(statusLabel).FontSize(7.5f).SemiBold().FontColor(statusFg);
                }

                // Footer Total Row
                table.Cell().Element(TotalRowCell).Text($"Total ({memberSummaries.Count} members)").Bold().FontColor(TextPrimary);
                table.Cell().Element(TotalRowCell).AlignRight().Text(FormatAmt(totalSpend)).Bold().FontColor(TextPrimary);
                table.Cell().Element(TotalRowCell).AlignRight().Text(FormatSigned(totalSettledNet)).SemiBold().FontColor(TextSecondary);
                table.Cell().Element(TotalRowCell).AlignRight().Text(FormatAmt(Math.Abs(totalBalance) <= 0.05m ? 0m : totalBalance)).Bold().FontColor(TextPrimary);
                table.Cell().Element(TotalRowCell).Text(string.Empty);
            });
        }

        private static void RenderCategoryBreakdown(
            IContainer container,
            List<CategoryBreakdownItem> categoryStats)
        {
            const int MaxVisibleCategories = 6;
            var displayList = categoryStats.Count > MaxVisibleCategories
                ? categoryStats.Take(MaxVisibleCategories - 1)
                    .Append(new CategoryBreakdownItem(
                        $"Other ({categoryStats.Count - (MaxVisibleCategories - 1)} categories)",
                        categoryStats.Skip(MaxVisibleCategories - 1).Sum(c => c.Count),
                        categoryStats.Skip(MaxVisibleCategories - 1).Sum(c => c.Total),
                        categoryStats.Skip(MaxVisibleCategories - 1).Sum(c => c.Share)))
                    .ToList()
                : categoryStats;

            container.Border(0.75f).BorderColor(BorderLight).CornerRadius(4).Padding(10).Column(col =>
            {
                col.Spacing(6);
                foreach (var item in displayList)
                {
                    float pct = (float)Math.Clamp(item.Share, 0.0, 1.0);
                    float pctLabel = pct * 100f;

                    col.Item().Row(row =>
                    {
                        row.ConstantItem(130).AlignMiddle().Text(item.Category)
                            .FontSize(8.5f)
                            .SemiBold()
                            .FontColor(TextPrimary);

                        row.ConstantItem(52).AlignMiddle().AlignRight().Text($"{item.Count} txns")
                            .FontSize(7.5f)
                            .FontColor(TextMuted);

                        row.RelativeItem().PaddingHorizontal(10).AlignMiddle().Element(bar =>
                        {
                            var track = bar.Height(6).Background(SurfaceMuted).CornerRadius(3);
                            if (pct >= 0.995f)
                            {
                                track.Background(AccentIndigo);
                            }
                            else if (pct > 0f)
                            {
                                float fillRatio = Math.Clamp(pct, 0.02f, 0.995f);
                                track.Row(br =>
                                {
                                    br.RelativeItem(fillRatio).Height(6).Background(AccentIndigo).CornerRadius(3);
                                    br.RelativeItem(1f - fillRatio);
                                });
                            }
                        });

                        row.ConstantItem(42).AlignMiddle().AlignRight().Text($"{pctLabel:0.0}%")
                            .FontSize(8)
                            .FontColor(TextSecondary);

                        row.ConstantItem(84).AlignMiddle().AlignRight().Text($"INR {FormatAmt(item.Total)}")
                            .FontSize(8.5f)
                            .SemiBold()
                            .FontColor(TextPrimary);
                    });
                }
            });
        }

        private static void RenderExpensesTable(
            IContainer container,
            List<ExpenseRecordDto> expenses,
            decimal totalSpend)
        {
            container.Border(0.75f).BorderColor(BorderLight).Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.ConstantColumn(26);   // #
                    columns.ConstantColumn(64);   // Date
                    columns.RelativeColumn(1);    // Item
                    columns.ConstantColumn(104);  // Category (fits "Household Supplies" cleanly)
                    columns.ConstantColumn(78);   // Paid By
                    columns.ConstantColumn(82);   // Amount
                });

                table.Header(h =>
                {
                    h.Cell().Element(HeaderCell).AlignCenter().Text("#").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).Text("DATE").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).Text("ITEM / DESCRIPTION").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).Text("CATEGORY").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).Text("PAID BY").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).AlignRight().Text("AMOUNT (INR)").Style(HeaderTextStyle());
                });

                for (int i = 0; i < expenses.Count; i++)
                {
                    var exp = expenses[i];
                    string rowBg = i % 2 == 1 ? SurfaceTint : Colors.White;
                    string splitBadge = exp.SplitType switch
                    {
                        SplitType.Exact => "Exact",
                        SplitType.Percentage => "%",
                        SplitType.Shares => "Shares",
                        _ => string.Empty
                    };

                    table.Cell().Element(c => LedgerCell(c, rowBg)).AlignCenter().Text($"{i + 1:00}").FontSize(7.8f).FontColor(TextMuted);
                    table.Cell().Element(c => LedgerCell(c, rowBg)).Text(exp.Date.ToString("dd MMM yy", CultureInfo.InvariantCulture)).FontSize(8.2f).FontColor(TextSecondary);
                    table.Cell().Element(c => LedgerCell(c, rowBg)).Text(t =>
                    {
                        t.Span(exp.Item ?? string.Empty).FontSize(8.5f).FontColor(TextPrimary);
                        if (!string.IsNullOrEmpty(splitBadge))
                        {
                            t.Span($"  [{splitBadge}]").FontSize(7.2f).FontColor(AccentIndigo);
                        }
                    });
                    table.Cell().Element(c => LedgerCell(c, rowBg)).Text(string.IsNullOrWhiteSpace(exp.Category) ? "General" : exp.Category).FontSize(8.2f).FontColor(TextSecondary);
                    table.Cell().Element(c => LedgerCell(c, rowBg)).Text(exp.PayerName ?? "Member").FontSize(8.2f).FontColor(TextPrimary);
                    table.Cell().Element(c => LedgerCell(c, rowBg)).AlignRight().Text(FormatAmt(exp.Amount)).FontSize(8.5f).SemiBold().FontColor(TextPrimary);
                }

                // Grand Total Footer Row
                table.Cell().ColumnSpan(5).Element(TotalRowCell)
                    .Text($"Total Expense Volume ({expenses.Count} {(expenses.Count == 1 ? "transaction" : "transactions")})")
                    .Bold()
                    .FontColor(TextPrimary);
                table.Cell().Element(TotalRowCell).AlignRight()
                    .Text($"INR {FormatAmt(totalSpend)}")
                    .Bold()
                    .FontColor(AccentIndigo);
            });
        }

        private static void RenderSettlementsTable(
            IContainer container,
            List<Settlement> settlements,
            Dictionary<int, string> memberNames)
        {
            decimal totalSettled = settlements.Sum(s => s.Amount);

            container.Border(0.75f).BorderColor(BorderLight).Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.ConstantColumn(26);
                    columns.ConstantColumn(74);
                    columns.RelativeColumn(1);
                    columns.RelativeColumn(1);
                    columns.ConstantColumn(92);
                });

                table.Header(h =>
                {
                    h.Cell().Element(HeaderCell).AlignCenter().Text("#").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).Text("DATE").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).Text("PAID BY").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).Text("PAID TO").Style(HeaderTextStyle());
                    h.Cell().Element(HeaderCell).AlignRight().Text("AMOUNT (INR)").Style(HeaderTextStyle());
                });

                for (int i = 0; i < settlements.Count; i++)
                {
                    var s = settlements[i];
                    string rowBg = i % 2 == 1 ? SurfaceTint : Colors.White;

                    table.Cell().Element(c => LedgerCell(c, rowBg)).AlignCenter().Text($"{i + 1:00}").FontSize(7.8f).FontColor(TextMuted);
                    table.Cell().Element(c => LedgerCell(c, rowBg)).Text(s.SettlementDate.ToString("dd MMM yy", CultureInfo.InvariantCulture)).FontSize(8.2f).FontColor(TextSecondary);
                    table.Cell().Element(c => LedgerCell(c, rowBg)).Text(memberNames.GetValueOrDefault(s.MemberId, "Member")).FontSize(8.5f).FontColor(TextPrimary);
                    table.Cell().Element(c => LedgerCell(c, rowBg)).Text(memberNames.GetValueOrDefault(s.PaidToMemberId, "Member")).FontSize(8.5f).FontColor(TextPrimary);
                    table.Cell().Element(c => LedgerCell(c, rowBg)).AlignRight().Text(FormatAmt(s.Amount)).FontSize(8.5f).SemiBold().FontColor(PositiveText);
                }

                table.Cell().ColumnSpan(4).Element(TotalRowCell)
                    .Text($"Total Settled ({settlements.Count} {(settlements.Count == 1 ? "payment" : "payments")})")
                    .Bold()
                    .FontColor(TextPrimary);
                table.Cell().Element(TotalRowCell).AlignRight()
                    .Text($"INR {FormatAmt(totalSettled)}")
                    .Bold()
                    .FontColor(PositiveText);
            });
        }

        private static List<SuggestedSettlementLine> BuildSuggestedSettlements(List<MemberExpenseSummary> memberSummaries)
        {
            var creditors = memberSummaries
                .Where(m => m.NetBalance > 0.01m)
                .Select(m => new BalanceNode(m.MemberName, m.NetBalance))
                .OrderByDescending(x => x.Amount)
                .ToList();

            var debtors = memberSummaries
                .Where(m => m.NetBalance < -0.01m)
                .Select(m => new BalanceNode(m.MemberName, Math.Abs(m.NetBalance)))
                .OrderByDescending(x => x.Amount)
                .ToList();

            var suggestions = new List<SuggestedSettlementLine>();
            int ci = 0;
            int di = 0;

            while (ci < creditors.Count && di < debtors.Count)
            {
                decimal transfer = Math.Min(creditors[ci].Amount, debtors[di].Amount);
                if (transfer > 0.01m)
                {
                    suggestions.Add(new SuggestedSettlementLine(
                        debtors[di].Name,
                        creditors[ci].Name,
                        Math.Round(transfer, 2, MidpointRounding.AwayFromZero)));
                }

                creditors[ci].Amount -= transfer;
                debtors[di].Amount -= transfer;

                if (creditors[ci].Amount <= 0.01m) ci++;
                if (debtors[di].Amount <= 0.01m) di++;
            }

            return suggestions;
        }

        private static string FormatAmt(decimal value) => value.ToString("N2", InCulture);

        private static string FormatSigned(decimal value)
        {
            if (value > 0.005m) return $"+{FormatAmt(value)}";
            if (value < -0.005m) return $"-{FormatAmt(Math.Abs(value))}";
            return "0.00";
        }

        private static TextStyle HeaderTextStyle()
            => TextStyle.Default.FontSize(7.5f).SemiBold().LetterSpacing(0.04f).FontColor(Colors.White);

        private static IContainer HeaderCell(IContainer container)
            => container.Background(TableHeaderBg).PaddingVertical(7).PaddingHorizontal(7);

        private static IContainer BodyCell(IContainer container, string bgColor)
            => container.ShowEntire().Background(bgColor).BorderBottom(0.5f).BorderColor(BorderLight).PaddingVertical(6).PaddingHorizontal(7);

        private static IContainer LedgerCell(IContainer container, string bgColor)
            => container.ShowEntire().Background(bgColor).BorderBottom(0.5f).BorderColor(BorderLight).PaddingVertical(4.4f).PaddingHorizontal(7);

        private static IContainer TotalRowCell(IContainer container)
            => container.Background(SurfaceMuted).BorderTop(1.25f).BorderColor(TableHeaderBg).PaddingVertical(6.5f).PaddingHorizontal(7);

        private sealed class BalanceNode
        {
            public string Name { get; }
            public decimal Amount { get; set; }

            public BalanceNode(string name, decimal amount)
            {
                Name = name;
                Amount = amount;
            }
        }

        private sealed record CategoryBreakdownItem(string Category, int Count, decimal Total, double Share);
        private sealed record SuggestedSettlementLine(string FromName, string ToName, decimal Amount);
    }
}
