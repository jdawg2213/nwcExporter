using FinanceAgent.Api.Data;
using FinanceAgent.Api.Security;

namespace FinanceAgent.Api.Api;

public sealed record WidgetDef(string Id, string Title, string Description, string? Permission, string DefaultSize);

public sealed record LayoutItem(string Widget, string Size);

public static class Widgets
{
    public static readonly WidgetDef[] All =
    {
        new("kpis", "Key metrics", "Headline numbers for your role", null, "full"),
        new("revenue-trend", "Revenue and gross profit", "Monthly revenue and gross profit", Permissions.Financials, "full"),
        new("net-income-trend", "Net income by month", "Monthly net income after overhead", Permissions.Financials, "half"),
        new("results-by-year", "Results by year", "Profit and loss for each year", Permissions.Financials, "half"),
        new("cash-trend", "Cash balance", "Month-end cash balance", Permissions.Financials, "half"),
        new("expenses", "Overhead by category", "Company overhead for the selected range", Permissions.Financials, "half"),
        new("top-customers", "Top customers", "Revenue by customer for the selected range", Permissions.Financials, "half"),
        new("ar-aging", "Receivables aging", "Unpaid invoices by days past due", Permissions.Receivables, "half"),
        new("overdue-invoices", "Overdue invoices", "Unpaid invoices past their due date", Permissions.Receivables, "full"),
        new("ap-upcoming", "Bills coming due", "Vendor bills due in the next 30 days", Permissions.Payables, "full"),
        new("projects", "Projects", "Active projects with progress and margins", Permissions.Projects, "full"),
        new("job-costs", "Job cost by category", "Job cost split for the selected range", Permissions.ProjectCosts, "half"),
        new("pipeline", "Pipeline by stage", "Open CRM opportunities by stage", Permissions.Pipeline, "half"),
        new("open-deals", "Open deals", "Largest open opportunities", Permissions.Pipeline, "full"),
        new("insights", "Needs attention", "Findings from the rules engine", null, "full"),
    };

    public static IEnumerable<WidgetDef> For(UserContext u) => All.Where(w => w.Permission is null || u.Has(w.Permission));

    public static List<(string name, LayoutItem[] layout)> Defaults(UserContext u)
    {
        LayoutItem I(string w, string size = "") => new(w, size == "" ? All.First(x => x.Id == w).DefaultSize : size);
        return u.Role switch
        {
            Roles.Admin or Roles.Finance => new()
            {
                ("Overview", new[] { I("kpis"), I("revenue-trend"), I("cash-trend"), I("ar-aging"), I("insights"), I("projects") }),
                ("Cash & collections", new[] { I("overdue-invoices"), I("ap-upcoming"), I("top-customers"), I("expenses") }),
            },
            Roles.ProjectManager => new()
            {
                ("My projects", new[] { I("kpis"), I("projects"), I("job-costs"), I("ar-aging"), I("overdue-invoices"), I("insights") }),
            },
            _ => new()
            {
                ("Pipeline", new[] { I("kpis"), I("pipeline"), I("insights", "half"), I("open-deals"), I("projects") }),
            },
        };
    }

    /// <summary>Drops widgets the user can't see and unknown sizes, so a saved layout can't widen access.</summary>
    public static LayoutItem[] Clean(UserContext u, IEnumerable<LayoutItem>? items)
    {
        var allowed = For(u).Select(w => w.Id).ToHashSet();
        return (items ?? Array.Empty<LayoutItem>())
            .Where(i => i is not null && allowed.Contains(i.Widget))
            .Select(i => i with { Size = i.Size == "half" ? "half" : "full" })
            .Take(30).ToArray();
    }
}
