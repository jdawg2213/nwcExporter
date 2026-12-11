using FinanceAgent.Api.Data;
using FinanceAgent.Api.Security;
using static FinanceAgent.Api.Services.FinanceService;

namespace FinanceAgent.Api.Services;

/// <summary>
/// Rule-based findings: over-budget jobs, slow payers, overhead spikes and so on. These are plain
/// rules with fixed thresholds, so the same data always gives the same findings. The agent's job is to
/// explain them and suggest what to do. Each user only gets findings about data they're allowed to see.
/// </summary>
public sealed class InsightService
{
    private readonly FinanceDataStore _store;
    private readonly FinanceService _finance;

    public InsightService(FinanceDataStore store, FinanceService finance)
    {
        _store = store;
        _finance = finance;
    }

    private FinanceData D => _store.Current;
    private static int Rank(string severity) => severity switch { "high" => 0, "medium" => 1, _ => 2 };

    public InsightsResponse Insights(UserContext u, string? area = null)
    {
        var list = new List<Insight>();
        if (u.Has(Permissions.ProjectCosts)) list.AddRange(ProjectFindings(u));
        if (u.Has(Permissions.Receivables)) list.AddRange(ReceivableFindings(u));
        if (u.Has(Permissions.Payables)) list.AddRange(PayableFindings());
        if (u.Has(Permissions.Financials)) list.AddRange(CompanyFindings());
        if (u.Has(Permissions.Pipeline)) list.AddRange(PipelineFindings());

        if (!string.IsNullOrWhiteSpace(area))
            list = list.Where(i => i.Area.Equals(area, StringComparison.OrdinalIgnoreCase)).ToList();
        var sorted = list.OrderBy(i => Rank(i.Severity)).ToArray();
        return new(D.AsOf, u.AllProjects ? "All projects" : $"Projects managed by {u.User.Name}", sorted.Length, sorted);
    }

    private IEnumerable<Insight> ProjectFindings(UserContext u)
    {
        var projects = _finance.Projects(u, "all", null).Projects;
        foreach (var p in projects.Where(p => p.Status != "Completed" && p.CostVariancePct > 5))
        {
            yield return new Insight(p.CostVariancePct > 10 ? "high" : "medium", "Projects",
                $"{p.Code} {p.Name} is running over budget",
                $"Cost to date is {Money(p.CostToDate ?? 0)}, {p.CostVariancePct}% ({Money(p.CostVariance ?? 0)}) above the budget earned at {p.PercentComplete}% complete. " +
                $"At this rate it finishes at a {p.ProjectedMarginPct}% margin against {p.PlannedMarginPct}% planned (PM: {p.ProjectManager}).",
                "Review the cost codes driving the overrun and check for unbilled change orders.");
        }

        var twoYearsAgo = D.AsOf.AddYears(-2);
        foreach (var p in projects.Where(p => p.Status == "Completed" && p.ActualEndDate > twoYearsAgo && p.ProjectedMarginPct < p.PlannedMarginPct - 4))
        {
            yield return new Insight("medium", "Projects",
                $"{p.Code} {p.Name} finished below its planned margin",
                $"Final margin was {p.ProjectedMarginPct}% against {p.PlannedMarginPct}% planned; actual cost {Money(p.CostToDate ?? 0)} vs budget {Money(p.BudgetCost ?? 0)} (PM: {p.ProjectManager}).",
                "Worth a post-job review before bidding similar work.");
        }

        foreach (var p in projects.Where(p => p.Status == "OnHold"))
            yield return new Insight("medium", "Projects", $"{p.Code} {p.Name} is on hold",
                $"{Money(p.Backlog)} of contract value is unbilled and paused (PM: {p.ProjectManager}).", null);

        // Materials share of job cost, last 12 months vs the 12 before.
        var ids = projects.Select(p => p.Code).ToHashSet();
        var idSet = D.Projects.Where(p => ids.Contains(p.Code)).Select(p => p.Id).ToHashSet();
        decimal? Share(DateOnly from, DateOnly to)
        {
            var rows = D.JobCosts.Where(j => idSet.Contains(j.ProjectId) && j.Month > from && j.Month <= to).ToList();
            return Pct(rows.Where(j => j.Category == CostCategories.Materials).Sum(j => j.Amount), rows.Sum(j => j.Amount));
        }
        var recent = Share(D.AsOf.AddMonths(-12), D.AsOf);
        var before = Share(D.AsOf.AddMonths(-24), D.AsOf.AddMonths(-12));
        if (recent is { } r && before is { } b && r - b >= 1.0m)
            yield return new Insight("low", "Margin", "Materials are taking a bigger share of job cost",
                $"Materials were {r}% of job cost in the last 12 months, up from {b}% in the 12 months before.",
                "Check whether recent bids carry current material prices and escalation clauses.");
    }

    private IEnumerable<Insight> ReceivableFindings(UserContext u)
    {
        var overdue = _finance.OverdueInvoices(u, 91, 100);
        foreach (var inv in overdue.Invoices.Take(5))
            yield return new Insight("high", "Receivables", $"{inv.Customer} invoice {inv.Number} is {inv.DaysPastDue} days past due",
                $"{Money(inv.Amount)} on {inv.ProjectCode} {inv.ProjectName}, due {inv.DueDate:yyyy-MM-dd}." + (inv.Note is null ? "" : $" Note: {inv.Note}"),
                inv.Note is null ? "Escalate collection and confirm there's no dispute." : "Resolve the dispute; consider lien deadlines.");

        // Customers paying later than they used to (only invoices on projects this user can see).
        var visible = D.Projects.Where(u.CanSeeProject).Select(p => p.Id).ToHashSet();
        foreach (var c in D.Customers)
        {
            var paid = D.Invoices.Where(i => i.CustomerId == c.Id && visible.Contains(i.ProjectId) && i.PaidDate is not null).ToList();
            var recent = paid.Where(i => i.PaidDate > D.AsOf.AddMonths(-6)).ToList();
            var before = paid.Where(i => i.PaidDate <= D.AsOf.AddMonths(-6) && i.PaidDate > D.AsOf.AddMonths(-18)).ToList();
            if (recent.Count < 2 || before.Count < 2) continue;
            var lateNow = (decimal)recent.Average(i => i.PaidDate!.Value.DayNumber - i.DueDate.DayNumber);
            var lateBefore = (decimal)before.Average(i => i.PaidDate!.Value.DayNumber - i.DueDate.DayNumber);
            if (lateNow > 20 && lateNow - lateBefore > 10)
            {
                var open = D.Invoices.Where(i => i.CustomerId == c.Id && visible.Contains(i.ProjectId) && i.PaidDate is null && i.IssueDate <= D.AsOf).Sum(i => i.Amount);
                yield return new Insight(lateNow > 30 ? "high" : "medium", "Receivables", $"{c.Name} is paying more slowly",
                    $"Invoices paid in the last 6 months arrived {Math.Round(lateNow)} days after the due date on average, compared with {Math.Round(lateBefore)} days before. " +
                    $"Terms are net {c.PaymentTermsDays}. Open balance: {Money(open)}.",
                    "Call the customer's accounts payable contact and confirm the next payment date.");
            }
        }
    }

    private IEnumerable<Insight> PayableFindings()
    {
        var overdue = D.Bills.Where(b => b.PaidDate is null && b.IssueDate <= D.AsOf && b.DueDate < D.AsOf).ToList();
        if (overdue.Count > 0)
            yield return new Insight(overdue.Sum(b => b.Amount) > 100_000 ? "medium" : "low", "Payables", $"{overdue.Count} vendor bills are past due",
                $"{Money(overdue.Sum(b => b.Amount))} is past due, the oldest by {overdue.Max(b => D.AsOf.DayNumber - b.DueDate.DayNumber)} days.",
                "Late subcontractor payments can delay work and risk liens; schedule them in the next payment run.");
    }

    private IEnumerable<Insight> CompanyFindings()
    {
        var asOfMonth = Periods.FirstOfMonth(D.AsOf);
        Period Months(int fromBack, int count)
        {
            var start = asOfMonth.AddMonths(-fromBack - count + 1);
            return new Period(start, start.AddMonths(count).AddDays(-1), "");
        }

        // Revenue: last 3 months vs the same 3 months a year earlier.
        var last3 = _finance.Pnl(Months(0, 3));
        var yearAgo3 = Months(12, 3);
        if (yearAgo3.Start >= D.DataStart)
        {
            var before = _finance.Pnl(yearAgo3);
            var g = Growth(last3.Revenue, before.Revenue);
            if (g < -5)
                yield return new Insight(g < -15 ? "high" : "medium", "Revenue", "Revenue is down on last year",
                    $"Revenue for the last 3 months was {Money(last3.Revenue)}, {Math.Abs(g.Value)}% below the same 3 months last year ({Money(before.Revenue)}).",
                    "Check whether paused or delayed projects explain the gap, and how much backlog is scheduled next quarter.");
            else if (g > 10)
                yield return new Insight("low", "Revenue", "Revenue is up on last year",
                    $"Revenue for the last 3 months was {Money(last3.Revenue)}, {g}% above the same 3 months last year ({Money(before.Revenue)}).", null);
        }

        // Gross margin: last 3 months vs the 12 months before.
        var prior12 = _finance.Pnl(Months(3, 12));
        if (last3.GrossMarginPct is { } m && prior12.GrossMarginPct is { } pm && pm - m > 1.5m)
            yield return new Insight("medium", "Margin", "Gross margin has slipped",
                $"Gross margin was {m}% over the last 3 months against {pm}% in the 12 months before.",
                "Look at the projects running over budget and at material cost increases.");

        // Overhead spikes in the last 3 months against the trailing 12-month average.
        for (var back = 0; back < 3; back++)
        {
            var month = asOfMonth.AddMonths(-back);
            foreach (var row in D.Overhead.Where(o => o.Month == month))
            {
                var history = D.Overhead.Where(o => o.Category == row.Category && o.Month < month && o.Month >= month.AddMonths(-12)).ToList();
                if (history.Count < 6) continue;
                var avg = history.Average(o => o.Amount);
                if (row.Amount > avg * 1.5m && row.Amount - avg > 5_000)
                    yield return new Insight("medium", "Overhead", $"{row.Category} spiked in {month:MMMM yyyy}",
                        $"{Money(row.Amount)} against a 12-month average of {Money(avg)} ({Money(row.Amount - avg)} more).",
                        "Confirm it's a one-off (e.g. an event, an audit, a software rollout) rather than a new run rate.");
            }
        }

        // Cash cover.
        var cash = _finance.CashMonths();
        var last6 = cash.TakeLast(6).ToList();
        var avgOut = last6.Average(c => c.VendorPayments + c.PayrollAndDirectCosts + c.Overhead + c.OwnerDistributions);
        var current = cash[^1].Closing;
        if (avgOut > 0 && current / avgOut < 1.0m)
            yield return new Insight("high", "Cash", "Cash is thin",
                $"Cash of {Money(current)} covers {Math.Round(current / avgOut, 1)} months of average outflow ({Money(avgOut)} a month).",
                "Prioritize collections and review the timing of distributions.");
        if (cash.Count >= 4)
        {
            var threeAgo = cash[^4].Closing;
            var drop = Growth(current, threeAgo);
            if (drop < -20)
                yield return new Insight("medium", "Cash", "Cash has fallen over the last 3 months",
                    $"Cash went from {Money(threeAgo)} to {Money(current)} ({drop}%).", "Check collections against the payment run schedule.");
        }

        // Backlog runway.
        var backlog = D.Projects.Where(p => p.Status != "Completed").Sum(p => p.ContractValue)
                    - D.Invoices.Where(i => i.IssueDate <= D.AsOf && D.ProjectById[i.ProjectId].Status != "Completed").Sum(i => i.Amount);
        var avgRevenue = _finance.Pnl(Months(0, 6)).Revenue / 6m;
        if (avgRevenue > 0)
        {
            var runway = Math.Round(backlog / avgRevenue, 1);
            if (runway < 6)
                yield return new Insight(runway < 4 ? "high" : "medium", "Pipeline", "Backlog is getting short",
                    $"Unbilled backlog of {Money(backlog)} covers about {runway} months at the recent billing pace of {Money(avgRevenue)} a month.",
                    "Push late-stage deals to close and check the start dates of won work.");
        }
    }

    private IEnumerable<Insight> PipelineFindings()
    {
        var open = D.Opportunities.Where(o => o.Stage is "Lead" or "Qualified" or "Proposal" or "Negotiation").ToList();
        var stale = open.Where(o => o.ExpectedCloseDate < D.AsOf).OrderByDescending(o => o.EstimatedValue).ToList();
        if (stale.Count > 0)
            yield return new Insight("medium", "Pipeline", $"{stale.Count} deals are past their expected close date",
                string.Join("; ", stale.Take(5).Select(o => $"{o.Name} ({o.Stage}, {Money(o.EstimatedValue)}, expected {o.ExpectedCloseDate:yyyy-MM-dd})")) + ".",
                "Update the close dates or move them to lost so the forecast stays honest.");

        var year = D.Opportunities.Where(o => o.ClosedDate > D.AsOf.AddYears(-1) && o.ClosedDate <= D.AsOf).ToList();
        var prior = D.Opportunities.Where(o => o.ClosedDate > D.AsOf.AddYears(-2) && o.ClosedDate <= D.AsOf.AddYears(-1)).ToList();
        decimal? Rate(List<Opportunity> l) => Pct(l.Count(o => o.Stage == "Won"), l.Count);
        if (Rate(year) is { } a && Rate(prior) is { } b && b - a >= 5)
            yield return new Insight("medium", "Pipeline", "Win rate has dropped",
                $"The win rate was {a}% over the last 12 months, down from {b}% the year before.",
                "Look at the loss reasons on recent bids.");
    }
}
