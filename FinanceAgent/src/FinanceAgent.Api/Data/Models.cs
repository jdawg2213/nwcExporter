namespace FinanceAgent.Api.Data;

// All money is stored in US dollars. Everything in the sample database is made up.

public static class Roles
{
    public const string Admin = "Admin";
    public const string Finance = "Finance";
    public const string ProjectManager = "ProjectManager";
    public const string Sales = "Sales";

    public static readonly string[] All = { Admin, Finance, ProjectManager, Sales };
}

public class AppUser
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = Roles.Sales;
    public string Title { get; set; } = "";
    public bool Active { get; set; } = true;
}

public class CompanyInfo
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Industry { get; set; } = "";
    public string City { get; set; } = "";
    /// <summary>Last day of the last closed month. Every report is calculated as of this date.</summary>
    public DateOnly AsOfDate { get; set; }
    public DateOnly DataStartDate { get; set; }
    public decimal OpeningCash { get; set; }
}

public class Customer
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Sector { get; set; } = "";
    public string City { get; set; } = "";
    public int PaymentTermsDays { get; set; } = 30;
}

public class Vendor
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Materials, Subcontractor or Equipment.</summary>
    public string Category { get; set; } = "";
    public int PaymentTermsDays { get; set; } = 30;
}

public class Project
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public int ProjectManagerId { get; set; }
    public AppUser? ProjectManager { get; set; }
    public string Sector { get; set; } = "";
    public DateOnly StartDate { get; set; }
    public DateOnly PlannedEndDate { get; set; }
    public DateOnly? ActualEndDate { get; set; }
    public decimal ContractValue { get; set; }
    public decimal BudgetCost { get; set; }
    /// <summary>Upcoming (signed, not started), Active, OnHold or Completed.</summary>
    public string Status { get; set; } = "Active";
}

public class Invoice
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public int ProjectId { get; set; }
    public Project? Project { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public DateOnly? PaidDate { get; set; }
    /// <summary>Optional note, e.g. a dispute.</summary>
    public string? Note { get; set; }
}

public class Bill
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
    public int VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public int ProjectId { get; set; }
    public string Category { get; set; } = "";
    public DateOnly IssueDate { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public DateOnly? PaidDate { get; set; }
}

public static class CostCategories
{
    public const string Labor = "Labor";
    public const string Materials = "Materials";
    public const string Subcontractor = "Subcontractor";
    public const string Equipment = "Equipment";
    public const string Other = "Other";

    public static readonly string[] All = { Labor, Materials, Subcontractor, Equipment, Other };
}

/// <summary>Actual job cost for one project, one month, one cost category.</summary>
public class JobCost
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    /// <summary>First day of the month.</summary>
    public DateOnly Month { get; set; }
    public string Category { get; set; } = "";
    public decimal Amount { get; set; }
}

/// <summary>Company overhead (not charged to a job) for one month and one category.</summary>
public class OverheadExpense
{
    public int Id { get; set; }
    public DateOnly Month { get; set; }
    public string Category { get; set; } = "";
    public decimal Amount { get; set; }
}

/// <summary>Owner distributions and similar cash movements that are not expenses.</summary>
public class CashTransfer
{
    public int Id { get; set; }
    public DateOnly Date { get; set; }
    public string Description { get; set; } = "";
    /// <summary>Negative is money out.</summary>
    public decimal Amount { get; set; }
}

/// <summary>A CRM opportunity.</summary>
public class Opportunity
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public int OwnerId { get; set; }
    public AppUser? Owner { get; set; }
    public string Sector { get; set; } = "";
    /// <summary>Lead, Qualified, Proposal, Negotiation, Won or Lost.</summary>
    public string Stage { get; set; } = "Lead";
    public decimal EstimatedValue { get; set; }
    public int Probability { get; set; }
    public DateOnly CreatedDate { get; set; }
    public DateOnly ExpectedCloseDate { get; set; }
    public DateOnly? ClosedDate { get; set; }
    public int? ProjectId { get; set; }
    public string? LossReason { get; set; }
}

public class Dashboard
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    /// <summary>JSON array of { widget, size } objects.</summary>
    public string LayoutJson { get; set; } = "[]";
}
