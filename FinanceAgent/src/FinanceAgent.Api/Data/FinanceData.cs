using Microsoft.EntityFrameworkCore;

namespace FinanceAgent.Api.Data;

/// <summary>
/// Read-only copy of the financial tables, held in memory. The sample data is a few thousand rows, so
/// the reports are calculated in C# instead of SQL. That also keeps the math identical whichever database
/// sits underneath. For a large real ledger, move the heavy totals into SQL views.
/// Users and dashboards change at runtime, so they are always read from the database instead.
/// </summary>
public sealed class FinanceData
{
    public required CompanyInfo Company { get; init; }
    public required IReadOnlyList<Customer> Customers { get; init; }
    public required IReadOnlyList<Vendor> Vendors { get; init; }
    public required IReadOnlyList<Project> Projects { get; init; }
    public required IReadOnlyList<Invoice> Invoices { get; init; }
    public required IReadOnlyList<Bill> Bills { get; init; }
    public required IReadOnlyList<JobCost> JobCosts { get; init; }
    public required IReadOnlyList<OverheadExpense> Overhead { get; init; }
    public required IReadOnlyList<CashTransfer> Transfers { get; init; }
    public required IReadOnlyList<Opportunity> Opportunities { get; init; }
    public required IReadOnlyDictionary<int, string> UserNames { get; init; }

    public DateOnly AsOf => Company.AsOfDate;
    public DateOnly DataStart => Company.DataStartDate;

    public Dictionary<int, Customer> CustomerById => _customerById ??= Customers.ToDictionary(c => c.Id);
    public Dictionary<int, Vendor> VendorById => _vendorById ??= Vendors.ToDictionary(v => v.Id);
    public Dictionary<int, Project> ProjectById => _projectById ??= Projects.ToDictionary(p => p.Id);
    private Dictionary<int, Customer>? _customerById;
    private Dictionary<int, Vendor>? _vendorById;
    private Dictionary<int, Project>? _projectById;

    public static FinanceData Load(AppDbContext db) => new()
    {
        Company = db.Company.AsNoTracking().Single(),
        Customers = db.Customers.AsNoTracking().ToList(),
        Vendors = db.Vendors.AsNoTracking().ToList(),
        Projects = db.Projects.AsNoTracking().ToList(),
        Invoices = db.Invoices.AsNoTracking().ToList(),
        Bills = db.Bills.AsNoTracking().ToList(),
        JobCosts = db.JobCosts.AsNoTracking().ToList(),
        Overhead = db.OverheadExpenses.AsNoTracking().ToList(),
        Transfers = db.CashTransfers.AsNoTracking().ToList(),
        Opportunities = db.Opportunities.AsNoTracking().ToList(),
        UserNames = db.Users.AsNoTracking().ToDictionary(u => u.Id, u => u.Name),
    };
}

/// <summary>Holds the current snapshot; swapped out when the sample data is regenerated.</summary>
public sealed class FinanceDataStore
{
    private FinanceData? _data;
    public FinanceData Current => _data ?? throw new InvalidOperationException("Financial data not loaded yet.");
    public void Set(FinanceData data) => _data = data;
}
