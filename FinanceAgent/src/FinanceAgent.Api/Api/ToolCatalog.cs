using FinanceAgent.Api.Security;
using FinanceAgent.Api.Services;

namespace FinanceAgent.Api.Api;

public sealed record ToolParam(string Name, string Type, string Description, bool Required = false, string[]? Enum = null, string? Default = null);

/// <summary>
/// One agent tool = one GET endpoint. The same definition drives the HTTP route, the dashboard's data
/// calls and the OpenAPI file that Copilot Studio imports, so they can't drift apart.
/// Summaries and descriptions are written for the agent: they tell it when to pick the tool.
/// </summary>
public sealed record ToolDef(
    string OperationId,
    string Path,
    string Summary,
    string Description,
    ToolParam[] Params,
    Type ResponseType,
    Func<HttpContext, UserContext, IServiceProvider, object> Handler);

public static class ToolCatalog
{
    private static readonly ToolParam PeriodParam = new("period", "string",
        "Time period. " + Periods.Help + " Defaults to ytd.", Default: "ytd");
    private static readonly ToolParam CompareParam = new("compareTo", "string",
        "What to compare with: prior-year (same period last year), prior-period (the period just before) or none.",
        Enum: new[] { "prior-year", "prior-period", "none" }, Default: "prior-year");

    private static string? Q(HttpContext c, string name) => c.Request.Query.TryGetValue(name, out var v) ? v.ToString() : null;
    private static int QInt(HttpContext c, string name, int fallback) => int.TryParse(Q(c, name), out var v) ? v : fallback;
    private static FinanceService F(IServiceProvider s) => s.GetRequiredService<FinanceService>();

    public static readonly ToolDef[] All =
    {
        new("whoAmI", "/api/me",
            "Who is asking and what they can see",
            "Returns the signed-in user's name, role, which data they can and can't see, the company name and the as-of date of the data. Call this first in a conversation, and whenever a request might be outside the user's access.",
            Array.Empty<ToolParam>(), typeof(MeResponse),
            (c, u, s) => F(s).Me(u)),

        new("getKeyMetrics", "/api/metrics",
            "Headline numbers for the user",
            "Returns the headline metrics this user can see, such as revenue, gross margin and net income year to date, cash, receivables, backlog and weighted pipeline, each with its change. Use for 'how are we doing' questions.",
            Array.Empty<ToolParam>(), typeof(KeyMetricsResponse),
            (c, u, s) => F(s).KeyMetrics(u)),

        new("getFinancialSummary", "/api/financials/summary",
            "Profit and loss for a period",
            "Returns revenue, cost of revenue, gross profit and margin, overhead and net income for a period, compared with a prior period, plus cash collected, ending cash and receivables. Use for questions about results, profit, margin or growth over a period.",
            new[] { PeriodParam, CompareParam }, typeof(FinancialSummaryResponse),
            (c, u, s) => F(s).Summary(u, Q(c, "period"), Q(c, "compareTo"))),

        new("getMonthlyTrend", "/api/financials/monthly",
            "Month-by-month results",
            "Returns one row per month with revenue, job cost, gross profit and margin, overhead, net income, cash collected and ending cash. Use to show trends, seasonality, or to find the best or worst month.",
            new[] { PeriodParam with { Description = "Time period. " + Periods.Help + " Defaults to last-12-months.", Default = "last-12-months" } },
            typeof(MonthlyTrendResponse),
            (c, u, s) => F(s).MonthlyTrend(u, Q(c, "period"))),

        new("getResultsByYear", "/api/financials/by-year",
            "Results for each year on file",
            "Returns the profit and loss for every calendar year in the data, with year-over-year revenue growth. Partial years are marked.",
            Array.Empty<ToolParam>(), typeof(ResultsByYearResponse),
            (c, u, s) => F(s).ResultsByYear(u)),

        new("getCashPosition", "/api/cash",
            "Cash balance and cash flow",
            "Returns the current cash balance, how many months of average outflow it covers, and a monthly cash flow (collections, vendor payments, payroll, overhead, distributions).",
            new[] { new ToolParam("months", "integer", "How many recent months of cash flow to return (1-36). Defaults to 12.", Default: "12") },
            typeof(CashPositionResponse),
            (c, u, s) => F(s).CashPosition(u, QInt(c, "months", 12))),

        new("getOverheadExpenses", "/api/financials/expenses",
            "Overhead expenses by category",
            "Returns company overhead (costs not charged to projects: office salaries, rent, insurance, software, marketing and so on) by category for a period, compared with a prior period.",
            new[] { PeriodParam, CompareParam }, typeof(ExpenseBreakdownResponse),
            (c, u, s) => F(s).Expenses(u, Q(c, "period"), Q(c, "compareTo"))),

        new("getCustomerSummary", "/api/customers",
            "Revenue and payment behavior by customer",
            "Returns customers ranked by revenue in a period, with open receivables, payment terms and how many days late they pay now versus before. Use for top customers, concentration and slow payers.",
            new[]
            {
                PeriodParam with { Description = "Revenue period. " + Periods.Help + " Defaults to last-12-months.", Default = "last-12-months" },
                new ToolParam("top", "integer", "How many customers to return (1-50). Defaults to 10.", Default: "10"),
            },
            typeof(CustomerListResponse),
            (c, u, s) => F(s).Customers(u, Q(c, "period"), QInt(c, "top", 10))),

        new("getReceivablesAging", "/api/receivables/aging",
            "Accounts receivable aging",
            "Returns unpaid customer invoices grouped by how late they are (current, 1-30, 31-60, 61-90, over 90 days), in total and by customer. Project managers see only their own projects.",
            new[] { new ToolParam("customer", "string", "Optional: part of a customer name to filter by.") },
            typeof(ReceivablesAgingResponse),
            (c, u, s) => F(s).ReceivablesAging(u, Q(c, "customer"))),

        new("getOverdueInvoices", "/api/receivables/overdue",
            "Overdue customer invoices",
            "Returns unpaid invoices past their due date, oldest first, with customer, project, amount, days past due and any dispute note.",
            new[]
            {
                new ToolParam("minDaysPastDue", "integer", "Only invoices at least this many days past due. Defaults to 1.", Default: "1"),
                new ToolParam("top", "integer", "Maximum invoices to return (1-100). Defaults to 20.", Default: "20"),
            },
            typeof(OverdueInvoicesResponse),
            (c, u, s) => F(s).OverdueInvoices(u, QInt(c, "minDaysPastDue", 1), QInt(c, "top", 20))),

        new("getUpcomingBills", "/api/payables/upcoming",
            "Vendor bills coming due",
            "Returns unpaid vendor and subcontractor bills due within the next N days, plus any already past due.",
            new[] { new ToolParam("days", "integer", "Look-ahead window in days (1-120). Defaults to 30.", Default: "30") },
            typeof(UpcomingBillsResponse),
            (c, u, s) => F(s).UpcomingBills(u, QInt(c, "days", 30))),

        new("listProjects", "/api/projects",
            "List projects with progress and margins",
            "Returns projects with customer, project manager, contract value, billed to date, percent complete, backlog and, for roles that can see costs, budget, cost to date, projected margin and over-budget flags.",
            new[]
            {
                new ToolParam("status", "string", "active (everything not completed: in progress, on hold and signed-but-not-started), completed, onhold, upcoming or all. Defaults to active.", Enum: new[] { "active", "completed", "onhold", "upcoming", "all" }, Default: "active"),
                new ToolParam("search", "string", "Optional: text to match in the project name, code or customer."),
            },
            typeof(ProjectListResponse),
            (c, u, s) => F(s).Projects(u, Q(c, "status"), Q(c, "search"))),

        new("getProjectDetail", "/api/projects/detail",
            "One project in detail",
            "Returns one project's progress and margins, its job cost by category and its recent invoices. Accepts a project code (e.g. P25-004) or part of the project name.",
            new[] { new ToolParam("code", "string", "Project code, such as P25-004, or part of the project name.", Required: true) },
            typeof(ProjectDetailResponse),
            (c, u, s) => F(s).ProjectDetail(u, Q(c, "code") ?? "")),

        new("getJobCostBreakdown", "/api/projects/job-costs",
            "Job cost by category",
            "Returns job cost split into labor, materials, subcontractor, equipment and other for a period, for all visible projects or one project, with the same period last year for comparison.",
            new[] { PeriodParam, new ToolParam("project", "string", "Optional: a project code or name to limit to one project.") },
            typeof(JobCostBreakdownResponse),
            (c, u, s) => F(s).JobCosts(u, Q(c, "period"), Q(c, "project"))),

        new("getPipeline", "/api/pipeline",
            "Sales pipeline from the CRM",
            "Returns open opportunities by stage with total and probability-weighted value, each open deal, deals past their expected close date, and win/loss statistics for the last 12 months.",
            new[]
            {
                new ToolParam("stage", "string", "Optional: Lead, Qualified, Proposal or Negotiation.", Enum: new[] { "Lead", "Qualified", "Proposal", "Negotiation" }),
                new ToolParam("owner", "string", "Optional: part of the salesperson's name."),
            },
            typeof(PipelineResponse),
            (c, u, s) => F(s).Pipeline(u, Q(c, "stage"), Q(c, "owner"))),

        new("getInsights", "/api/insights",
            "Findings that need attention",
            "Returns rule-based findings with exact figures: projects over budget, slow-paying customers, very late invoices, overhead spikes, margin or revenue changes, cash cover, short backlog and stale deals. Use for 'what should I worry about' or 'anything unusual' questions.",
            new[] { new ToolParam("area", "string", "Optional: limit to one area.", Enum: new[] { "Revenue", "Margin", "Projects", "Receivables", "Payables", "Cash", "Overhead", "Pipeline" }) },
            typeof(InsightsResponse),
            (c, u, s) => s.GetRequiredService<InsightService>().Insights(u, Q(c, "area"))),

        new("getWeeklyDigest", "/api/digest",
            "Weekly financial digest",
            "Returns a ready-made briefing for this user: last month's results, cash, receivables, payables, projects and pipeline as bullet points with exact figures, plus a watch list of the top findings. Use for 'give me my weekly update' or a summary request.",
            Array.Empty<ToolParam>(), typeof(DigestResponse),
            (c, u, s) => s.GetRequiredService<DigestService>().Build(u)),
    };
}
