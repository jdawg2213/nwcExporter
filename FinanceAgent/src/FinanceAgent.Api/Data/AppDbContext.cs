using Microsoft.EntityFrameworkCore;

namespace FinanceAgent.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<CompanyInfo> Company => Set<CompanyInfo>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Vendor> Vendors => Set<Vendor>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Bill> Bills => Set<Bill>();
    public DbSet<JobCost> JobCosts => Set<JobCost>();
    public DbSet<OverheadExpense> OverheadExpenses => Set<OverheadExpense>();
    public DbSet<CashTransfer> CashTransfers => Set<CashTransfer>();
    public DbSet<Opportunity> Opportunities => Set<Opportunity>();
    public DbSet<Dashboard> Dashboards => Set<Dashboard>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<AppUser>().HasIndex(u => u.Email).IsUnique();
        b.Entity<Project>().HasIndex(p => p.Code).IsUnique();
        b.Entity<Invoice>().HasIndex(i => i.Number).IsUnique();
        b.Entity<JobCost>().HasIndex(j => new { j.ProjectId, j.Month });
        b.Entity<Dashboard>().HasIndex(d => d.UserId);

        // Money columns: 18 digits, 2 decimals. Works on SQLite now and on SQL Server later.
        foreach (var entity in b.Model.GetEntityTypes())
            foreach (var prop in entity.GetProperties().Where(p => p.ClrType == typeof(decimal) || p.ClrType == typeof(decimal?)))
            {
                prop.SetPrecision(18);
                prop.SetScale(2);
            }
    }
}
