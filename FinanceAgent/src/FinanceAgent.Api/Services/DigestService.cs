using FinanceAgent.Api.Data;
using FinanceAgent.Api.Security;
using static FinanceAgent.Api.Services.FinanceService;

namespace FinanceAgent.Api.Services;

/// <summary>
/// Builds the weekly digest: plain-language bullet points with exact figures, trimmed to what the
/// person is allowed to see. The agent turns it into a short briefing; Power Automate can post it as is.
/// </summary>
public sealed class DigestService
{
    private readonly FinanceDataStore _store;
    private readonly FinanceService _finance;
    private readonly InsightService _insights;

    public DigestService(FinanceDataStore store, FinanceService finance, InsightService insights)
    {
        _store = store;
        _finance = finance;
        _insights = insights;
    }

    private FinanceData D => _store.Current;

    private static string Signed(decimal? pct, string what) => pct is null ? "" : $" ({(pct >= 0 ? "+" : "")}{pct}% {what})";

    public DigestResponse Build(UserContext u)
    {
        var sections = new List<DigestSection>();
        var month = _finance.ParsePeriod("last-month");

        if (u.Has(Permissions.Financials))
        {
            var now = _finance.Pnl(month);
            var prevMonth = Periods.Compare(month, "prior-period", D.DataStart);
            var lastYear = Periods.Compare(month, "prior-year", D.DataStart);
            var pm = prevMonth is null ? null : _finance.Pnl(prevMonth);
            var ly = lastYear is null ? null : _finance.Pnl(lastYear);
            var ytd = _finance.Summary(u, "ytd", "prior-year");
            sections.Add(new DigestSection($"Results for {month.Label}", new[]
            {
                $"Revenue {Money(now.Revenue)}" + Signed(pm is null ? null : Growth(now.Revenue, pm.Revenue), "vs prior month") + Signed(ly is null ? null : Growth(now.Revenue, ly.Revenue), "vs same month last year") + ".",
                $"Gross margin {now.GrossMarginPct}%" + (ly?.GrossMarginPct is { } lm && now.GrossMarginPct is { } nm ? $" ({(nm - lm >= 0 ? "+" : "")}{Math.Round(nm - lm, 1)} pts vs same month last year)" : "") + ".",
                $"Net income {Money(now.NetIncome)} after {Money(now.Overhead)} of overhead.",
                $"Year to date: revenue {Money(ytd.Current.Revenue)}" + Signed(ytd.Change?.RevenuePct, "vs last year") + $", net income {Money(ytd.Current.NetIncome)}" + Signed(ytd.Change?.NetIncomePct, "vs last year") + ".",
            }));

            var cash = _finance.CashPosition(u, 2);
            var points = new List<string> { $"Cash on hand {Money(cash.CurrentCash)}, covering {cash.MonthsCovered} months of average outflow." };
            if (cash.Months.Length == 2) points.Add($"Cash moved {Money(cash.Months[1].Closing - cash.Months[0].Closing)} during the month: collections {Money(cash.Months[1].Collections)}, vendor payments {Money(cash.Months[1].VendorPayments)}, payroll and direct costs {Money(cash.Months[1].PayrollAndDirectCosts)}, overhead {Money(cash.Months[1].Overhead)}" + (cash.Months[1].OwnerDistributions > 0 ? $", distributions {Money(cash.Months[1].OwnerDistributions)}" : "") + ".");
            sections.Add(new DigestSection("Cash", points.ToArray()));
        }

        if (u.Has(Permissions.Receivables))
        {
            var visible = D.Projects.Where(u.CanSeeProject).Select(p => p.Id).ToHashSet();
            var aging = _finance.ReceivablesAging(u, null);
            var weekStart = D.AsOf.AddDays(-6);
            var issued = D.Invoices.Where(i => visible.Contains(i.ProjectId) && i.IssueDate >= weekStart && i.IssueDate <= D.AsOf).ToList();
            var paid = D.Invoices.Where(i => visible.Contains(i.ProjectId) && i.PaidDate >= weekStart && i.PaidDate <= D.AsOf).ToList();
            sections.Add(new DigestSection(u.AllProjects ? "Receivables" : "Receivables on your projects", new[]
            {
                $"Open receivables {Money(aging.Totals.Total)}: {Money(aging.Totals.Current)} not yet due, {Money(aging.Totals.Days1To30)} 1-30 days late, {Money(aging.Totals.Days31To60 + aging.Totals.Days61To90)} 31-90 days late, {Money(aging.Totals.Over90)} more than 90 days late.",
                $"Last 7 days: {issued.Count} invoices issued for {Money(issued.Sum(i => i.Amount))}; {paid.Count} payments received for {Money(paid.Sum(i => i.Amount))}.",
            }));
        }

        if (u.Has(Permissions.Payables))
        {
            var bills = _finance.UpcomingBills(u, 14);
            sections.Add(new DigestSection("Payables", new[]
            {
                $"{Money(bills.DueInWindowTotal)} of vendor bills fall due in the next 14 days; {Money(bills.OverdueTotal)} is already past due.",
            }));
        }

        if (u.Has(Permissions.Projects))
        {
            var projects = _finance.Projects(u, "active", null);
            var points = new List<string> { $"{projects.Count} active projects with {Money(projects.TotalBacklog)} of unbilled backlog." };
            if (projects.CostsVisible)
            {
                var over = projects.Projects.Where(p => p.Flags.Contains("Over budget")).ToList();
                points.Add(over.Count == 0 ? "No active project is more than 5% over budget."
                    : "Over budget: " + string.Join("; ", over.Select(p => $"{p.Code} {p.Name} ({p.CostVariancePct}% over, projected margin {p.ProjectedMarginPct}%)")) + ".");
            }
            var held = projects.Projects.Where(p => p.Status == "OnHold").ToList();
            if (held.Count > 0) points.Add("On hold: " + string.Join("; ", held.Select(p => $"{p.Code} {p.Name}")) + ".");
            sections.Add(new DigestSection(u.AllProjects ? "Projects" : "Your projects", points.ToArray()));
        }

        if (u.Has(Permissions.Pipeline))
        {
            var pipe = _finance.Pipeline(u, null, null);
            var won30 = D.Opportunities.Where(o => o.Stage == "Won" && o.ClosedDate > D.AsOf.AddDays(-30) && o.ClosedDate <= D.AsOf).ToList();
            sections.Add(new DigestSection("Pipeline", new[]
            {
                $"{pipe.OpenCount} open deals worth {Money(pipe.OpenValue)} ({Money(pipe.WeightedValue)} weighted by probability).",
                won30.Count == 0 ? "No deals were won in the last 30 days." : $"Won in the last 30 days: {string.Join("; ", won30.Select(o => $"{o.Name} ({Money(o.EstimatedValue)})"))}.",
                $"Win rate over the last 12 months: {pipe.Last12Months.WinRatePct}% ({pipe.Last12Months.Won} won, {pipe.Last12Months.Lost} lost).",
            }));
        }

        var watch = _insights.Insights(u).Insights.Take(6).ToArray();
        return new(D.Company.Name, D.AsOf, u.User.Name, u.Role, sections.ToArray(), watch);
    }
}
