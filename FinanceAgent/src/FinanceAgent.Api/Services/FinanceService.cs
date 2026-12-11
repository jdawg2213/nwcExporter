using System.Globalization;
using FinanceAgent.Api.Data;
using FinanceAgent.Api.Security;

namespace FinanceAgent.Api.Services;

/// <summary>
/// Every number the dashboard and the agent show is calculated here, in code, from the ledger.
/// The agent only explains these results; it never does arithmetic of its own.
/// Revenue is recognized when billed (progress billing). Job cost and overhead are monthly.
/// </summary>
public sealed class FinanceService
{
    private readonly FinanceDataStore _store;

    public FinanceService(FinanceDataStore store) => _store = store;

    private FinanceData D => _store.Current;

    // ---------- shared helpers ----------

    internal static decimal R0(decimal v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);
    internal static decimal? Pct(decimal part, decimal whole) => whole == 0 ? null : Math.Round(part / whole * 100m, 1);
    internal static decimal? Growth(decimal now, decimal before) => before == 0 ? null : Math.Round((now - before) / Math.Abs(before) * 100m, 1);
    internal static string MonthKey(DateOnly d) => d.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    internal static string Money(decimal v) => v < 0 ? "-$" + Math.Abs(R0(v)).ToString("N0", CultureInfo.InvariantCulture) : "$" + R0(v).ToString("N0", CultureInfo.InvariantCulture);

    public Period ParsePeriod(string? period, string fallback = "ytd") => Periods.Parse(period, D.AsOf, D.DataStart, fallback);
    private static PeriodInfo Info(Period p) => new(p.Label, p.Start, p.End);

    private IEnumerable<DateOnly> MonthsIn(Period p)
    {
        for (var m = Periods.FirstOfMonth(p.Start); m <= p.End; m = m.AddMonths(1)) yield return m;
    }

    private IEnumerable<Project> VisibleProjects(UserContext u) => D.Projects.Where(u.CanSeeProject);
    private HashSet<int> VisibleProjectIds(UserContext u) => VisibleProjects(u).Select(p => p.Id).ToHashSet();
    private string ScopeText(UserContext u) => u.AllProjects ? "All projects" : $"Projects managed by {u.User.Name}";

    public ProfitAndLoss Pnl(Period p)
    {
        var revenue = D.Invoices.Where(i => p.Contains(i.IssueDate)).Sum(i => i.Amount);
        var cost = D.JobCosts.Where(j => p.ContainsMonth(j.Month)).Sum(j => j.Amount);
        var overhead = D.Overhead.Where(o => p.ContainsMonth(o.Month)).Sum(o => o.Amount);
        var gp = revenue - cost;
        var net = gp - overhead;
        return new(R0(revenue), R0(cost), R0(gp), Pct(gp, revenue), R0(overhead), R0(net), Pct(net, revenue));
    }

    private static PnlChange Change(ProfitAndLoss now, ProfitAndLoss before) => new(
        Growth(now.Revenue, before.Revenue),
        Growth(now.GrossProfit, before.GrossProfit),
        Growth(now.NetIncome, before.NetIncome),
        now.GrossMarginPct is { } a && before.GrossMarginPct is { } b ? Math.Round(a - b, 1) : null);

    /// <summary>Open (unpaid) invoices as of a date.</summary>
    private IEnumerable<Invoice> OpenInvoicesAt(DateOnly date) =>
        D.Invoices.Where(i => i.IssueDate <= date && (i.PaidDate is null || i.PaidDate > date));

    // ---------- cash ----------

    private sealed record CashCache(FinanceData Data, List<CashMonth> Months);
    private CashCache? _cashCache; // replaced as a whole, so it's safe across threads

    public IReadOnlyList<CashMonth> CashMonths()
    {
        var cache = _cashCache;
        if (cache is not null && ReferenceEquals(cache.Data, D)) return cache.Months;

        var data = D;
        var months = new List<CashMonth>();
        var balance = data.Company.OpeningCash;
        for (var m = data.DataStart; m <= data.AsOf; m = m.AddMonths(1))
        {
            var end = m.AddMonths(1).AddDays(-1);
            bool InMonth(DateOnly? d) => d is { } x && x >= m && x <= end;
            var collections = data.Invoices.Where(i => InMonth(i.PaidDate)).Sum(i => i.Amount);
            var vendor = data.Bills.Where(b => InMonth(b.PaidDate)).Sum(b => b.Amount);
            var direct = data.JobCosts.Where(j => j.Month == m && (j.Category == CostCategories.Labor || j.Category == CostCategories.Other)).Sum(j => j.Amount);
            var overhead = data.Overhead.Where(o => o.Month == m).Sum(o => o.Amount);
            var transfers = data.Transfers.Where(t => InMonth(t.Date)).Sum(t => t.Amount);
            var opening = balance;
            balance = opening + collections - vendor - direct - overhead + transfers;
            months.Add(new CashMonth(MonthKey(m), R0(opening), R0(collections), R0(vendor), R0(direct), R0(overhead), R0(-transfers), R0(balance)));
        }
        _cashCache = new CashCache(data, months);
        return months;
    }

    private decimal CashAt(DateOnly date)
    {
        var key = MonthKey(date);
        var months = CashMonths();
        var hit = months.LastOrDefault(m => string.CompareOrdinal(m.Month, key) <= 0);
        return hit?.Closing ?? D.Company.OpeningCash;
    }

    public CashPositionResponse CashPosition(UserContext u, int months)
    {
        u.Require(Permissions.Financials);
        months = Math.Clamp(months, 1, 36);
        var all = CashMonths();
        var last6 = all.TakeLast(6).ToList();
        var avgOut = last6.Count == 0 ? 0 : last6.Average(m => m.VendorPayments + m.PayrollAndDirectCosts + m.Overhead + m.OwnerDistributions);
        var current = all.Count > 0 ? all[^1].Closing : D.Company.OpeningCash;
        return new(D.AsOf, current, R0(avgOut), avgOut == 0 ? null : Math.Round(current / avgOut, 1), all.TakeLast(months).ToArray());
    }

    // ---------- P&L ----------

    public FinancialSummaryResponse Summary(UserContext u, string? period, string? compareTo)
    {
        u.Require(Permissions.Financials);
        var p = ParsePeriod(period);
        var prior = Periods.Compare(p, compareTo, D.DataStart);
        var current = Pnl(p);
        ProfitAndLoss? before = prior is null ? null : Pnl(prior);
        var notes = new List<string> { "Revenue is recognized when billed (progress billing). Net income is before taxes and owner distributions." };
        if (prior is not null && prior.Label.Contains("partial")) notes.Add("The comparison period is only partly covered by the data on file.");
        if (compareTo is not null && !compareTo.Equals("none", StringComparison.OrdinalIgnoreCase) && prior is null)
            notes.Add("No comparison: the data on file doesn't reach back that far.");
        return new(
            D.Company.Name, D.AsOf, Info(p), current,
            prior is null ? null : Info(prior), before,
            before is null ? null : Change(current, before),
            R0(D.Invoices.Where(i => i.PaidDate is { } pd && p.Contains(pd)).Sum(i => i.Amount)),
            CashAt(p.End),
            R0(OpenInvoicesAt(p.End).Sum(i => i.Amount)),
            notes.ToArray());
    }

    public MonthlyTrendResponse MonthlyTrend(UserContext u, string? period)
    {
        u.Require(Permissions.Financials);
        var p = ParsePeriod(period, "last-12-months");
        var cash = CashMonths().ToDictionary(c => c.Month);
        var rows = MonthsIn(p).Select(m =>
        {
            var mp = new Period(m, m.AddMonths(1).AddDays(-1), MonthKey(m));
            var pnl = Pnl(mp);
            var collected = D.Invoices.Where(i => i.PaidDate is { } pd && mp.Contains(pd)).Sum(i => i.Amount);
            return new MonthlyRow(MonthKey(m), pnl.Revenue, pnl.CostOfRevenue, pnl.GrossProfit, pnl.GrossMarginPct, pnl.Overhead, pnl.NetIncome,
                R0(collected), cash.TryGetValue(MonthKey(m), out var c) ? c.Closing : 0);
        }).ToArray();
        return new(Info(p), rows);
    }

    public ResultsByYearResponse ResultsByYear(UserContext u)
    {
        u.Require(Permissions.Financials);
        var years = new List<YearRow>();
        decimal? prevRevenue = null;
        bool prevPartial = false;
        for (var y = D.DataStart.Year; y <= D.AsOf.Year; y++)
        {
            var p = Periods.Parse(y.ToString(), D.AsOf, D.DataStart);
            var months = MonthsIn(p).Count();
            var pnl = Pnl(p);
            var partial = months < 12;
            years.Add(new YearRow(y, partial, months, pnl, prevRevenue is { } pr && !partial && !prevPartial ? Growth(pnl.Revenue, pr) : null));
            prevRevenue = pnl.Revenue;
            prevPartial = partial;
        }
        return new(D.AsOf, years.ToArray());
    }

    public ExpenseBreakdownResponse Expenses(UserContext u, string? period, string? compareTo)
    {
        u.Require(Permissions.Financials);
        var p = ParsePeriod(period);
        var prior = Periods.Compare(p, compareTo, D.DataStart);
        var now = D.Overhead.Where(o => p.ContainsMonth(o.Month)).GroupBy(o => o.Category).ToDictionary(g => g.Key, g => g.Sum(o => o.Amount));
        var before = prior is null ? null : D.Overhead.Where(o => prior.ContainsMonth(o.Month)).GroupBy(o => o.Category).ToDictionary(g => g.Key, g => g.Sum(o => o.Amount));
        var total = now.Values.Sum();
        var lines = now.OrderByDescending(kv => kv.Value).Select(kv =>
        {
            decimal? prev = before?.GetValueOrDefault(kv.Key);
            return new ExpenseLine(kv.Key, R0(kv.Value), prev is null ? null : R0(prev.Value), prev is null ? null : Growth(kv.Value, prev.Value), Pct(kv.Value, total));
        }).ToArray();
        return new(Info(p), prior is null ? null : Info(prior), R0(total), before is null ? null : R0(before.Values.Sum()), lines);
    }

    // ---------- receivables ----------

    public ReceivablesAgingResponse ReceivablesAging(UserContext u, string? customer)
    {
        u.Require(Permissions.Receivables);
        var ids = VisibleProjectIds(u);
        var open = OpenInvoicesAt(D.AsOf).Where(i => ids.Contains(i.ProjectId));
        if (!string.IsNullOrWhiteSpace(customer))
            open = open.Where(i => D.CustomerById[i.CustomerId].Name.Contains(customer, StringComparison.OrdinalIgnoreCase));
        var list = open.ToList();

        AgingBuckets Buckets(IEnumerable<Invoice> invoices)
        {
            decimal cur = 0, b1 = 0, b2 = 0, b3 = 0, b4 = 0;
            foreach (var i in invoices)
            {
                var late = D.AsOf.DayNumber - i.DueDate.DayNumber;
                if (late <= 0) cur += i.Amount;
                else if (late <= 30) b1 += i.Amount;
                else if (late <= 60) b2 += i.Amount;
                else if (late <= 90) b3 += i.Amount;
                else b4 += i.Amount;
            }
            return new(R0(cur), R0(b1), R0(b2), R0(b3), R0(b4), R0(cur + b1 + b2 + b3 + b4));
        }

        var customers = list.GroupBy(i => i.CustomerId)
            .Select(g => new CustomerAging(D.CustomerById[g.Key].Name, Buckets(g), Math.Max(0, g.Max(i => D.AsOf.DayNumber - i.DueDate.DayNumber))))
            .OrderByDescending(c => c.Buckets.Total).Take(20).ToArray();
        return new(D.AsOf, ScopeText(u), Buckets(list), customers);
    }

    public OverdueInvoicesResponse OverdueInvoices(UserContext u, int minDaysPastDue, int top)
    {
        u.Require(Permissions.Receivables);
        var ids = VisibleProjectIds(u);
        var all = OpenInvoicesAt(D.AsOf)
            .Where(i => ids.Contains(i.ProjectId))
            .Select(i => (inv: i, late: D.AsOf.DayNumber - i.DueDate.DayNumber))
            .Where(x => x.late >= Math.Max(1, minDaysPastDue))
            .OrderByDescending(x => x.late).ThenByDescending(x => x.inv.Amount)
            .ToList();
        var shown = all.Take(Math.Clamp(top, 1, 100)).Select(x =>
        {
            var p = D.ProjectById[x.inv.ProjectId];
            return new OverdueInvoice(x.inv.Number, D.CustomerById[x.inv.CustomerId].Name, p.Code, p.Name, x.inv.IssueDate, x.inv.DueDate, x.inv.Amount, x.late, x.inv.Note);
        }).ToArray();
        return new(D.AsOf, ScopeText(u), all.Count, R0(all.Sum(x => x.inv.Amount)), shown);
    }

    // ---------- payables ----------

    public UpcomingBillsResponse UpcomingBills(UserContext u, int days)
    {
        u.Require(Permissions.Payables);
        days = Math.Clamp(days, 1, 120);
        var horizon = D.AsOf.AddDays(days);
        var open = D.Bills.Where(b => b.IssueDate <= D.AsOf && b.PaidDate is null && b.DueDate <= horizon)
            .Select(b => new UpcomingBill(b.Number, D.VendorById[b.VendorId].Name, b.Category, D.ProjectById[b.ProjectId].Code,
                b.IssueDate, b.DueDate, b.Amount, b.DueDate.DayNumber - D.AsOf.DayNumber))
            .OrderBy(b => b.DueDate).ToList();
        return new(D.AsOf, days, R0(open.Where(b => b.DaysUntilDue < 0).Sum(b => b.Amount)), R0(open.Where(b => b.DaysUntilDue >= 0).Sum(b => b.Amount)), open.Take(100).ToArray());
    }

    // ---------- projects ----------

    private ProjectSummary Summarize(Project p, bool showCosts)
    {
        var billed = D.Invoices.Where(i => i.ProjectId == p.Id && i.IssueDate <= D.AsOf).Sum(i => i.Amount);
        var pct = p.ContractValue == 0 ? (decimal?)null : Math.Round(billed / p.ContractValue * 100m, 1);
        var flags = new List<string>();
        if (p.Status == "OnHold") flags.Add("On hold");
        if (p.Status == "Active" && p.PlannedEndDate < D.AsOf) flags.Add("Past planned end date");

        decimal? cost = null, plannedMargin = null, projectedMargin = null, projectedCost = null, variance = null, variancePct = null, budget = null;
        if (showCosts)
        {
            var c = D.JobCosts.Where(j => j.ProjectId == p.Id && j.Month <= D.AsOf).Sum(j => j.Amount);
            cost = R0(c);
            budget = p.BudgetCost;
            plannedMargin = Pct(p.ContractValue - p.BudgetCost, p.ContractValue);
            var fraction = p.ContractValue == 0 ? 0 : billed / p.ContractValue;
            if (p.Status == "Completed")
                projectedCost = R0(c);
            else if (fraction > 0.02m)
                projectedCost = R0(c / fraction);
            if (projectedCost is { } pc) projectedMargin = Pct(p.ContractValue - pc, p.ContractValue);
            var earned = p.BudgetCost * fraction;
            if (earned > 0)
            {
                variance = R0(c - earned);
                variancePct = Pct(c - earned, earned);
                if (variancePct > 5) flags.Add(p.Status == "Completed" ? "Finished over budget" : "Over budget");
            }
        }

        return new ProjectSummary(p.Code, p.Name, D.CustomerById[p.CustomerId].Name, D.UserNames.GetValueOrDefault(p.ProjectManagerId, "?"),
            p.Sector, p.Status, p.StartDate, p.PlannedEndDate, p.ActualEndDate, p.ContractValue, R0(billed), pct, R0(p.ContractValue - billed),
            budget, cost, plannedMargin, projectedMargin, projectedCost, variance, variancePct, flags.ToArray());
    }

    public ProjectListResponse Projects(UserContext u, string? status, string? search)
    {
        u.Require(Permissions.Projects);
        var showCosts = u.Has(Permissions.ProjectCosts);
        var s = (status ?? "active").Trim().ToLowerInvariant();
        var list = VisibleProjects(u).Where(p => s switch
        {
            "all" => true,
            "completed" => p.Status == "Completed",
            "onhold" or "on-hold" => p.Status == "OnHold",
            "upcoming" => p.Status == "Upcoming",
            _ => p.Status != "Completed", // active includes on hold
        });
        if (!string.IsNullOrWhiteSpace(search))
            list = list.Where(p => p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || p.Code.Contains(search, StringComparison.OrdinalIgnoreCase)
                || D.CustomerById[p.CustomerId].Name.Contains(search, StringComparison.OrdinalIgnoreCase));
        var rows = list.OrderByDescending(p => p.StartDate).Select(p => Summarize(p, showCosts)).ToArray();
        return new(D.AsOf, ScopeText(u), showCosts, rows.Length, rows.Sum(r => r.ContractValue), rows.Sum(r => r.Backlog), rows);
    }

    private Project FindProject(UserContext u, string code)
    {
        var p = D.Projects.FirstOrDefault(x => x.Code.Equals(code.Trim(), StringComparison.OrdinalIgnoreCase))
             ?? D.Projects.Where(x => x.Name.Contains(code.Trim(), StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.StartDate).FirstOrDefault();
        // Same answer for "doesn't exist" and "not yours", so project names don't leak.
        if (p is null || !u.CanSeeProject(p))
            throw new KeyNotFoundException($"No project matching '{code}' that {u.User.Name} can see. Use listProjects to find the code.");
        return p;
    }

    public ProjectDetailResponse ProjectDetail(UserContext u, string code)
    {
        u.Require(Permissions.Projects);
        var p = FindProject(u, code);
        var showCosts = u.Has(Permissions.ProjectCosts);
        CategoryAmount[]? byCat = null;
        if (showCosts)
        {
            var costs = D.JobCosts.Where(j => j.ProjectId == p.Id && j.Month <= D.AsOf).ToList();
            var total = costs.Sum(j => j.Amount);
            byCat = costs.GroupBy(j => j.Category).Select(g => new CategoryAmount(g.Key, R0(g.Sum(j => j.Amount)), Pct(g.Sum(j => j.Amount), total)))
                .OrderByDescending(c => c.Amount).ToArray();
        }
        ProjectInvoice[]? invoices = null;
        decimal? open = null;
        if (u.Has(Permissions.Receivables))
        {
            var inv = D.Invoices.Where(i => i.ProjectId == p.Id && i.IssueDate <= D.AsOf).OrderByDescending(i => i.IssueDate).ToList();
            invoices = inv.Take(12).Select(i => new ProjectInvoice(i.Number, i.IssueDate, i.DueDate, i.Amount, i.PaidDate,
                i.PaidDate is null && D.AsOf > i.DueDate ? D.AsOf.DayNumber - i.DueDate.DayNumber : null, i.Note)).ToArray();
            open = R0(inv.Where(i => i.PaidDate is null).Sum(i => i.Amount));
        }
        return new(D.AsOf, Summarize(p, showCosts), byCat, invoices, open);
    }

    public JobCostBreakdownResponse JobCosts(UserContext u, string? period, string? project)
    {
        u.Require(Permissions.ProjectCosts);
        var p = ParsePeriod(period);
        HashSet<int> ids;
        string? code = null;
        if (!string.IsNullOrWhiteSpace(project))
        {
            var proj = FindProject(u, project);
            ids = new() { proj.Id };
            code = proj.Code;
        }
        else ids = VisibleProjectIds(u);

        CategoryAmount[] Break(Period per)
        {
            var rows = D.JobCosts.Where(j => ids.Contains(j.ProjectId) && per.ContainsMonth(j.Month)).ToList();
            var total = rows.Sum(j => j.Amount);
            return CostCategories.All.Select(c => { var a = rows.Where(j => j.Category == c).Sum(j => j.Amount); return new CategoryAmount(c, R0(a), Pct(a, total)); })
                .OrderByDescending(c => c.Amount).ToArray();
        }

        var now = Break(p);
        var prior = Periods.Compare(p, "prior-year", D.DataStart);
        var before = prior is null ? null : Break(prior);
        if (before is not null && before.Sum(c => c.Amount) == 0) before = null;
        return new(Info(p), ScopeText(u), code, now.Sum(c => c.Amount), now, before);
    }

    // ---------- pipeline ----------

    private static readonly string[] OpenStages = { "Lead", "Qualified", "Proposal", "Negotiation" };

    private WinLoss WinLossBetween(DateOnly from, DateOnly to)
    {
        var closed = D.Opportunities.Where(o => o.ClosedDate is { } c && c > from && c <= to).ToList();
        var won = closed.Where(o => o.Stage == "Won").ToList();
        var lost = closed.Where(o => o.Stage == "Lost").ToList();
        var reasons = lost.Where(o => o.LossReason != null).GroupBy(o => o.LossReason!).OrderByDescending(g => g.Count())
            .Take(3).Select(g => $"{g.Key} ({g.Count()})").ToArray();
        return new(won.Count, lost.Count, Pct(won.Count, won.Count + lost.Count), R0(won.Sum(o => o.EstimatedValue)), reasons);
    }

    public PipelineResponse Pipeline(UserContext u, string? stage, string? owner)
    {
        u.Require(Permissions.Pipeline);
        var open = D.Opportunities.Where(o => OpenStages.Contains(o.Stage));
        if (!string.IsNullOrWhiteSpace(stage)) open = open.Where(o => o.Stage.Equals(stage, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(owner)) open = open.Where(o => D.UserNames.GetValueOrDefault(o.OwnerId, "").Contains(owner, StringComparison.OrdinalIgnoreCase));
        var list = open.ToList();
        decimal W(Opportunity o) => o.EstimatedValue * o.Probability / 100m;
        var stages = OpenStages.Select(s =>
        {
            var g = list.Where(o => o.Stage == s).ToList();
            return new StageSummary(s, g.Count, R0(g.Sum(o => o.EstimatedValue)), R0(g.Sum(W)));
        }).Where(s => string.IsNullOrWhiteSpace(stage) || s.Count > 0).ToArray();
        var opps = list.OrderByDescending(W).Select(o => new OpenOpportunity(o.Name, D.CustomerById[o.CustomerId].Name, D.UserNames.GetValueOrDefault(o.OwnerId, "?"),
            o.Stage, o.Probability, o.EstimatedValue, R0(W(o)), o.ExpectedCloseDate, D.AsOf.DayNumber - o.CreatedDate.DayNumber, o.ExpectedCloseDate < D.AsOf)).ToArray();
        return new(D.AsOf, list.Count, R0(list.Sum(o => o.EstimatedValue)), R0(list.Sum(W)), stages,
            WinLossBetween(D.AsOf.AddYears(-1), D.AsOf), WinLossBetween(D.AsOf.AddYears(-2), D.AsOf.AddYears(-1)), opps);
    }

    // ---------- customers ----------

    public CustomerListResponse Customers(UserContext u, string? period, int top)
    {
        u.Require(Permissions.Financials);
        var p = ParsePeriod(period, "last-12-months");
        var open = OpenInvoicesAt(D.AsOf).ToList();
        var rows = D.Customers.Select(c =>
        {
            var inv = D.Invoices.Where(i => i.CustomerId == c.Id).ToList();
            var paid12 = inv.Where(i => i.PaidDate is { } pd && pd > D.AsOf.AddYears(-1) && pd <= D.AsOf).ToList();
            var paid6 = inv.Where(i => i.PaidDate is { } pd && pd > D.AsOf.AddMonths(-6) && pd <= D.AsOf).ToList();
            var paidBefore = inv.Where(i => i.PaidDate is { } pd && pd > D.AsOf.AddMonths(-18) && pd <= D.AsOf.AddMonths(-6)).ToList();
            decimal? Avg(List<Invoice> l, Func<Invoice, int> f) => l.Count == 0 ? null : Math.Round((decimal)l.Average(f), 1);
            return new CustomerSummary(c.Name, c.Sector,
                R0(inv.Where(i => p.Contains(i.IssueDate)).Sum(i => i.Amount)),
                R0(open.Where(i => i.CustomerId == c.Id).Sum(i => i.Amount)),
                c.PaymentTermsDays,
                Avg(paid12, i => i.PaidDate!.Value.DayNumber - i.IssueDate.DayNumber),
                Avg(paid6, i => i.PaidDate!.Value.DayNumber - i.DueDate.DayNumber),
                Avg(paidBefore, i => i.PaidDate!.Value.DayNumber - i.DueDate.DayNumber));
        }).Where(c => c.Revenue != 0 || c.OpenReceivables != 0).OrderByDescending(c => c.Revenue).Take(Math.Clamp(top, 1, 50)).ToArray();
        return new(Info(p), ScopeText(u), rows);
    }

    // ---------- headline metrics ----------

    public KeyMetricsResponse KeyMetrics(UserContext u)
    {
        var list = new List<Kpi>();
        var ytd = ParsePeriod("ytd");
        var lastYtd = Periods.Compare(ytd, "prior-year", D.DataStart);
        var trend = Enumerable.Range(0, 12).Select(i => Periods.FirstOfMonth(D.AsOf).AddMonths(-11 + i)).Where(m => m >= Periods.FirstOfMonth(D.DataStart)).ToList();

        if (u.Has(Permissions.Financials))
        {
            var now = Pnl(ytd);
            var before = lastYtd is null ? null : Pnl(lastYtd);
            var monthly = trend.Select(m => Pnl(new Period(m, m.AddMonths(1).AddDays(-1), ""))).ToList();
            list.Add(new Kpi("revenue-ytd", "Revenue, year to date", now.Revenue, "currency", before is null ? null : Growth(now.Revenue, before.Revenue), "vs same period last year", "pct", true, monthly.Select(m => m.Revenue).ToArray()));
            list.Add(new Kpi("gross-margin-ytd", "Gross margin, year to date", now.GrossMarginPct ?? 0, "percent",
                before?.GrossMarginPct is { } bm && now.GrossMarginPct is { } nm ? Math.Round(nm - bm, 1) : null, "vs same period last year", "pts", true, monthly.Select(m => m.GrossMarginPct ?? 0).ToArray()));
            list.Add(new Kpi("net-income-ytd", "Net income, year to date", now.NetIncome, "currency", before is null ? null : Growth(now.NetIncome, before.NetIncome), "vs same period last year", "pct", true, monthly.Select(m => m.NetIncome).ToArray()));
            var cash = CashMonths();
            var prevCash = cash.Count > 1 ? cash[^2].Closing : (decimal?)null;
            list.Add(new Kpi("cash", "Cash on hand", cash[^1].Closing, "currency", prevCash is null ? null : Growth(cash[^1].Closing, prevCash.Value), "vs last month", "pct", true, cash.TakeLast(12).Select(c => c.Closing).ToArray()));
        }
        if (u.Has(Permissions.Receivables))
        {
            var ids = VisibleProjectIds(u);
            var open = OpenInvoicesAt(D.AsOf).Where(i => ids.Contains(i.ProjectId)).ToList();
            var overdue = open.Where(i => i.DueDate < D.AsOf.AddDays(-30)).Sum(i => i.Amount);
            list.Add(new Kpi("receivables", u.AllProjects ? "Receivables outstanding" : "Receivables on my projects", R0(open.Sum(i => i.Amount)), "currency", null, null, null, false, null));
            list.Add(new Kpi("overdue-30", "More than 30 days past due", R0(overdue), "currency", null, null, null, false, null));
        }
        if (u.Has(Permissions.Projects))
        {
            var active = VisibleProjects(u).Where(p => p.Status != "Completed").Select(p => Summarize(p, false)).ToList();
            list.Add(new Kpi("backlog", u.AllProjects ? "Backlog (unbilled contract)" : "Backlog on my projects", active.Sum(p => p.Backlog), "currency", null, null, null, true, null));
        }
        if (u.Has(Permissions.Pipeline))
        {
            var pipe = Pipeline(u, null, null);
            list.Add(new Kpi("pipeline-weighted", "Weighted pipeline", pipe.WeightedValue, "currency", null, null, null, true, null));
            list.Add(new Kpi("win-rate", "Win rate, last 12 months", pipe.Last12Months.WinRatePct ?? 0, "percent",
                pipe.Last12Months.WinRatePct is { } a && pipe.Prior12Months.WinRatePct is { } b ? Math.Round(a - b, 1) : null, "vs prior 12 months", "pts", true, null));
        }
        return new(D.AsOf, list.ToArray());
    }

    public MeResponse Me(UserContext u)
    {
        var can = Permissions.Descriptions.Where(kv => u.Has(kv.Key)).Select(kv => kv.Value).ToList();
        var cannot = Permissions.Descriptions.Where(kv => !u.Has(kv.Key)).Select(kv => kv.Value).ToList();
        if (!u.AllProjects) can = can.Select(c => c + " (own projects only)").ToList();
        return new(u.User.Name, u.User.Email, u.Role, u.User.Title, D.Company.Name, D.AsOf, D.DataStart, u.ScopeDescription,
            can.ToArray(), cannot.ToArray(), u.Granted.OrderBy(x => x).ToArray());
    }
}
