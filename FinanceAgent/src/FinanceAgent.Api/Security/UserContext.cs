using FinanceAgent.Api.Data;

namespace FinanceAgent.Api.Security;

/// <summary>What a role may see. Checked on the server for every request, for the dashboard and the agent alike.</summary>
public static class Permissions
{
    public const string Financials = "financials";      // P&L, cash, overhead, customer revenue
    public const string Receivables = "receivables";    // invoices and AR aging
    public const string Payables = "payables";          // vendor bills
    public const string Projects = "projects";          // project list, contract values, billing progress
    public const string ProjectCosts = "project-costs"; // job cost, budgets, margins
    public const string Pipeline = "pipeline";          // CRM opportunities
    public const string Admin = "admin";                // manage users

    public static readonly Dictionary<string, string> Descriptions = new()
    {
        [Financials] = "company financials (P&L, cash, overhead, revenue by customer)",
        [Receivables] = "invoices and receivables",
        [Payables] = "vendor bills and payables",
        [Projects] = "the project list",
        [ProjectCosts] = "job costs, budgets and project margins",
        [Pipeline] = "the sales pipeline",
        [Admin] = "user administration",
    };

    public static readonly Dictionary<string, string[]> ByRole = new()
    {
        [Roles.Admin] = new[] { Financials, Receivables, Payables, Projects, ProjectCosts, Pipeline, Admin },
        [Roles.Finance] = new[] { Financials, Receivables, Payables, Projects, ProjectCosts, Pipeline },
        // Project managers see only their own projects (see UserContext.CanSeeProject).
        [Roles.ProjectManager] = new[] { Receivables, Projects, ProjectCosts },
        [Roles.Sales] = new[] { Projects, Pipeline },
    };
}

public sealed class UserContext
{
    public UserContext(AppUser user)
    {
        User = user;
        Granted = new HashSet<string>(Permissions.ByRole.GetValueOrDefault(user.Role) ?? Array.Empty<string>());
    }

    public AppUser User { get; }
    public string Role => User.Role;
    public IReadOnlySet<string> Granted { get; }
    public bool AllProjects => Role != Roles.ProjectManager;

    public bool Has(string permission) => Granted.Contains(permission);

    public bool CanSeeProject(Project p) => AllProjects || p.ProjectManagerId == User.Id;

    public string ScopeDescription => AllProjects
        ? "all projects"
        : "only projects where they are the project manager";
}

/// <summary>Thrown when a role asks for something it can't see. Becomes a 403 with a plain-language reason.</summary>
public class AccessDeniedException : Exception
{
    public AccessDeniedException(string message) : base(message) { }

    public static AccessDeniedException For(UserContext user, string permission) => new(
        $"{user.User.Name} ({user.Role}) doesn't have access to {Permissions.Descriptions[permission]}. " +
        "Ask an administrator if you need it.");
}

public static class UserContextExtensions
{
    public static void Require(this UserContext user, string permission)
    {
        if (!user.Has(permission)) throw AccessDeniedException.For(user, permission);
    }
}
