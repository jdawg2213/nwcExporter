using System.Globalization;
using System.Text.RegularExpressions;
using FinanceAgent.Api.Api;
using FinanceAgent.Api.Data;
using FinanceAgent.Api.Security;
using FinanceAgent.Api.Services;

namespace FinanceAgent.Api.Agent;

// ---------- what the chat sends and gets back ----------

/// <summary>What the agent remembers between turns, so follow-ups like "what about 2024?" work. The browser sends it back each turn.</summary>
public sealed record AgentContext(string? Intent, string? Period, string? CompareTo, string? Project, string? Customer);

public sealed record AgentRequest(string Message, AgentContext? Context);

/// <summary>A piece of an answer: a paragraph, a bullet list, a heading or a table.</summary>
public sealed record AgentBlock(string Type, string? Text = null, string[]? Items = null, string[]? Columns = null, string[][]? Rows = null);

/// <summary>One tool the agent called, shown under the answer like Copilot's activity view.</summary>
public sealed record AgentToolCall(string Tool, Dictionary<string, string> Args, string Status);

public sealed record AgentReply(AgentBlock[] Blocks, AgentToolCall[] ToolCalls, string[] Suggestions, AgentContext Context);

/// <summary>
/// Stand-in for the Copilot Studio agent, for demos on one computer. No AI and no internet:
/// it matches the question to a tool by keywords, pulls out details (period, project, customer and so on),
/// calls the same tools Copilot would, as the signed-in user, and writes the answer from the exact figures.
/// Access rules apply exactly as they do for Copilot, because the same tool code checks them.
/// </summary>
public sealed class DemoAgent
{
    private readonly FinanceDataStore _store;
    private readonly IServiceProvider _services;

    public DemoAgent(FinanceDataStore store, IServiceProvider services)
    {
        _store = store;
        _services = services;
    }

    private FinanceData D => _store.Current;

    // ---------- intents ----------

    private sealed record Intent(string Id, string[] Keywords);

    // Order matters on ties: earlier wins. Multi-word phrases score higher than single words.
    private static readonly Intent[] Intents =
    {
        new("help", new[] { "help", "what can you do", "what can i ask", "how do i use", "capabilities" }),
        new("whoami", new[] { "who am i", "my access", "what can i see", "my role", "my permissions", "am i allowed" }),
        new("digest", new[] { "digest", "weekly", "briefing", "brief me", "catch me up", "update me", "my update", "summary of the week" }),
        new("insights", new[] { "worry", "worried", "unusual", "risk", "risks", "attention", "problem", "problems", "issue", "issues", "anomal", "red flag", "concern", "watch out", "wrong" }),
        new("metrics", new[] { "how are we doing", "how we doing", "overview", "kpi", "headline", "key metrics", "dashboard", "big picture", "snapshot", "health" }),
        new("overdue", new[] { "overdue", "past due", "late invoice", "late invoices", "collections", "collect", "unpaid invoice", "disputed", "dispute" }),
        new("aging", new[] { "aging", "receivable", "receivables", " ar ", "owe us", "owes us", "outstanding", "who owes" }),
        new("bills", new[] { "bills", "payable", "payables", " ap ", "we owe", "vendor", "vendors", "pay subs", "subcontractor payment", "due to vendors", "payment run" }),
        new("cash", new[] { "cash", "runway", "bank balance", "liquidity", "cash flow", "money in the bank", "burn" }),
        new("expenses", new[] { "overhead", "expense", "expenses", "spending", "spend", "g&a", "sg&a", "rent", "insurance", "salaries", "marketing" }),
        new("jobcosts", new[] { "job cost", "job costs", "cost breakdown", "cost mix", "labor", "materials", "material cost", "subcontractor cost", "equipment cost", "cost category", "cost categories" }),
        new("pipeline", new[] { "pipeline", "deal", "deals", "opportunit", "win rate", "crm", "bids", "bidding", "sales", "prospects", "leads", "close rate", "forecast", "negotiation", "proposal stage", "qualified", "in proposal" }),
        new("customers", new[] { "customer", "customers", "client", "clients", "top customer", "biggest customer", "slow pay", "slow payer", "pays slowly", "paying slowly", "concentration" }),
        new("byyear", new[] { "each year", "by year", "per year", "annual", "yearly", "year by year", "every year", "three years", "3 years" }),
        new("trend", new[] { "trend", "by month", "monthly", "month by month", "best month", "worst month", "seasonal", "seasonality", "each month", "over time", "chart" }),
        new("projects", new[] { "project", "projects", "job", "jobs", "backlog", "over budget", "overrun", "behind", "losing money", "margin by project", "active work", "upcoming work" }),
        new("summary", new[] { "revenue", "sales were", "profit", "p&l", "p and l", "income", "margin", "results", "earnings", "bottom line", "top line", "gross", "net", "how much did we make", "performance", "grow", "growth" }),
    };

    private static readonly string[] FollowUpStarts = { "what about", "how about", "and ", "same for", "now ", "what if", "also ", "then " };

    // ---------- entry points ----------

    public AgentReply Welcome(UserContext u)
    {
        var me = Finance.Me(u);
        var blocks = new List<AgentBlock>
        {
            Para($"Hi {u.User.Name.Split(' ')[0]}. I'm the finance agent for {D.Company.Name}. The data is as of {Date(D.AsOf)}."),
            Para($"As {Article(RoleName(u.Role))} you can see {JoinAnd(me.CanSee)}." + (me.CannotSee.Length > 0 ? $" You can't see {JoinAnd(me.CannotSee)}." : "")),
            Para("Ask a question in plain words, or start with one of these."),
        };
        return new(blocks.ToArray(), new[] { new AgentToolCall("whoAmI", new(), "ok") }, Starters(u), new AgentContext(null, null, null, null, null));
    }

    public AgentReply Ask(UserContext u, AgentRequest request)
    {
        var turn = new Turn(this, u, request.Context ?? new AgentContext(null, null, null, null, null));
        var message = (request.Message ?? "").Trim();
        if (message.Length == 0) return turn.Finish(new[] { Para("Ask me something about the company's finances, projects or pipeline.") }, null);
        if (message.Length > 1000) message = message[..1000];

        try
        {
            return turn.Answer(message);
        }
        catch (AccessDeniedException ex)
        {
            return turn.Finish(new[]
            {
                Para(ex.Message.Replace(" Ask an administrator if you need it.", "")),
                Para("An administrator can change your access in Users & access. Here's what I can help you with instead:"),
                List(Capabilities(u)),
            }, "denied");
        }
        catch (PeriodException ex)
        {
            return turn.Finish(new[] { Para(ex.Message) }, "error");
        }
        catch (KeyNotFoundException ex)
        {
            return turn.Finish(new[] { Para(ex.Message.Replace(" Use listProjects to find the code.", " Ask me to list your projects to see the codes.")) }, "error");
        }
    }

    private FinanceService Finance => _services.GetRequiredService<FinanceService>();

    // ---------- one turn of conversation ----------

    private sealed class Turn
    {
        private readonly DemoAgent _agent;
        private readonly UserContext _u;
        private readonly AgentContext _previous;
        private readonly List<AgentToolCall> _calls = new();
        private string? _intent, _period, _compareTo, _project, _customer;

        public Turn(DemoAgent agent, UserContext u, AgentContext previous)
        {
            _agent = agent;
            _u = u;
            _previous = previous;
        }

        private FinanceData D => _agent.D;

        /// <summary>Calls a tool the same way Copilot would (same code, same access checks) and records it.</summary>
        public T Call<T>(string tool, Dictionary<string, string> args, Func<T> run)
        {
            try
            {
                var result = run();
                _calls.Add(new AgentToolCall(tool, args, "ok"));
                return result;
            }
            catch (AccessDeniedException)
            {
                _calls.Add(new AgentToolCall(tool, args, "denied"));
                throw;
            }
            catch (Exception)
            {
                _calls.Add(new AgentToolCall(tool, args, "error"));
                throw;
            }
        }

        public AgentReply Finish(IEnumerable<AgentBlock> blocks, string? status)
        {
            var context = new AgentContext(_intent ?? _previous.Intent, _period, _compareTo, _project, _customer);
            return new AgentReply(blocks.ToArray(), _calls.ToArray(), _agent.SuggestionsFor(_u, _intent), context);
        }

        public AgentReply Answer(string message)
        {
            var text = " " + Regex.Replace(message.ToLowerInvariant(), @"[^\w&%$.\-/' ]", " ") + " ";
            text = Regex.Replace(text, @"\s+", " ");

            // Details first, then pick the intent.
            (_compareTo, text) = ExtractCompare(text);
            _period = ExtractPeriod(text);
            var project = FindProject(text, out var ambiguous);
            var customer = FindCustomer(text);
            // "it", "that project", "this job" point back at the project from the last answer.
            if (project is null && _previous.Project is not null && Regex.IsMatch(text, @"\b(it|its|that project|this project|that job|this job|the project)\b"))
                project = D.Projects.FirstOrDefault(p => p.Code == _previous.Project && _u.CanSeeProject(p));
            if (project is not null) customer = null;

            var (intent, score) = BestIntent(text);
            var isFollowUp = FollowUpStarts.Any(f => text.TrimStart().StartsWith(f));

            // A named project or customer with no other topic is a question about that project or customer.
            if (score == 0 && !isFollowUp && project is not null) intent = "project";
            else if (score == 0 && !isFollowUp && customer is not null) intent = "customer";

            // A follow-up with no new topic ("what about Q2?") repeats the last question with the new details.
            else if ((score == 0 || (isFollowUp && score <= 2)) && _previous.Intent is { } last && (_period is not null || project is not null || customer is not null || _compareTo is not null || isFollowUp))
            {
                if (project is not null && last is not ("project" or "projects" or "jobcosts")) last = "project";
                else if (customer is not null && last is not ("aging" or "customer" or "customers" or "overdue")) last = "customer";
                intent = last;
                _period ??= _previous.Period;
                _compareTo ??= _previous.CompareTo;
                if (project is null && customer is null)
                {
                    project = D.Projects.FirstOrDefault(p => p.Code == _previous.Project && _u.CanSeeProject(p));
                    customer = D.Customers.FirstOrDefault(c => c.Name == _previous.Customer);
                }
            }

            // A project code or a clearly named project points at that project.
            if (project is not null && intent is null or "projects" or "summary" or "trend")
                intent = "project";
            if (customer is not null && intent is null) intent = "customer";
            // "How are we doing this year vs last year?" is a results question, not the general overview.
            if (intent == "metrics" && (_period is not null || _compareTo is not null)) intent = "summary";

            if (ambiguous.Count > 1 && (intent is null or "project"))
            {
                _intent = "projects";
                return Finish(new[]
                {
                    Para("More than one project matches. Which one do you mean?"),
                    List(ambiguous.Take(6).Select(p => $"{p.Code} {p.Name} ({StatusName(p.Status)})")),
                }, null) with { Suggestions = ambiguous.Take(4).Select(p => $"Tell me about {p.Code}").ToArray() };
            }

            _intent = intent;
            _project = project?.Code;
            _customer = customer?.Name;

            if (intent is null) return Unknown(message);
            if (IsOffTopic(text) && score <= 2) return Unknown(message);

            var blocks = intent switch
            {
                "help" => Help(),
                "whoami" => WhoAmI(),
                "digest" => Digest(),
                "insights" => Insights(text),
                "metrics" => Metrics(),
                "overdue" => Overdue(text),
                "aging" => Aging(customer),
                "customer" => CustomerDetail(customer!),
                "bills" => Bills(text),
                "cash" => Cash(),
                "expenses" => Expenses(),
                "jobcosts" => JobCosts(project),
                "pipeline" => Pipeline(text),
                "customers" => customer is not null ? CustomerDetail(customer) : Customers(text),
                "byyear" => ByYear(),
                "trend" => Trend(text),
                "projects" => Projects(text),
                "project" => ProjectDetail(project!),
                "summary" => Summary(text),
                _ => Help(),
            };
            return Finish(blocks, null);
        }

        // ---------- understanding the question ----------

        private static (string? intent, int score) BestIntent(string text)
        {
            string? best = null;
            var bestScore = 0;
            foreach (var intent in Intents)
            {
                var score = 0;
                foreach (var k in intent.Keywords)
                    if (text.Contains(k)) score += k.Trim().Contains(' ') ? 3 : 2;
                if (score > bestScore) { best = intent.Id; bestScore = score; }
            }
            return (best, bestScore);
        }

        private static readonly string[] OffTopic = { "weather", "joke", "recipe", "sports", "movie", "song", "poem", "stock price", "bitcoin" };
        private static bool IsOffTopic(string text) => OffTopic.Any(text.Contains);

        private static (string? compare, string text) ExtractCompare(string text)
        {
            var m = Regex.Match(text, @"\b(?:vs\.?|versus|compared (?:to|with)|against|over|relative to)\s+(?:the\s+)?(?:same (?:period|time|quarter|month) )?(last|prior|previous)\s+(year|period|quarter|month)\b");
            if (m.Success)
            {
                var compare = m.Groups[2].Value == "year" ? "prior-year" : "prior-period";
                return (compare, text.Remove(m.Index, m.Length).Insert(m.Index, " "));
            }
            if (Regex.IsMatch(text, @"\b(year over year|yoy|y/y)\b")) return ("prior-year", text);
            if (Regex.IsMatch(text, @"\b(sequential|quarter over quarter|qoq|month over month|mom)\b")) return ("prior-period", text);
            return (null, text);
        }

        private static readonly string[] MonthNames = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames.Take(12).Select(m => m.ToLowerInvariant()).ToArray();

        private string? ExtractPeriod(string text)
        {
            var asOf = D.AsOf;
            Match m;
            if ((m = Regex.Match(text, @"\bq([1-4])(?:\s+of)?\s+(20\d{2})\b")).Success) return $"{m.Groups[2].Value}-Q{m.Groups[1].Value}";
            if ((m = Regex.Match(text, @"\b(20\d{2})\s*-?\s*q([1-4])\b")).Success) return $"{m.Groups[1].Value}-Q{m.Groups[2].Value}";
            if ((m = Regex.Match(text, @"\b(?:q([1-4])|(first|second|third|fourth) quarter)\b")).Success)
            {
                var q = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : Array.IndexOf(new[] { "first", "second", "third", "fourth" }, m.Groups[2].Value) + 1;
                var year = new DateOnly(asOf.Year, q * 3, 1).AddMonths(1).AddDays(-1) <= asOf ? asOf.Year : asOf.Year - 1;
                return $"{year}-Q{q}";
            }
            for (var i = 0; i < 12; i++)
            {
                var name = MonthNames[i];
                var abbr = name[..3];
                if ((m = Regex.Match(text, $@"\b(?:{name}|{abbr})\.?\s+(20\d{{2}})\b")).Success) return $"{m.Groups[1].Value}-{i + 1:00}";
                if (Regex.IsMatch(text, $@"\b(?:in|for|during|of) (?:{name}|{abbr})\b") || Regex.IsMatch(text, $@"\b{name}\b"))
                {
                    var year = new DateOnly(asOf.Year, i + 1, 1) <= asOf ? asOf.Year : asOf.Year - 1;
                    return $"{year}-{i + 1:00}";
                }
            }
            if ((m = Regex.Match(text, @"\b(?:last|past|previous|trailing) (\d{1,2}) months\b")).Success) return $"last-{m.Groups[1].Value}-months";
            if (Regex.IsMatch(text, @"\b(last|past|trailing) (12|twelve) months\b|\bttm\b|\bpast year\b")) return "last-12-months";
            if (Regex.IsMatch(text, @"\b(ytd|year to date|this year|so far this year|current year)\b")) return "ytd";
            if (Regex.IsMatch(text, @"\b(qtd|this quarter|quarter to date|current quarter)\b")) return "qtd";
            if (Regex.IsMatch(text, @"\b(last|previous|prior) quarter\b")) return "last-quarter";
            if (Regex.IsMatch(text, @"\b(last|previous|prior) month\b|\bthis month\b|\blatest month\b")) return "last-month";
            if (Regex.IsMatch(text, @"\b(last|previous|prior) year\b")) return "last-year";
            if (Regex.IsMatch(text, @"\b(all time|all data|since the start|three years|3 years|whole period|entire period)\b")) return "all";
            if ((m = Regex.Match(text, @"\b(20\d{2})\b")).Success) return m.Groups[1].Value;
            return null;
        }

        private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "the", "and", "project", "phase", "building", "center", "renovation", "addition", "expansion", "fit-out", "build-out",
            "office", "community", "unified", "school", "district", "medical", "senior", "food", "data", "logistics", "county",
            "partners", "group", "properties", "living", "college", "holdings", "storage", "hospitality", "apartments", "&",
        };

        private Project? FindProject(string text, out List<Project> ambiguous)
        {
            ambiguous = new();
            var code = Regex.Match(text, @"\bp\d{2}-\d{3}\b");
            var visible = D.Projects.Where(_u.CanSeeProject).ToList();
            if (code.Success)
            {
                var hit = D.Projects.FirstOrDefault(p => p.Code.Equals(code.Value, StringComparison.OrdinalIgnoreCase));
                // Same answer for a project that doesn't exist and one the user can't see.
                if (hit is null || !_u.CanSeeProject(hit)) throw new KeyNotFoundException($"I couldn't find {code.Value.ToUpperInvariant()} among the projects you can see.");
                return hit;
            }

            // Name match: needs the customer's brand word plus a distinctive word from the project name.
            var scored = visible.Select(p =>
            {
                var words = p.Name.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var brand = words[0];
                if (!Regex.IsMatch(text, $@"\b{Regex.Escape(brand)}\b")) return (p, 0);
                var extra = words.Skip(1).Count(w => w.Length >= 3 && !GenericWords.Contains(w) && Regex.IsMatch(text, $@"\b{Regex.Escape(w[..Math.Min(w.Length, 5)])}"));
                var generic = words.Skip(1).Count(w => w.Length > 3 && GenericWords.Contains(w) && text.Contains(w));
                return (p, 1 + extra * 2 + generic);
            }).Where(x => x.Item2 >= 3).OrderByDescending(x => x.Item2).ThenBy(x => x.p.Status == "Completed").ThenByDescending(x => x.p.StartDate).ToList();
            if (scored.Count == 0) return null;
            var top = scored.Where(x => x.Item2 == scored[0].Item2).Select(x => x.p).ToList();
            if (top.Count > 1) { ambiguous = top; return null; }
            return top[0];
        }

        private Customer? FindCustomer(string text)
        {
            foreach (var c in D.Customers)
            {
                var brand = c.Name.ToLowerInvariant().Split(' ')[0];
                if (text.Contains(c.Name.ToLowerInvariant()) || Regex.IsMatch(text, $@"\b{Regex.Escape(brand)}\b")) return c;
            }
            return null;
        }

        // ---------- answers ----------

        private Dictionary<string, string> Args(params (string k, string? v)[] pairs) =>
            pairs.Where(p => !string.IsNullOrEmpty(p.v)).ToDictionary(p => p.k, p => p.v!);

        private IEnumerable<AgentBlock> Help() => new[]
        {
            Para($"I answer questions about {D.Company.Name}'s finances using the live figures, limited to what your role can see. For example:"),
            List(_agent.Capabilities(_u)),
            Para("You can name a period (\"Q3 2025\", \"last quarter\", \"this year\", \"July\"), a project (\"P26-005\" or \"Tidewater lab\") or a customer, and ask follow-ups like \"what about 2024?\"."),
        };

        private IEnumerable<AgentBlock> WhoAmI()
        {
            var me = Call("whoAmI", new(), () => _agent.Finance.Me(_u));
            return new[]
            {
                Para($"You're signed in as {me.Name}, {me.Title} ({RoleName(me.Role)})."),
                Heading("You can see"), List(me.CanSee),
                me.CannotSee.Length > 0 ? Heading("You can't see") : null,
                me.CannotSee.Length > 0 ? List(me.CannotSee) : null,
                Para("Access is set by your role. An administrator can change it in Users & access."),
            }.Where(b => b is not null)!;
        }

        private IEnumerable<AgentBlock> Metrics()
        {
            var m = Call("getKeyMetrics", new(), () => _agent.Finance.KeyMetrics(_u));
            var items = m.Metrics.Select(k =>
            {
                var value = k.Format == "percent" ? Pct(k.Value) : Money(k.Value);
                var change = k.Change is { } c ? $" ({Direction(c)} {Math.Abs(c)}{(k.ChangeUnit == "pts" ? " points" : "%")} {k.ChangeLabel})" : "";
                return $"{k.Label}: {value}{change}";
            });
            var insights = Call("getInsights", new(), () => _agent.Services.GetRequiredService<InsightService>().Insights(_u));
            var blocks = new List<AgentBlock> { Para($"Here's where things stand as of {Date(m.AsOfDate)}:"), List(items) };
            if (insights.Count > 0)
            {
                blocks.Add(Para(insights.Insights.Count(i => i.Severity == "high") is var high and > 0
                    ? $"{high} {Plural(high, "item needs", "items need")} attention:"
                    : "Nothing urgent. Worth a look:"));
                blocks.Add(List(insights.Insights.Take(3).Select(i => i.Title)));
            }
            return blocks;
        }

        private IEnumerable<AgentBlock> Digest()
        {
            var d = Call("getWeeklyDigest", new(), () => _agent.Services.GetRequiredService<DigestService>().Build(_u));
            var blocks = new List<AgentBlock> { Para($"Here's your update, {d.PreparedFor.Split(' ')[0]}, as of {Date(d.AsOfDate)}.") };
            foreach (var s in d.Sections) { blocks.Add(Heading(s.Title)); blocks.Add(List(s.Points)); }
            if (d.WatchList.Length > 0)
            {
                blocks.Add(Heading("Watch list"));
                blocks.Add(List(d.WatchList.Select(i => $"{SeverityWord(i.Severity)}: {i.Title}")));
            }
            return blocks;
        }

        private IEnumerable<AgentBlock> Insights(string text)
        {
            string? area = null;
            foreach (var (word, a) in new[] { ("cash", "Cash"), ("receivable", "Receivables"), ("customer", "Receivables"), ("payable", "Payables"), ("vendor", "Payables"),
                         ("project", "Projects"), ("job", "Projects"), ("overhead", "Overhead"), ("expense", "Overhead"), ("pipeline", "Pipeline"), ("sales", "Pipeline"),
                         ("margin", "Margin"), ("revenue", "Revenue") })
                if (text.Contains(word)) { area = a; break; }
            var r = Call("getInsights", Args(("area", area)), () => _agent.Services.GetRequiredService<InsightService>().Insights(_u, area));
            if (r.Count == 0) return new[] { Para(area is null ? "Nothing stands out right now in the data you can see." : $"Nothing stands out in {area.ToLowerInvariant()} right now.") };
            var high = r.Insights.Count(i => i.Severity == "high");
            var blocks = new List<AgentBlock>
            {
                Para($"I found {r.Count} {Plural(r.Count, "thing", "things")} worth a look" + (high > 0 ? $", {high} of them high priority" : "") + $" ({r.Scope.ToLowerInvariant()}):"),
            };
            foreach (var i in r.Insights.Take(6))
            {
                blocks.Add(Heading($"{SeverityWord(i.Severity)}: {i.Title}"));
                blocks.Add(Para(i.Detail + (i.Suggestion is null ? "" : $" Next step: {i.Suggestion}")));
            }
            if (r.Count > 6) blocks.Add(Para($"There are {r.Count - 6} more. Ask about a specific area (cash, projects, receivables…) to see them."));
            return blocks;
        }

        private IEnumerable<AgentBlock> Summary(string text)
        {
            var period = _period ?? "ytd";
            var compare = _compareTo ?? "prior-year";
            _period = period;
            _compareTo = compare;
            var s = Call("getFinancialSummary", Args(("period", period), ("compareTo", compare)), () => _agent.Finance.Summary(_u, period, compare));
            var c = s.Current;
            var vs = s.ComparisonPeriod is null ? "" : "the " + s.ComparisonPeriod.Label.ToLowerInvariant();
            string Chg(decimal? pct) => pct is { } p ? $", {Direction(p)} {Math.Abs(p)}% on {vs}" : "";

            var focusMargin = Regex.IsMatch(text, @"\bmargin");
            var focusNet = Regex.IsMatch(text, @"\b(net|bottom line|profit|make|made|earn)");
            var lead = focusMargin
                ? $"Gross margin for {s.Period.Label} was {Pct(c.GrossMarginPct)}" + (s.Change?.GrossMarginPoints is { } pts ? $", {Direction(pts)} {Math.Abs(pts)} points on {vs} ({Pct(s.Comparison!.GrossMarginPct)})." : ".")
                : focusNet
                    ? $"Net income for {s.Period.Label} was {Money(c.NetIncome)} ({Pct(c.NetMarginPct)} of revenue){Chg(s.Change?.NetIncomePct)}."
                    : $"Revenue for {s.Period.Label} was {Money(c.Revenue)}{Chg(s.Change?.RevenuePct)}.";

            var blocks = new List<AgentBlock>
            {
                Para(lead),
                Para($"Job costs were {Money(c.CostOfRevenue)}, leaving gross profit of {Money(c.GrossProfit)} ({Pct(c.GrossMarginPct)} margin). Overhead was {Money(c.Overhead)}, so net income was {Money(c.NetIncome)}."),
            };
            if (s.Comparison is { } p)
                blocks.Add(Table(new[] { "", s.Period.Label, s.ComparisonPeriod!.Label, "Change" }, new[]
                {
                    new[] { "Revenue", Money(c.Revenue), Money(p.Revenue), PctChange(s.Change?.RevenuePct) },
                    new[] { "Gross profit", Money(c.GrossProfit), Money(p.GrossProfit), PctChange(s.Change?.GrossProfitPct) },
                    new[] { "Gross margin", Pct(c.GrossMarginPct), Pct(p.GrossMarginPct), s.Change?.GrossMarginPoints is { } g ? $"{Signed(g)} pts" : "–" },
                    new[] { "Overhead", Money(c.Overhead), Money(p.Overhead), PctChange(FinanceService.Growth(c.Overhead, p.Overhead)) },
                    new[] { "Net income", Money(c.NetIncome), Money(p.NetIncome), PctChange(s.Change?.NetIncomePct) },
                }));
            blocks.Add(Para($"Cash collected in the period: {Money(s.CashCollected)}. Cash at the end: {Money(s.EndingCash)}. Revenue is counted when billed; net income is before taxes and owner distributions."));
            return blocks;
        }

        private IEnumerable<AgentBlock> Trend(string text)
        {
            var period = _period ?? "last-12-months";
            _period = period;
            var t = Call("getMonthlyTrend", Args(("period", period)), () => _agent.Finance.MonthlyTrend(_u, period));
            if (t.Months.Length == 0) return new[] { Para("There's no monthly data for that period.") };
            var (label, pick) = text switch
            {
                _ when text.Contains("margin") => ("gross margin", (Func<MonthlyRow, decimal>)(m => m.GrossMarginPct ?? 0)),
                _ when text.Contains("net") || text.Contains("profit") => ("net income", m => m.NetIncome),
                _ when text.Contains("collect") || text.Contains("cash") => ("cash collected", m => m.CashCollected),
                _ => ("revenue", m => m.Revenue),
            };
            string Fmt(decimal v) => label == "gross margin" ? Pct(v) : Money(v);
            var best = t.Months.MaxBy(pick)!;
            var worst = t.Months.MinBy(pick)!;
            var first = t.Months[0];
            var last = t.Months[^1];
            return new[]
            {
                Para($"Month by month for {t.Period.Label.ToLowerInvariant()}: the best month for {label} was {MonthName(best.Month)} ({Fmt(pick(best))}) and the weakest was {MonthName(worst.Month)} ({Fmt(pick(worst))}). " +
                     $"It went from {Fmt(pick(first))} in {MonthName(first.Month)} to {Fmt(pick(last))} in {MonthName(last.Month)}."),
                Table(new[] { "Month", "Revenue", "Gross profit", "Margin", "Net income" },
                    t.Months.Select(m => new[] { MonthName(m.Month), Money(m.Revenue), Money(m.GrossProfit), Pct(m.GrossMarginPct), Money(m.NetIncome) }).ToArray()),
                Para("Winter months are usually slower for the company; summer is the busiest."),
            };
        }

        private IEnumerable<AgentBlock> ByYear()
        {
            var r = Call("getResultsByYear", new(), () => _agent.Finance.ResultsByYear(_u));
            var full = r.Years.Where(y => !y.IsPartial).ToList();
            var blocks = new List<AgentBlock>();
            if (full.Count >= 2 && full[^1].RevenueGrowthPct is { } g)
                blocks.Add(Para($"Revenue grew {g}% in {full[^1].Year}, to {Money(full[^1].Results.Revenue)}. " +
                    (r.Years[^1].IsPartial ? $"{r.Years[^1].Year} so far ({r.Years[^1].MonthsIncluded} months): {Money(r.Years[^1].Results.Revenue)} revenue, {Money(r.Years[^1].Results.NetIncome)} net income." : "")));
            blocks.Add(Table(new[] { "Year", "Revenue", "Growth", "Gross margin", "Overhead", "Net income" },
                r.Years.Select(y => new[]
                {
                    y.IsPartial ? $"{y.Year} ({y.MonthsIncluded} mo)" : y.Year.ToString(),
                    Money(y.Results.Revenue), y.RevenueGrowthPct is { } gr ? $"{Signed(gr)}%" : "–", Pct(y.Results.GrossMarginPct), Money(y.Results.Overhead), Money(y.Results.NetIncome),
                }).ToArray()));
            blocks.Add(Para("Partial years (the first month on file and the current year) aren't compared for growth."));
            return blocks;
        }

        private IEnumerable<AgentBlock> Cash()
        {
            var c = Call("getCashPosition", Args(("months", "6")), () => _agent.Finance.CashPosition(_u, 6));
            var last = c.Months[^1];
            return new[]
            {
                Para($"Cash on hand is {Money(c.CurrentCash)} as of {Date(c.AsOfDate)}. That covers about {c.MonthsCovered} months of average outflow ({Money(c.AverageMonthlyOutflow)} a month over the last 6 months)."),
                Para($"In {MonthName(last.Month)}, cash moved by {Money(last.Closing - last.Opening)}: {Money(last.Collections)} collected from customers, {Money(last.VendorPayments)} paid to vendors and subcontractors, {Money(last.PayrollAndDirectCosts)} in field payroll and direct costs, {Money(last.Overhead)} overhead" + (last.OwnerDistributions > 0 ? $" and {Money(last.OwnerDistributions)} in owner distributions." : ".")),
                Table(new[] { "Month", "Collected", "Paid out", "Distributions", "Month-end cash" },
                    c.Months.Select(m => new[] { MonthName(m.Month), Money(m.Collections), Money(m.VendorPayments + m.PayrollAndDirectCosts + m.Overhead), Money(m.OwnerDistributions), Money(m.Closing) }).ToArray()),
            };
        }

        private IEnumerable<AgentBlock> Expenses()
        {
            var period = _period ?? "ytd";
            var compare = _compareTo ?? "prior-year";
            _period = period;
            _compareTo = compare;
            var e = Call("getOverheadExpenses", Args(("period", period), ("compareTo", compare)), () => _agent.Finance.Expenses(_u, period, compare));
            var blocks = new List<AgentBlock>();
            var lead = $"Overhead for {e.Period.Label} was {Money(e.Total)}";
            if (e.ComparisonTotal is { } prior) lead += $", {Direction(FinanceService.Growth(e.Total, prior) ?? 0)} {Math.Abs(FinanceService.Growth(e.Total, prior) ?? 0)}% on the {e.ComparisonPeriod!.Label.ToLowerInvariant()} ({Money(prior)})";
            blocks.Add(Para(lead + $". The largest lines were {JoinAnd(e.Lines.Take(3).Select(l => $"{l.Category.ToLowerInvariant()} ({Money(l.Amount)})"))}."));
            var rising = e.Lines.Where(l => l.ChangePct > 15 && l.Amount - (l.ComparisonAmount ?? 0) > 5000).OrderByDescending(l => l.Amount - (l.ComparisonAmount ?? 0)).Take(3).ToList();
            if (rising.Count > 0)
                blocks.Add(Para("Biggest increases: " + JoinAnd(rising.Select(l => $"{l.Category.ToLowerInvariant()} (up {l.ChangePct}%, {Money(l.Amount - (l.ComparisonAmount ?? 0))} more)")) + "."));
            blocks.Add(Table(new[] { "Category", e.Period.Label, e.ComparisonPeriod?.Label ?? "Comparison", "Change" },
                e.Lines.Select(l => new[] { l.Category, Money(l.Amount), l.ComparisonAmount is { } a ? Money(a) : "–", PctChange(l.ChangePct) }).ToArray()));
            return blocks;
        }

        private IEnumerable<AgentBlock> Aging(Customer? customer)
        {
            var a = Call("getReceivablesAging", Args(("customer", customer?.Name)), () => _agent.Finance.ReceivablesAging(_u, customer?.Name));
            var t = a.Totals;
            if (t.Total == 0) return new[] { Para(customer is null ? "There are no unpaid invoices in what you can see." : $"{customer.Name} has no unpaid invoices on projects you can see.") };
            var who = customer is null ? (_u.AllProjects ? "Customers owe" : "On your projects, customers owe") : $"{customer.Name} owes";
            return new[]
            {
                Para($"{who} {Money(t.Total)} as of {Date(a.AsOfDate)}: {Money(t.Current)} isn't due yet, {Money(t.Days1To30)} is 1–30 days late, {Money(t.Days31To60 + t.Days61To90)} is 31–90 days late and {Money(t.Over90)} is more than 90 days late."),
                Table(new[] { "Customer", "Not due", "1–30", "31–90", "90+", "Total" },
                    a.Customers.Take(8).Select(c => new[] { c.Customer, Money(c.Buckets.Current), Money(c.Buckets.Days1To30), Money(c.Buckets.Days31To60 + c.Buckets.Days61To90), Money(c.Buckets.Over90), Money(c.Buckets.Total) }).ToArray()),
                t.Over90 > 0 ? Para("Ask \"which invoices are overdue?\" to see the late ones, including any disputes.") : Para("Nothing is more than 90 days late."),
            };
        }

        private IEnumerable<AgentBlock> Overdue(string text)
        {
            var min = Regex.Match(text, @"\b(?:over|more than|at least|older than|>)\s*(\d{1,3})\s*days\b") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 1;
            var o = Call("getOverdueInvoices", Args(("minDaysPastDue", min.ToString()), ("top", "10")), () => _agent.Finance.OverdueInvoices(_u, min, 10));
            if (o.Count == 0) return new[] { Para(min > 1 ? $"No invoices are more than {min} days past due." : "No invoices are past due right now.") };
            var blocks = new List<AgentBlock>
            {
                Para($"{o.Count} {Plural(o.Count, "invoice is", "invoices are")} {(min > 1 ? $"at least {min} days" : "")} past due, {Money(o.TotalAmount)} in total ({o.Scope.ToLowerInvariant()})."),
                Table(new[] { "Invoice", "Customer", "Project", "Days late", "Amount" },
                    o.Invoices.Select(i => new[] { i.Number, i.Customer, i.ProjectCode, i.DaysPastDue.ToString(), Money(i.Amount) }).ToArray()),
            };
            foreach (var i in o.Invoices.Where(i => i.Note is not null))
                blocks.Add(Para($"{i.Number} ({i.Customer}, {Money(i.Amount)}): {i.Note} It's {i.DaysPastDue} days past due; check lien deadlines with the controller."));
            return blocks;
        }

        private IEnumerable<AgentBlock> Bills(string text)
        {
            var days = Regex.Match(text, @"\b(?:next|within|coming)\s+(\d{1,3})\s*days\b") is { Success: true } m ? int.Parse(m.Groups[1].Value)
                     : text.Contains("this week") || text.Contains("next week") ? 7 : 30;
            var b = Call("getUpcomingBills", Args(("days", days.ToString())), () => _agent.Finance.UpcomingBills(_u, days));
            var byVendor = b.Bills.GroupBy(x => x.Vendor).Select(g => (vendor: g.Key, total: g.Sum(x => x.Amount))).OrderByDescending(x => x.total).Take(3).ToList();
            return new[]
            {
                Para($"{Money(b.DueInWindowTotal)} of vendor and subcontractor bills fall due in the next {days} days" + (b.OverdueTotal > 0 ? $", and {Money(b.OverdueTotal)} is already past due." : ". Nothing is past due.")),
                byVendor.Count > 0 ? Para("Largest by vendor: " + JoinAnd(byVendor.Select(v => $"{v.vendor} ({Money(v.total)})")) + ".") : Para("No bills fall due in that window."),
                Table(new[] { "Bill", "Vendor", "Project", "Due", "Amount" },
                    b.Bills.Take(10).Select(x => new[] { x.Number, x.Vendor, x.ProjectCode, x.DaysUntilDue < 0 ? $"{-x.DaysUntilDue} days late" : Date(x.DueDate), Money(x.Amount) }).ToArray()),
            };
        }

        private IEnumerable<AgentBlock> Customers(string text)
        {
            var period = _period ?? "last-12-months";
            _period = period;
            var r = Call("getCustomerSummary", Args(("period", period), ("top", "10")), () => _agent.Finance.Customers(_u, period, 10));
            var slow = text.Contains("slow") || text.Contains("late") || text.Contains("pay");
            if (slow)
            {
                var all = Call("getCustomerSummary", Args(("period", period), ("top", "50")), () => _agent.Finance.Customers(_u, period, 50));
                var late = all.Customers.Where(c => c.AvgDaysLateRecent > 10).OrderByDescending(c => c.AvgDaysLateRecent).ToList();
                return new[]
                {
                    Para(late.Count == 0 ? "No customer is paying more than 10 days late on average over the last 6 months."
                        : $"{late.Count} {Plural(late.Count, "customer pays", "customers pay")} more than 10 days late on average (last 6 months):"),
                    Table(new[] { "Customer", "Terms", "Days late (6 mo)", "Days late (before)", "Open balance" },
                        late.Select(c => new[] { c.Name, $"Net {c.PaymentTermsDays}", Num(c.AvgDaysLateRecent), Num(c.AvgDaysLateBefore), Money(c.OpenReceivables) }).ToArray()),
                };
            }
            var total = r.Customers.Sum(c => c.Revenue);
            var top = r.Customers.FirstOrDefault();
            return new[]
            {
                Para(top is null ? "No customer revenue in that period." : $"Your largest customer for {r.Period.Label.ToLowerInvariant()} was {top.Name} with {Money(top.Revenue)}. The top {r.Customers.Length} together billed {Money(total)}."),
                Table(new[] { "Customer", "Sector", "Revenue", "Open balance", "Avg days to pay" },
                    r.Customers.Select(c => new[] { c.Name, c.Sector, Money(c.Revenue), Money(c.OpenReceivables), Num(c.AvgDaysToPay) }).ToArray()),
            };
        }

        private IEnumerable<AgentBlock> CustomerDetail(Customer customer)
        {
            var blocks = new List<AgentBlock>();
            if (_u.Has(Permissions.Financials))
            {
                var period = _period ?? "last-12-months";
                _period = period;
                var r = Call("getCustomerSummary", Args(("period", period), ("top", "50")), () => _agent.Finance.Customers(_u, period, 50));
                var c = r.Customers.FirstOrDefault(x => x.Name == customer.Name);
                blocks.Add(Para(c is null
                    ? $"{customer.Name} had no revenue in {r.Period.Label.ToLowerInvariant()}."
                    : $"{customer.Name} ({customer.Sector}) billed {Money(c.Revenue)} in {r.Period.Label.ToLowerInvariant()}. They're on net {c.PaymentTermsDays} terms and take {Num(c.AvgDaysToPay)} days to pay on average. " +
                      (c.AvgDaysLateRecent is { } now ? $"Over the last 6 months they paid {Num(now)} days after the due date on average" + (c.AvgDaysLateBefore is { } before ? $", against {Num(before)} days before." : ".") : "")));
            }
            if (_u.Has(Permissions.Receivables)) blocks.AddRange(Aging(customer));
            if (_u.Has(Permissions.Projects))
            {
                var p = Call("listProjects", Args(("status", "all"), ("search", customer.Name)), () => _agent.Finance.Projects(_u, "all", customer.Name));
                if (p.Count > 0)
                    blocks.Add(Para($"Projects for {customer.Name} that you can see: " + JoinAnd(p.Projects.Take(6).Select(x => $"{x.Code} {x.Name} ({StatusName(x.Status)}, {Money(x.ContractValue)})")) + "."));
            }
            if (blocks.Count == 0) throw AccessDeniedException.For(_u, Permissions.Financials);
            return blocks;
        }

        private IEnumerable<AgentBlock> Projects(string text)
        {
            var status = text.Contains("complet") || text.Contains("finished") || text.Contains("closed") ? "completed"
                       : text.Contains("upcoming") || text.Contains("not started") || text.Contains("signed") ? "upcoming"
                       : text.Contains("on hold") || text.Contains("paused") ? "onhold"
                       : text.Contains("all projects") || text.Contains("every project") ? "all" : "active";
            var over = Regex.IsMatch(text, @"over ?budget|overrun|losing money|behind|trouble|at risk|below (planned )?margin");
            var p = Call("listProjects", Args(("status", status)), () => _agent.Finance.Projects(_u, status, null));
            var rows = p.Projects.AsEnumerable();
            if (over)
            {
                if (!p.CostsVisible) throw AccessDeniedException.For(_u, Permissions.ProjectCosts);
                var flagged = p.Projects.Where(x => x.Flags.Any(f => f.Contains("budget"))).OrderByDescending(x => x.CostVariancePct).ToList();
                if (flagged.Count == 0) return new[] { Para($"None of the {status} projects you can see is more than 5% over budget.") };
                return new AgentBlock[]
                {
                    Para($"{flagged.Count} {Plural(flagged.Count, "project is", "projects are")} more than 5% over the budget earned so far:"),
                    Table(new[] { "Project", "PM", "Complete", "Over by", "Margin (projected / planned)" },
                        flagged.Select(x => new[] { $"{x.Code} {x.Name}", x.ProjectManager, Pct(x.PercentComplete, 0), $"{Money(x.CostVariance ?? 0)} ({x.CostVariancePct}%)", $"{Pct(x.ProjectedMarginPct)} / {Pct(x.PlannedMarginPct)}" }).ToArray()),
                    Para("Ask about one of them by code for the cost breakdown, e.g. \"tell me about " + flagged[0].Code + "\"."),
                };
            }
            var label = status switch { "completed" => "completed", "upcoming" => "signed but not started", "onhold" => "on hold", "all" => "", _ => "active" };
            var blocks = new List<AgentBlock>
            {
                Para($"You can see {p.Count} {label} {Plural(p.Count, "project", "projects")}".Replace("  ", " ") + $" ({p.Scope.ToLowerInvariant()}), worth {Money(p.TotalContractValue)} with {Money(p.TotalBacklog)} still to bill."),
            };
            var cols = p.CostsVisible ? new[] { "Code", "Project", "PM", "Status", "Contract", "Complete", "Margin (proj. / plan)" } : new[] { "Code", "Project", "PM", "Status", "Contract", "Complete" };
            blocks.Add(Table(cols, rows.Take(15).Select(x =>
            {
                var r = new List<string> { x.Code, x.Name, x.ProjectManager, StatusName(x.Status), Money(x.ContractValue), Pct(x.PercentComplete, 0) };
                if (p.CostsVisible) r.Add(x.ProjectedMarginPct is null ? $"– / {Pct(x.PlannedMarginPct)}" : $"{Pct(x.ProjectedMarginPct)} / {Pct(x.PlannedMarginPct)}");
                return r.ToArray();
            }).ToArray()));
            if (p.Count > 15) blocks.Add(Para($"Showing 15 of {p.Count}."));
            if (!p.CostsVisible) blocks.Add(Para("Job costs and margins aren't included for your role."));
            else if (p.Projects.Any(x => x.Flags.Contains("Over budget"))) blocks.Add(Para("Some of these are over budget; ask \"which projects are over budget?\""));
            return blocks;
        }

        private IEnumerable<AgentBlock> ProjectDetail(Project project)
        {
            var d = Call("getProjectDetail", Args(("code", project.Code)), () => _agent.Finance.ProjectDetail(_u, project.Code));
            var p = d.Project;
            var blocks = new List<AgentBlock>
            {
                Para($"{p.Code} {p.Name} for {p.Customer} is {StatusName(p.Status).ToLowerInvariant()} (PM: {p.ProjectManager}). " +
                     $"Contract {Money(p.ContractValue)}, {Money(p.BilledToDate)} billed so far ({Pct(p.PercentComplete, 0)}), {Money(p.Backlog)} left to bill. " +
                     $"Started {Date(p.StartDate)}, planned to finish {Date(p.PlannedEndDate)}" + (p.ActualEndDate is { } end ? $", finished {Date(end)}." : ".")),
            };
            if (p.CostToDate is { } cost)
            {
                var margin = p.Status == "Completed"
                    ? $"It finished at a {Pct(p.ProjectedMarginPct)} margin against {Pct(p.PlannedMarginPct)} planned."
                    : p.ProjectedMarginPct is { } pm ? $"At the current cost rate it will finish at a {Pct(pm)} margin against {Pct(p.PlannedMarginPct)} planned." : $"Planned margin is {Pct(p.PlannedMarginPct)}.";
                var variance = p.CostVariance is { } v ? (v > 0 ? $" Costs are {Money(v)} ({p.CostVariancePct}%) over the budget earned so far." : $" Costs are {Money(-v)} under the budget earned so far.") : "";
                blocks.Add(Para($"Cost to date is {Money(cost)} against a budget of {Money(p.BudgetCost ?? 0)}.{variance} {margin}"));
                if (d.CostByCategory is { Length: > 0 } cats)
                    blocks.Add(Table(new[] { "Cost category", "To date", "Share" }, cats.Select(c => new[] { c.Category, Money(c.Amount), Pct(c.SharePct) }).ToArray()));
            }
            else blocks.Add(Para("Job costs and margins aren't included for your role."));
            if (d.OpenReceivables is { } open)
            {
                var late = d.RecentInvoices?.Where(i => i.DaysPastDue > 0).ToList() ?? new();
                blocks.Add(Para($"Unpaid invoices on this project: {Money(open)}." + (late.Count > 0 ? " Past due: " + JoinAnd(late.Select(i => $"{i.Number} {Money(i.Amount)} ({i.DaysPastDue} days" + (i.Note is null ? ")" : $"; {i.Note.TrimEnd('.')})"))) + "." : "")));
            }
            if (p.Flags.Length > 0) blocks.Add(Para("Flags: " + string.Join(", ", p.Flags) + "."));
            return blocks;
        }

        private IEnumerable<AgentBlock> JobCosts(Project? project)
        {
            var period = _period ?? (project is null ? "last-12-months" : "all");
            _period = period;
            var j = Call("getJobCostBreakdown", Args(("period", period), ("project", project?.Code)), () => _agent.Finance.JobCosts(_u, period, project?.Code));
            var prior = j.PriorYear?.ToDictionary(c => c.Category, c => c.SharePct);
            var subject = project is null ? $"Job cost for {j.Period.Label.ToLowerInvariant()} ({j.Scope.ToLowerInvariant()})" : $"Job cost on {project.Code} {project.Name} ({j.Period.Label.ToLowerInvariant()})";
            var blocks = new List<AgentBlock> { Para($"{subject} was {Money(j.Total)}. Biggest categories: {JoinAnd(j.Categories.Take(3).Select(c => $"{c.Category.ToLowerInvariant()} {Money(c.Amount)} ({Pct(c.SharePct)})"))}.") };
            if (prior is not null && j.Categories.FirstOrDefault(c => c.Category == CostCategories.Materials) is { } mat && prior.GetValueOrDefault(CostCategories.Materials) is { } before)
                blocks.Add(Para($"Materials were {Pct(mat.SharePct)} of job cost, compared with {Pct(before)} in the same period a year earlier."));
            blocks.Add(Table(new[] { "Category", "Amount", "Share", "Share a year earlier" },
                j.Categories.Select(c => new[] { c.Category, Money(c.Amount), Pct(c.SharePct), prior is null ? "–" : Pct(prior.GetValueOrDefault(c.Category)) }).ToArray()));
            return blocks;
        }

        private IEnumerable<AgentBlock> Pipeline(string text)
        {
            var stage = new[] { "Lead", "Qualified", "Proposal", "Negotiation" }.FirstOrDefault(s => text.Contains(s.ToLowerInvariant()));
            var owner = D.UserNames.Values.FirstOrDefault(n => text.Contains(n.Split(' ')[0].ToLowerInvariant()))?.Split(' ')[0];
            var p = Call("getPipeline", Args(("stage", stage), ("owner", owner)), () => _agent.Finance.Pipeline(_u, stage, owner));
            var who = owner is null ? "" : $" for {owner}";
            var blocks = new List<AgentBlock>
            {
                Para($"There are {p.OpenCount} open {Plural(p.OpenCount, "deal", "deals")}{who}{(stage is null ? "" : $" in {stage}")} worth {Money(p.OpenValue)}, or {Money(p.WeightedValue)} weighted by probability."),
            };
            if (text.Contains("win") || text.Contains("lost") || text.Contains("close rate") || stage is null)
                blocks.Insert(text.Contains("win") || text.Contains("close rate") ? 0 : 1, Para($"Over the last 12 months the win rate was {Pct(p.Last12Months.WinRatePct)} ({p.Last12Months.Won} won for {Money(p.Last12Months.WonValue)}, {p.Last12Months.Lost} lost), compared with {Pct(p.Prior12Months.WinRatePct)} the year before." +
                    (p.Last12Months.TopLossReasons.Length > 0 ? $" Top loss reasons: {JoinAnd(p.Last12Months.TopLossReasons)}." : "")));
            if (stage is null) blocks.Add(Table(new[] { "Stage", "Deals", "Value", "Weighted" }, p.Stages.Select(s => new[] { s.Stage, s.Count.ToString(), Money(s.Value), Money(s.WeightedValue) }).ToArray()));
            var stale = p.Opportunities.Where(o => o.PastExpectedClose).ToList();
            if (stale.Count > 0) blocks.Add(Para($"{stale.Count} {Plural(stale.Count, "deal is", "deals are")} past the expected close date: " + JoinAnd(stale.Select(o => $"{o.Name} ({o.Stage}, {Money(o.EstimatedValue)})")) + ". Worth updating the dates or closing them out."));
            blocks.Add(Table(new[] { "Opportunity", "Customer", "Owner", "Stage", "Value", "Expected close" },
                p.Opportunities.Take(8).Select(o => new[] { o.Name, o.Customer, o.Owner, $"{o.Stage} ({o.Probability}%)", Money(o.EstimatedValue), Date(o.ExpectedCloseDate) }).ToArray()));
            return blocks;
        }

        private AgentReply Unknown(string message)
        {
            _intent = null;
            return Finish(new[]
            {
                Para("I'm not sure what you're asking. I'm a demo agent that understands questions about the company's results, cash, receivables, payables, projects and pipeline. Try one of these:"),
                List(_agent.Capabilities(_u).Take(6)),
            }, null);
        }
    }

    internal IServiceProvider Services => _services;

    // ---------- suggestions ----------

    private string[] Capabilities(UserContext u)
    {
        var list = new List<string>();
        if (u.Has(Permissions.Financials)) list.AddRange(new[] { "\"How did we do this year compared with last year?\"", "\"What was gross margin in Q3 2025?\"", "\"How much cash do we have?\"", "\"Which overhead costs went up?\"", "\"Who are our top customers?\"" });
        if (u.Has(Permissions.Receivables)) list.AddRange(new[] { "\"Who owes us money?\"", "\"Which invoices are more than 60 days overdue?\"" });
        if (u.Has(Permissions.Payables)) list.Add("\"What bills are due in the next 14 days?\"");
        if (u.Has(Permissions.ProjectCosts)) list.AddRange(new[] { "\"Which projects are over budget?\"", "\"What's the job cost breakdown this year?\"" });
        if (u.Has(Permissions.Projects)) list.Add("\"List my active projects\"");
        if (u.Has(Permissions.Pipeline)) list.AddRange(new[] { "\"What's in the pipeline?\"", "\"What's our win rate?\"" });
        list.AddRange(new[] { "\"Give me my weekly update\"", "\"Anything I should worry about?\"", "\"What can I see?\"" });
        return list.ToArray();
    }

    private string[] Starters(UserContext u)
    {
        var list = new List<string> { "Give me my weekly update", "Anything I should worry about?" };
        if (u.Has(Permissions.Financials)) list.AddRange(new[] { "How are we doing this year vs last year?", "How much cash do we have?" });
        if (u.Has(Permissions.ProjectCosts)) list.Add("Which projects are over budget?");
        else if (u.Has(Permissions.Projects)) list.Add("List active projects");
        if (u.Has(Permissions.Receivables)) list.Add("Who owes us money?");
        if (u.Has(Permissions.Pipeline)) list.Add("What's in the pipeline?");
        return list.Take(6).ToArray();
    }

    private string[] SuggestionsFor(UserContext u, string? intent)
    {
        string[] s = intent switch
        {
            "summary" => new[] { "Show it month by month", "What about last year?", "Break down overhead" },
            "trend" => new[] { "Show results by year", "What was the best month for margin?", "How much cash do we have?" },
            "byyear" => new[] { "How are we doing this year vs last year?", "Show the last 12 months by month" },
            "cash" => new[] { "What bills are due in the next 14 days?", "Who owes us money?" },
            "expenses" => new[] { "Compare overhead with last year", "Anything unusual in overhead?" },
            "aging" or "customer" => new[] { "Which invoices are more than 90 days overdue?", "Which customers pay slowly?" },
            "overdue" => new[] { "Who owes us money?", "Which customers pay slowly?" },
            "bills" => new[] { "How much cash do we have?", "What's due next week?" },
            "projects" => new[] { "Which projects are over budget?", "Show upcoming projects", "What's the job cost breakdown?" },
            "project" => new[] { "Which projects are over budget?", "List my active projects" },
            "jobcosts" => new[] { "Which projects are over budget?", "What about last year?" },
            "pipeline" => new[] { "What's in negotiation?", "What's our win rate?" },
            "insights" or "metrics" or "digest" => new[] { "Which projects are over budget?", "Who owes us money?", "How much cash do we have?" },
            _ => Starters(u),
        };
        return s.Where(x => Allowed(u, x)).Take(4).ToArray();
    }

    private static bool Allowed(UserContext u, string suggestion)
    {
        var t = suggestion.ToLowerInvariant();
        if ((t.Contains("cash") || t.Contains("overhead") || t.Contains("last year") || t.Contains("month") || t.Contains("by year") || t.Contains("slowly")) && !u.Has(Permissions.Financials)) return false;
        if ((t.Contains("owes") || t.Contains("overdue")) && !u.Has(Permissions.Receivables)) return false;
        if ((t.Contains("bills") || t.Contains("due next week")) && !u.Has(Permissions.Payables)) return false;
        if ((t.Contains("budget") || t.Contains("job cost")) && !u.Has(Permissions.ProjectCosts)) return false;
        if ((t.Contains("pipeline") || t.Contains("negotiation") || t.Contains("win rate")) && !u.Has(Permissions.Pipeline)) return false;
        if (t.Contains("project") && !u.Has(Permissions.Projects)) return false;
        return true;
    }

    // ---------- wording helpers ----------

    private static AgentBlock Para(string text) => new("text", Text: text);
    private static AgentBlock Heading(string text) => new("heading", Text: text);
    private static AgentBlock List(IEnumerable<string> items) => new("list", Items: items.ToArray());
    private static AgentBlock Table(string[] columns, string[][] rows) => new("table", Columns: columns, Rows: rows);

    private static string Money(decimal v) => FinanceService.Money(v);
    private static string Pct(decimal? v, int digits = 1) => v is null ? "–" : Math.Round(v.Value, digits).ToString("0." + new string('0', digits), CultureInfo.InvariantCulture).TrimEnd('.') + "%";
    private static string Num(decimal? v) => v is null ? "–" : Math.Round(v.Value).ToString(CultureInfo.InvariantCulture);
    private static string Signed(decimal v) => (v >= 0 ? "+" : "") + v.ToString(CultureInfo.InvariantCulture);
    private static string PctChange(decimal? v) => v is null ? "–" : Signed(v.Value) + "%";
    private static string Direction(decimal v) => v >= 0 ? "up" : "down";
    private static string Plural(int n, string one, string many) => n == 1 ? one : many;
    private static string Date(DateOnly d) => d.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
    private static string MonthName(string key) => DateOnly.ParseExact(key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMM yyyy", CultureInfo.InvariantCulture);
    private static string RoleName(string role) => role == Roles.ProjectManager ? "project manager" : role.ToLowerInvariant() == "admin" ? "administrator" : role.ToLowerInvariant() == "finance" ? "finance user" : role.ToLowerInvariant() + " user";
    private static string Article(string word) => ("aeiou".Contains(word[0]) ? "an " : "a ") + word;
    private static string StatusName(string s) => s switch { "OnHold" => "On hold", "Active" => "In progress", "Upcoming" => "Signed, not started", _ => s };
    private static string SeverityWord(string s) => s switch { "high" => "High", "medium" => "Medium", _ => "Low" };

    private static string JoinAnd(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count switch { 0 => "", 1 => list[0], 2 => $"{list[0]} and {list[1]}", _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1] };
    }
}
