namespace FinanceAgent.Api.Data;

/// <summary>
/// Builds a made-up general contractor, "Bramblewood Construction Group", with 36 months of history
/// ending on the last day of the previous month. The same seed always gives the same numbers.
///
/// Patterns are planted on purpose so the agent has something real to find:
///  - growth from year to year, with winter slowdowns every year
///  - two finished projects that ran over budget, and one active lab project trending ~16% over
///  - a large warehouse project paused for three months, which dents revenue
///  - one customer (Summit Ridge Properties) paying later and later over the last six months
///  - one disputed invoice (Bluewater Hospitality Group) that has been unpaid for months
///  - one-off overhead spikes: an ERP rollout, an annual audit, a trade show
///  - a few CRM deals that are past their expected close date
///  - materials costs taking a growing share of job cost
/// </summary>
public class SampleDataGenerator
{
    private readonly Random _rng;
    private readonly DateOnly _asOf;
    private readonly DateOnly _start;

    // Lists built up as we go.
    private readonly List<AppUser> _users = new();
    private readonly List<Customer> _customers = new();
    private readonly List<Vendor> _vendors = new();
    private readonly List<Project> _projects = new();
    private readonly List<Invoice> _invoices = new();
    private readonly List<Bill> _bills = new();
    private readonly List<JobCost> _jobCosts = new();
    private readonly List<OverheadExpense> _overhead = new();
    private readonly List<CashTransfer> _transfers = new();
    private readonly List<Opportunity> _opportunities = new();

    private readonly Dictionary<int, double> _customerLateDays = new();

    public const string CompanyName = "Bramblewood Construction Group";

    public SampleDataGenerator(DateOnly asOf, int seed = 20240101)
    {
        _rng = new Random(seed);
        _asOf = asOf;
        _start = MonthStart(asOf).AddMonths(-35);
    }

    /// <summary>The last day of the month before <paramref name="today"/>.</summary>
    public static DateOnly DefaultAsOf(DateOnly today) => new DateOnly(today.Year, today.Month, 1).AddDays(-1);

    public void Populate(AppDbContext db)
    {
        CreateUsers();
        CreateCustomers();
        CreateVendors();
        CreateProjects();
        CreateOverhead();
        CreateTransfers();
        CreateOpportunities();

        db.Company.Add(new CompanyInfo
        {
            Id = 1,
            Name = CompanyName,
            Industry = "Commercial general contractor (fictitious sample company)",
            City = "Riverbend",
            AsOfDate = _asOf,
            DataStartDate = _start,
            OpeningCash = 3_400_000m,
        });
        db.Users.AddRange(_users);
        db.Customers.AddRange(_customers);
        db.Vendors.AddRange(_vendors);
        db.Projects.AddRange(_projects);
        db.Invoices.AddRange(_invoices);
        db.Bills.AddRange(_bills);
        db.JobCosts.AddRange(_jobCosts);
        db.OverheadExpenses.AddRange(_overhead);
        db.CashTransfers.AddRange(_transfers);
        db.Opportunities.AddRange(_opportunities);
        db.SaveChanges();
    }

    // ---------- helpers ----------

    private static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);
    private DateOnly Month(int m) => _start.AddMonths(m);
    private int AsOfMonthIndex => 35;

    private double Normal(double mean, double sd)
    {
        var u1 = 1.0 - _rng.NextDouble();
        var u2 = _rng.NextDouble();
        return mean + sd * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    private double Uniform(double lo, double hi) => lo + (hi - lo) * _rng.NextDouble();
    private T Pick<T>(IReadOnlyList<T> items) => items[_rng.Next(items.Count)];
    private static decimal Money(double v) => Math.Round((decimal)v, 2);
    private static decimal Round1000(double v) => Math.Round((decimal)v / 1000m) * 1000m;

    private static readonly double[] Seasonality =
        // Jan  Feb   Mar   Apr   May   Jun   Jul   Aug   Sep   Oct   Nov   Dec
        { 0.72, 0.78, 0.94, 1.02, 1.08, 1.12, 1.12, 1.10, 1.06, 1.02, 0.94, 0.80 };

    // ---------- people and companies ----------

    private void CreateUsers()
    {
        (string name, string role, string title)[] people =
        {
            ("Dana Whitfield", Roles.Admin, "Operations Director"),
            ("Alex Moreno", Roles.Finance, "Controller"),
            ("Priya Raman", Roles.Finance, "Staff Accountant"),
            ("Marcus Chen", Roles.ProjectManager, "Senior Project Manager"),
            ("Elena Novak", Roles.ProjectManager, "Project Manager"),
            ("Sam Okafor", Roles.ProjectManager, "Project Manager"),
            ("Grace Lindqvist", Roles.ProjectManager, "Project Manager"),
            ("Jordan Ellis", Roles.Sales, "Business Development Manager"),
            ("Riley Park", Roles.Sales, "Estimator"),
        };
        var id = 1;
        foreach (var (name, role, title) in people)
        {
            var email = name.ToLowerInvariant().Replace(' ', '.') + "@bramblewood.example";
            _users.Add(new AppUser { Id = id++, Name = name, Email = email, Role = role, Title = title });
        }
    }

    private List<AppUser> PMs => _users.Where(u => u.Role == Roles.ProjectManager).ToList();
    private List<AppUser> SalesPeople => _users.Where(u => u.Role == Roles.Sales).ToList();

    private void CreateCustomers()
    {
        (string name, string sector, int terms, double late)[] list =
        {
            ("Copperleaf Unified School District", "Education", 45, 12),
            ("Lakeshore Medical Partners", "Healthcare", 30, 6),
            ("Harborview Senior Living", "Healthcare", 30, 9),
            ("Summit Ridge Properties", "Multifamily", 30, 10),
            ("Ironwood Logistics", "Industrial", 30, 4),
            ("Maple & Main Retail Holdings", "Commercial", 30, 8),
            ("Riverbend County Facilities", "Public", 45, 16),
            ("Pinecrest Community College", "Education", 45, 11),
            ("Northgate Office Partners", "Commercial", 30, 5),
            ("Bluewater Hospitality Group", "Commercial", 30, 14),
            ("Granite Peak Apartments", "Multifamily", 30, 7),
            ("Foxtail Food Processing", "Industrial", 30, 3),
            ("Westbrook Dental Group", "Healthcare", 30, 2),
            ("Silverline Data Centers", "Industrial", 30, 1),
            ("Oak Hollow Fellowship", "Nonprofit", 30, 9),
            ("Evergreen Credit Union", "Commercial", 30, 2),
            ("Tidewater Biotech", "Industrial", 30, 6),
            ("Cobalt Self Storage", "Commercial", 30, 5),
        };
        var id = 1;
        foreach (var (name, sector, terms, late) in list)
        {
            _customers.Add(new Customer { Id = id, Name = name, Sector = sector, City = "Riverbend", PaymentTermsDays = terms });
            _customerLateDays[id] = late;
            id++;
        }
    }

    private Customer CustomerNamed(string name) => _customers.First(c => c.Name == name);

    private void CreateVendors()
    {
        (string name, string cat, int terms)[] list =
        {
            ("Tri-County Lumber & Supply", CostCategories.Materials, 30),
            ("Apex Ready-Mix Concrete", CostCategories.Materials, 30),
            ("Keystone Steel Fabricators", CostCategories.Materials, 45),
            ("Volt Electrical Supply", CostCategories.Materials, 30),
            ("Harbor Plumbing Supply", CostCategories.Materials, 30),
            ("Precision Electric LLC", CostCategories.Subcontractor, 45),
            ("BlueLine Mechanical", CostCategories.Subcontractor, 45),
            ("Topline Roofing Co.", CostCategories.Subcontractor, 30),
            ("Clearview Glazing", CostCategories.Subcontractor, 30),
            ("Crestline Drywall & Paint", CostCategories.Subcontractor, 30),
            ("Ground Up Excavation", CostCategories.Subcontractor, 30),
            ("Big Iron Equipment Rentals", CostCategories.Equipment, 30),
            ("LiftPro Aerial Rentals", CostCategories.Equipment, 30),
        };
        var id = 1;
        foreach (var (name, cat, terms) in list)
            _vendors.Add(new Vendor { Id = id++, Name = name, Category = cat, PaymentTermsDays = terms });
    }

    // ---------- projects, job cost, invoices, bills ----------

    private sealed record ProjectPlan(
        string Customer, string? Name, int StartMonth, int Duration, double Contract,
        double CostFactor, double PlannedMargin, int PauseStart = -1, int PauseLength = 0);

    private static readonly Dictionary<string, string[]> NameTemplates = new()
    {
        ["Education"] = new[] { "Elementary Modernization", "Science Wing Addition", "Athletic Fieldhouse", "Library Renovation", "Classroom Addition" },
        ["Healthcare"] = new[] { "Outpatient Clinic Fit-out", "Imaging Suite Renovation", "Medical Office Building", "Memory Care Wing", "Surgery Center Upgrade" },
        ["Multifamily"] = new[] { "Apartments Phase 2", "Townhome Community", "Mixed-Use Building", "Clubhouse & Amenities" },
        ["Industrial"] = new[] { "Distribution Warehouse", "Cold Storage Expansion", "Production Line Fit-out", "Lab Build-out", "Loading Dock Expansion" },
        ["Commercial"] = new[] { "Tenant Improvement", "Retail Center Refresh", "Lobby Renovation", "Branch Office", "Headquarters Remodel" },
        ["Public"] = new[] { "Public Works Facility", "Fire Station Renovation", "Courthouse Annex Remodel", "Parks Maintenance Building" },
        ["Nonprofit"] = new[] { "Fellowship Hall Addition", "Community Center Renovation" },
    };

    private void CreateProjects()
    {
        var plans = new List<ProjectPlan>
        {
            // Planted stories (month index 0 = first month of data, 35 = last closed month).
            new("Lakeshore Medical Partners", "Imaging Suite Renovation", 8, 9, 2_350_000, 1.13, 0.14),
            new("Harborview Senior Living", "Memory Care Wing", 12, 8, 1_780_000, 1.10, 0.13),
            new("Copperleaf Unified School District", "Science Wing Addition", 10, 10, 3_100_000, 0.93, 0.13),
            new("Bluewater Hospitality Group", "Lobby & Guest Floor Renovation", 17, 10, 1_920_000, 1.01, 0.14),
            new("Summit Ridge Properties", "Apartments Phase 2", 21, 13, 3_250_000, 1.00, 0.12),
            new("Ironwood Logistics", "Distribution Warehouse", 25, 11, 5_200_000, 1.01, 0.11, PauseStart: 29, PauseLength: 3),
            new("Tidewater Biotech", "Lab Build-out", 27, 12, 4_100_000, 1.16, 0.15),
        };

        // Everything else is random. Projects start before the data window too, so the first months
        // aren't empty. Work signed for the next three months is in as "Upcoming" (backlog, no costs yet).
        for (var m = -11; m <= 38; m++)
        {
            var yearIndex = Math.Max(0, m) / 12; // 0, 1, 2
            var rate = 1.05 + (m < 12 ? 0.0 : m < 24 ? 0.36 : 0.55);
            var starts = (int)Math.Floor(rate + _rng.NextDouble()); // averages to `rate`
            for (var i = 0; i < starts; i++)
            {
                var contract = Math.Exp(Normal(Math.Log(1_250_000), 0.55));
                contract = Math.Clamp(contract, 260_000, 4_800_000) * (1 + 0.035 * yearIndex);
                var duration = (int)Math.Clamp(Math.Round(5 + contract / 350_000 + Normal(0, 1.2)), 4, 18);
                var costFactor = Math.Clamp(Normal(1.0, 0.02), 0.96, 1.04);
                var margin = Uniform(0.12, 0.19);
                var customer = Pick(_customers).Name;
                plans.Add(new ProjectPlan(customer, null, m, duration, contract, costFactor, margin));
            }
        }

        plans = plans.OrderBy(p => p.StartMonth).ToList();

        var invoiceSeq = 10001;
        var billSeq = 50001;
        var jobCostId = 1;
        var invoiceId = 1;
        var billId = 1;
        var pmIndex = 0;
        var seqByYear = new Dictionary<int, int>();

        for (var pi = 0; pi < plans.Count; pi++)
        {
            var plan = plans[pi];
            var customer = CustomerNamed(plan.Customer);
            var startDate = Month(plan.StartMonth).AddDays(_rng.Next(0, 10));
            var seq = seqByYear.GetValueOrDefault(startDate.Year) + 1;
            seqByYear[startDate.Year] = seq;
            var name = plan.Name ?? Pick(NameTemplates[customer.Sector]);
            var shortName = string.Join(' ', customer.Name.Split(' ').Take(2)).TrimEnd('&').Trim();

            var contract = Round1000(plan.Contract);
            var budget = Round1000((double)contract * (1 - plan.PlannedMargin));
            var pm = PMs[pmIndex++ % PMs.Count];

            var project = new Project
            {
                Id = pi + 1,
                Code = $"P{startDate.Year % 100:00}-{seq:000}",
                Name = $"{shortName} {name}",
                CustomerId = customer.Id,
                ProjectManagerId = pm.Id,
                Sector = customer.Sector,
                StartDate = startDate,
                PlannedEndDate = Month(plan.StartMonth + plan.Duration - 1).AddMonths(1).AddDays(-1),
                ContractValue = contract,
                BudgetCost = budget,
            };

            // Progress per working month: an S-curve, bent by the season.
            var weights = new double[plan.Duration];
            for (var k = 0; k < plan.Duration; k++)
            {
                var month = Month(plan.StartMonth + k);
                weights[k] = (0.25 + Math.Sin(Math.PI * (k + 0.5) / plan.Duration)) * Seasonality[month.Month - 1];
            }
            var total = weights.Sum();
            for (var k = 0; k < plan.Duration; k++) weights[k] /= total;

            // Calendar months, with any pause inserted.
            var calendar = new List<(int monthIndex, double weight)>();
            var cm = plan.StartMonth;
            for (var k = 0; k < plan.Duration; k++)
            {
                if (plan.PauseLength > 0 && cm == plan.PauseStart) cm += plan.PauseLength;
                calendar.Add((cm, weights[k]));
                cm++;
            }
            var lastMonth = calendar[^1].monthIndex;
            var finished = lastMonth <= AsOfMonthIndex;
            project.Status = finished ? "Completed" : plan.StartMonth > AsOfMonthIndex ? "Upcoming" : "Active";
            if (finished) project.ActualEndDate = Month(lastMonth).AddMonths(1).AddDays(-1);
            if (!finished && plan.PauseLength > 0 && AsOfMonthIndex >= plan.PauseStart && AsOfMonthIndex < plan.PauseStart + plan.PauseLength)
                project.Status = "OnHold";
            _projects.Add(project);

            foreach (var (monthIndex, weight) in calendar)
            {
                if (monthIndex > AsOfMonthIndex) break;
                var month = Month(monthIndex);
                var yearsIn = (monthIndex - (-12)) / 12.0;

                // Job cost for the month, split by category. Materials take a growing share over time.
                var monthCost = (double)budget * plan.CostFactor * weight * Math.Clamp(Normal(1, 0.05), 0.85, 1.15);
                var shares = new Dictionary<string, double>
                {
                    [CostCategories.Labor] = 0.31,
                    [CostCategories.Materials] = 0.25 + 0.018 * yearsIn,
                    [CostCategories.Subcontractor] = 0.33,
                    [CostCategories.Equipment] = 0.07,
                    [CostCategories.Other] = 0.03,
                };
                var shareTotal = shares.Values.Sum();
                foreach (var (cat, share) in shares)
                {
                    var amount = Money(monthCost * share / shareTotal * Math.Clamp(Normal(1, 0.06), 0.8, 1.2));
                    _jobCosts.Add(new JobCost { Id = jobCostId++, ProjectId = project.Id, Month = month, Category = cat, Amount = amount });

                    if (cat is CostCategories.Materials or CostCategories.Subcontractor or CostCategories.Equipment)
                    {
                        var vendors = _vendors.Where(v => v.Category == cat).ToList();
                        var parts = cat == CostCategories.Equipment ? 1 : _rng.Next(1, 3);
                        var remaining = amount;
                        for (var b = 0; b < parts; b++)
                        {
                            var part = b == parts - 1 ? remaining : Math.Round(amount * (decimal)Uniform(0.35, 0.65), 2);
                            remaining -= part;
                            var vendor = Pick(vendors);
                            var issue = month.AddDays(_rng.Next(0, DateTime.DaysInMonth(month.Year, month.Month)));
                            var due = issue.AddDays(vendor.PaymentTermsDays);
                            var paid = due.AddDays((int)Math.Round(Math.Clamp(Normal(-2, 4), -12, 10)));
                            _bills.Add(new Bill
                            {
                                Id = billId++,
                                Number = $"B-{billSeq++}",
                                VendorId = vendor.Id,
                                ProjectId = project.Id,
                                Category = cat,
                                IssueDate = issue,
                                DueDate = due,
                                Amount = part,
                                PaidDate = paid <= _asOf ? paid : null,
                            });
                        }
                    }
                }

                // Progress billing at month end, by planned progress.
                var invoiceDate = month.AddMonths(1).AddDays(-1 - _rng.Next(0, 4));
                var invoiceAmount = Money((double)contract * weight);
                var invoice = new Invoice
                {
                    Id = invoiceId++,
                    Number = $"INV-{invoiceSeq++}",
                    CustomerId = customer.Id,
                    ProjectId = project.Id,
                    IssueDate = invoiceDate,
                    DueDate = invoiceDate.AddDays(customer.PaymentTermsDays),
                    Amount = invoiceAmount,
                };
                var late = _customerLateDays[customer.Id];
                if (customer.Name == "Summit Ridge Properties" && monthIndex >= AsOfMonthIndex - 7)
                    late = 38 + (monthIndex - (AsOfMonthIndex - 7)) * 6; // getting steadily worse
                var paidDate = invoice.DueDate.AddDays((int)Math.Round(Math.Max(-6, Normal(late, 5))));
                invoice.PaidDate = paidDate <= _asOf ? paidDate : null;
                _invoices.Add(invoice);
            }
        }

        // The Bluewater dispute: the project's largest invoice in its final three months was never paid.
        var bluewater = _projects.First(p => p.CustomerId == CustomerNamed("Bluewater Hospitality Group").Id && p.Name.Contains("Lobby"));
        var disputed = _invoices.Where(i => i.ProjectId == bluewater.Id).OrderByDescending(i => i.IssueDate).Take(3).OrderByDescending(i => i.Amount).First();
        disputed.PaidDate = null;
        disputed.Note = "Disputed: customer is withholding payment over change order #7 pricing.";
    }

    // ---------- overhead and other cash ----------

    private void CreateOverhead()
    {
        (string cat, double baseAmount, double noise)[] lines =
        {
            ("Office & Admin Salaries", 96_000, 0.02),
            ("Rent & Facilities", 18_500, 0.0),
            ("Insurance", 12_400, 0.0),
            ("Vehicles & Fuel", 8_800, 0.10),
            ("Software & IT", 5_600, 0.06),
            ("Marketing & Business Development", 4_900, 0.15),
            ("Professional Fees", 3_800, 0.12),
            ("Utilities & Phone", 3_100, 0.08),
            ("Travel & Meals", 2_700, 0.20),
            ("Training & Safety", 1_900, 0.20),
            ("Bank Fees & Interest", 950, 0.10),
        };
        var id = 1;
        for (var m = 0; m <= AsOfMonthIndex; m++)
        {
            var month = Month(m);
            var years = m / 12.0;
            foreach (var (cat, baseAmount, noise) in lines)
            {
                var amount = baseAmount * Math.Pow(1.06, years);
                if (cat == "Rent & Facilities") amount = baseAmount * Math.Pow(1.03, month.Year - _start.Year);
                if (cat == "Insurance") amount = baseAmount * Math.Pow(1.09, month.Year - _start.Year);
                if (cat == "Utilities & Phone") amount *= month.Month is 1 or 2 or 7 or 8 or 12 ? 1.25 : 0.92;
                amount *= Math.Clamp(Normal(1, noise), 0.6, 1.4);

                // One-off spikes.
                if (cat == "Professional Fees" && month.Month == 3) amount += 17_500;            // annual audit
                if (cat == "Software & IT" && m == AsOfMonthIndex - 9) amount += 41_000;         // ERP rollout
                if (cat == "Marketing & Business Development" && m == AsOfMonthIndex - 1) amount += 23_500; // trade show
                if (cat == "Office & Admin Salaries" && month.Month == 12) amount += 38_000;      // year-end bonuses

                _overhead.Add(new OverheadExpense { Id = id++, Month = month, Category = cat, Amount = Money(amount) });
            }
        }
    }

    private void CreateTransfers()
    {
        var id = 1;
        for (var m = 0; m <= AsOfMonthIndex; m++)
        {
            var month = Month(m);
            if (month.Month is 1 or 4 or 7 or 10)
            {
                var amount = 175_000 + 25_000 * (m / 12);
                _transfers.Add(new CashTransfer { Id = id++, Date = month.AddDays(14), Description = "Quarterly owner distribution", Amount = -amount });
            }
        }
    }

    // ---------- CRM pipeline ----------

    private static readonly string[] LossReasons =
        { "Price", "Lost to competitor", "Owner cancelled project", "Schedule didn't work", "Owner chose design-build team", "Budget not approved" };

    private void CreateOpportunities()
    {
        var id = 1;

        // Every project was a won deal first.
        foreach (var p in _projects)
        {
            var created = p.StartDate.AddDays(-_rng.Next(75, 170));
            var closed = p.StartDate.AddDays(-_rng.Next(15, 45));
            if (closed >= _asOf) closed = _asOf.AddDays(-_rng.Next(3, 25)); // signed before the as-of date
            if (created >= closed) created = closed.AddDays(-_rng.Next(60, 120));
            _opportunities.Add(new Opportunity
            {
                Id = id++,
                Name = p.Name,
                CustomerId = p.CustomerId,
                OwnerId = Pick(SalesPeople).Id,
                Sector = p.Sector,
                Stage = "Won",
                Probability = 100,
                EstimatedValue = Round1000((double)p.ContractValue * Uniform(0.94, 1.06)),
                CreatedDate = created,
                ExpectedCloseDate = closed.AddDays(_rng.Next(-20, 20)),
                ClosedDate = closed,
                ProjectId = p.Id,
            });
        }

        // Lost deals, about 1.3 for every win in the window.
        var wonInWindow = _opportunities.Count(o => o.ClosedDate >= _start);
        for (var i = 0; i < (int)(wonInWindow * 1.3); i++)
        {
            var customer = Pick(_customers);
            var closed = _start.AddDays(_rng.Next(0, _asOf.DayNumber - _start.DayNumber));
            _opportunities.Add(new Opportunity
            {
                Id = id++,
                Name = $"{string.Join(' ', customer.Name.Split(' ').Take(2)).TrimEnd('&').Trim()} {Pick(NameTemplates[customer.Sector])}",
                CustomerId = customer.Id,
                OwnerId = Pick(SalesPeople).Id,
                Sector = customer.Sector,
                Stage = "Lost",
                Probability = 0,
                EstimatedValue = Round1000(Math.Clamp(Math.Exp(Normal(Math.Log(1_300_000), 0.6)), 250_000, 6_000_000)),
                CreatedDate = closed.AddDays(-_rng.Next(45, 150)),
                ExpectedCloseDate = closed.AddDays(_rng.Next(-30, 10)),
                ClosedDate = closed,
                LossReason = Pick(LossReasons),
            });
        }

        // Open pipeline as of the as-of date.
        (string stage, int prob, int count)[] open = { ("Lead", 10, 6), ("Qualified", 25, 5), ("Proposal", 50, 5), ("Negotiation", 75, 3) };
        var stalled = 0;
        foreach (var (stage, prob, count) in open)
        {
            for (var i = 0; i < count; i++)
            {
                var customer = Pick(_customers);
                var created = _asOf.AddDays(-_rng.Next(20, 200));
                var expected = _asOf.AddDays(_rng.Next(20, 180));
                if ((stage is "Proposal" or "Negotiation") && stalled < 3)
                {
                    expected = _asOf.AddDays(-_rng.Next(20, 75)); // past due and still open
                    stalled++;
                }
                _opportunities.Add(new Opportunity
                {
                    Id = id++,
                    Name = $"{string.Join(' ', customer.Name.Split(' ').Take(2)).TrimEnd('&').Trim()} {Pick(NameTemplates[customer.Sector])}",
                    CustomerId = customer.Id,
                    OwnerId = Pick(SalesPeople).Id,
                    Sector = customer.Sector,
                    Stage = stage,
                    Probability = prob,
                    EstimatedValue = Round1000(Math.Clamp(Math.Exp(Normal(Math.Log(1_500_000), 0.6)), 300_000, 7_000_000)),
                    CreatedDate = created,
                    ExpectedCloseDate = expected,
                });
            }
        }
    }
}
