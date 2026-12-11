using System.ComponentModel;

namespace FinanceAgent.Api.Services;

// Response shapes. The [Description] text is copied into the connector's OpenAPI file, so Copilot Studio
// knows what each field means. Money is US dollars. *Pct fields are percentages (12.5 means 12.5%).

public sealed record PeriodInfo(
    [property: Description("Human-readable name of the period, e.g. 'Q3 2025'.")] string Label,
    DateOnly Start,
    DateOnly End);

public sealed record ProfitAndLoss(
    [property: Description("Billed revenue in the period.")] decimal Revenue,
    [property: Description("Job costs (labor, materials, subcontractors, equipment, other).")] decimal CostOfRevenue,
    decimal GrossProfit,
    decimal? GrossMarginPct,
    [property: Description("Company overhead not charged to jobs.")] decimal Overhead,
    [property: Description("Gross profit minus overhead, before taxes and owner distributions.")] decimal NetIncome,
    decimal? NetMarginPct);

public sealed record PnlChange(
    decimal? RevenuePct,
    decimal? GrossProfitPct,
    decimal? NetIncomePct,
    [property: Description("Change in gross margin, in percentage points.")] decimal? GrossMarginPoints);

public sealed record FinancialSummaryResponse(
    string Company,
    [property: Description("Reports are calculated as of this date (the last closed month).")] DateOnly AsOfDate,
    PeriodInfo Period,
    ProfitAndLoss Current,
    PeriodInfo? ComparisonPeriod,
    ProfitAndLoss? Comparison,
    PnlChange? Change,
    [property: Description("Customer payments received in the period.")] decimal CashCollected,
    [property: Description("Cash balance at the end of the period.")] decimal EndingCash,
    [property: Description("Unpaid customer invoices at the end of the period.")] decimal ReceivablesAtEnd,
    string[] Notes);

public sealed record MonthlyRow(
    [property: Description("Month as yyyy-MM.")] string Month,
    decimal Revenue,
    decimal CostOfRevenue,
    decimal GrossProfit,
    decimal? GrossMarginPct,
    decimal Overhead,
    decimal NetIncome,
    decimal CashCollected,
    decimal EndingCash);

public sealed record MonthlyTrendResponse(PeriodInfo Period, MonthlyRow[] Months);

public sealed record YearRow(
    int Year,
    [property: Description("True when the year isn't complete in the data (the first or the current year).")] bool IsPartial,
    int MonthsIncluded,
    ProfitAndLoss Results,
    decimal? RevenueGrowthPct);

public sealed record ResultsByYearResponse(DateOnly AsOfDate, YearRow[] Years);

public sealed record AgingBuckets(
    [property: Description("Not yet due.")] decimal Current,
    decimal Days1To30,
    decimal Days31To60,
    decimal Days61To90,
    decimal Over90,
    decimal Total);

public sealed record CustomerAging(string Customer, AgingBuckets Buckets, int OldestDaysPastDue);

public sealed record ReceivablesAgingResponse(
    DateOnly AsOfDate,
    [property: Description("Which projects this user's figures cover.")] string Scope,
    AgingBuckets Totals,
    [property: Description("Customers with open invoices, largest balance first (up to 20).")] CustomerAging[] Customers);

public sealed record OverdueInvoice(
    string Number,
    string Customer,
    string ProjectCode,
    string ProjectName,
    DateOnly IssueDate,
    DateOnly DueDate,
    decimal Amount,
    int DaysPastDue,
    [property: Description("Notes on the invoice, such as a dispute.")] string? Note);

public sealed record OverdueInvoicesResponse(DateOnly AsOfDate, string Scope, int Count, decimal TotalAmount, OverdueInvoice[] Invoices);

public sealed record UpcomingBill(
    string Number,
    string Vendor,
    string Category,
    string ProjectCode,
    DateOnly IssueDate,
    DateOnly DueDate,
    decimal Amount,
    [property: Description("Days until due. Negative means overdue.")] int DaysUntilDue);

public sealed record UpcomingBillsResponse(DateOnly AsOfDate, int WindowDays, decimal OverdueTotal, decimal DueInWindowTotal, UpcomingBill[] Bills);

public sealed record CashMonth(
    string Month,
    decimal Opening,
    decimal Collections,
    [property: Description("Vendor and subcontractor bills paid.")] decimal VendorPayments,
    [property: Description("Field payroll and other job costs paid directly.")] decimal PayrollAndDirectCosts,
    decimal Overhead,
    decimal OwnerDistributions,
    decimal Closing);

public sealed record CashPositionResponse(
    DateOnly AsOfDate,
    decimal CurrentCash,
    [property: Description("Average total cash paid out per month over the last 6 months.")] decimal AverageMonthlyOutflow,
    [property: Description("How many months of average outflow the current cash covers.")] decimal? MonthsCovered,
    CashMonth[] Months);

public sealed record ExpenseLine(string Category, decimal Amount, decimal? ComparisonAmount, decimal? ChangePct, decimal? ShareOfTotalPct);

public sealed record ExpenseBreakdownResponse(PeriodInfo Period, PeriodInfo? ComparisonPeriod, decimal Total, decimal? ComparisonTotal, ExpenseLine[] Lines);

public sealed record ProjectSummary(
    string Code,
    string Name,
    string Customer,
    string ProjectManager,
    string Sector,
    [property: Description("Upcoming (signed, not started), Active, OnHold or Completed.")] string Status,
    DateOnly StartDate,
    DateOnly PlannedEndDate,
    DateOnly? ActualEndDate,
    decimal ContractValue,
    decimal BilledToDate,
    [property: Description("Billed to date as a share of contract value.")] decimal? PercentComplete,
    [property: Description("Contract value not billed yet.")] decimal Backlog,
    [property: Description("Only for roles that can see job costs; otherwise null.")] decimal? BudgetCost,
    decimal? CostToDate,
    decimal? PlannedMarginPct,
    [property: Description("Margin if the project finishes at its current cost rate. For completed projects, the actual margin.")] decimal? ProjectedMarginPct,
    decimal? ProjectedFinalCost,
    [property: Description("Cost to date minus the budget earned so far. Positive means over budget.")] decimal? CostVariance,
    decimal? CostVariancePct,
    [property: Description("Warnings such as 'Over budget'.")] string[] Flags);

public sealed record ProjectListResponse(
    DateOnly AsOfDate,
    string Scope,
    [property: Description("False when this user's role can't see job costs and margins; those fields are then null.")] bool CostsVisible,
    int Count,
    decimal TotalContractValue,
    decimal TotalBacklog,
    ProjectSummary[] Projects);

public sealed record CategoryAmount(string Category, decimal Amount, decimal? SharePct);

public sealed record ProjectInvoice(string Number, DateOnly IssueDate, DateOnly DueDate, decimal Amount, DateOnly? PaidDate, int? DaysPastDue, string? Note);

public sealed record ProjectDetailResponse(
    DateOnly AsOfDate,
    ProjectSummary Project,
    CategoryAmount[]? CostByCategory,
    [property: Description("The 12 most recent invoices, if this user can see receivables.")] ProjectInvoice[]? RecentInvoices,
    decimal? OpenReceivables);

public sealed record JobCostBreakdownResponse(
    PeriodInfo Period,
    string Scope,
    [property: Description("Project code when filtered to one project, otherwise null.")] string? Project,
    decimal Total,
    CategoryAmount[] Categories,
    [property: Description("Category shares in the same period a year earlier, for comparison.")] CategoryAmount[]? PriorYear);

public sealed record StageSummary(string Stage, int Count, decimal Value, decimal WeightedValue);

public sealed record OpenOpportunity(
    string Name,
    string Customer,
    string Owner,
    string Stage,
    int Probability,
    decimal EstimatedValue,
    decimal WeightedValue,
    DateOnly ExpectedCloseDate,
    int DaysOpen,
    [property: Description("True when the expected close date has passed and the deal is still open.")] bool PastExpectedClose);

public sealed record WinLoss(int Won, int Lost, decimal? WinRatePct, decimal WonValue, string[] TopLossReasons);

public sealed record PipelineResponse(
    DateOnly AsOfDate,
    int OpenCount,
    decimal OpenValue,
    [property: Description("Open value times probability.")] decimal WeightedValue,
    StageSummary[] Stages,
    WinLoss Last12Months,
    WinLoss Prior12Months,
    OpenOpportunity[] Opportunities);

public sealed record CustomerSummary(
    string Name,
    string Sector,
    decimal Revenue,
    decimal OpenReceivables,
    int PaymentTermsDays,
    [property: Description("Average days from invoice to payment, invoices paid in the last 12 months.")] decimal? AvgDaysToPay,
    [property: Description("Average days paid after the due date, invoices paid in the last 6 months.")] decimal? AvgDaysLateRecent,
    [property: Description("The same, for the 12 months before that.")] decimal? AvgDaysLateBefore);

public sealed record CustomerListResponse(PeriodInfo Period, string Scope, CustomerSummary[] Customers);

public sealed record Insight(
    [property: Description("high, medium or low.")] string Severity,
    [property: Description("Revenue, Margin, Projects, Receivables, Payables, Cash, Overhead or Pipeline.")] string Area,
    string Title,
    [property: Description("What was found, with the exact figures.")] string Detail,
    string? Suggestion);

public sealed record InsightsResponse(DateOnly AsOfDate, string Scope, int Count, Insight[] Insights);

public sealed record Kpi(
    string Id,
    string Label,
    decimal Value,
    [property: Description("currency, percent or months.")] string Format,
    decimal? Change,
    [property: Description("What the change compares with.")] string? ChangeLabel,
    [property: Description("Whether the change is shown as percentage points (pts) or percent (pct).")] string? ChangeUnit,
    bool GoodWhenUp,
    decimal[]? Trend);

public sealed record KeyMetricsResponse(DateOnly AsOfDate, Kpi[] Metrics);

public sealed record DigestSection(string Title, string[] Points);

public sealed record DigestResponse(
    string Company,
    DateOnly AsOfDate,
    string PreparedFor,
    string Role,
    DigestSection[] Sections,
    [property: Description("The most important findings, highest severity first.")] Insight[] WatchList);

public sealed record MeResponse(
    string Name,
    string Email,
    string Role,
    string Title,
    string Company,
    DateOnly AsOfDate,
    DateOnly DataStartDate,
    string ProjectScope,
    [property: Description("What this user can see.")] string[] CanSee,
    [property: Description("What this user can't see. Explain this instead of guessing when asked.")] string[] CannotSee,
    string[] Permissions);
