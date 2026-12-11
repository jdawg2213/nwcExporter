using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FinanceAgent.Api.Api;
using FinanceAgent.Api.Data;
using FinanceAgent.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FinanceAgent.Tests;

/// <summary>Starts the real app once, in demo sign-in mode, on a fresh sample database with a fixed as-of date.</summary>
public sealed class AppFixture : IDisposable
{
    public readonly string DbPath = Path.Combine(Path.GetTempPath(), $"financeagent-test-{Guid.NewGuid():N}.db");
    public WebApplicationFactory<Program> Factory { get; }

    public AppFixture()
    {
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Path"] = DbPath,
                ["Auth:Mode"] = "Demo",
                ["SampleData:AsOfDate"] = "2026-11-30",
            }));
        });
        Factory.CreateClient().Dispose(); // build the database now
    }

    public HttpClient As(string email)
    {
        var c = Factory.CreateClient();
        c.DefaultRequestHeaders.Add("X-Demo-User", email);
        return c;
    }

    public void Dispose()
    {
        Factory.Dispose();
        try { File.Delete(DbPath); } catch (IOException) { }
    }
}

public class AppTests : IClassFixture<AppFixture>
{
    private const string Admin = "dana.whitfield@bramblewood.example";
    private const string Finance = "alex.moreno@bramblewood.example";
    private const string Pm = "grace.lindqvist@bramblewood.example";
    private const string Sales = "jordan.ellis@bramblewood.example";

    private readonly AppFixture _app;
    public AppTests(AppFixture app) => _app = app;

    private async Task<JsonElement> Get(string email, string url)
    {
        var res = await _app.As(email).GetAsync(url);
        Assert.True(res.IsSuccessStatusCode, $"{url} as {email}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Requests_without_a_user_are_refused()
    {
        var res = await _app.Factory.CreateClient().GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        var unknown = await _app.As("nobody@example.com").GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Forbidden, unknown.StatusCode);
    }

    [Fact]
    public async Task Every_agent_tool_answers_for_an_admin()
    {
        foreach (var tool in ToolCatalog.All)
        {
            var query = string.Join("&", tool.Params.Where(p => p.Required).Select(p => $"{p.Name}=P26-005"));
            await Get(Admin, tool.Path + (query == "" ? "" : "?" + query));
        }
    }

    [Theory]
    [InlineData(Pm, "/api/financials/summary")]
    [InlineData(Pm, "/api/cash")]
    [InlineData(Pm, "/api/payables/upcoming")]
    [InlineData(Pm, "/api/pipeline")]
    [InlineData(Sales, "/api/financials/summary")]
    [InlineData(Sales, "/api/receivables/aging")]
    [InlineData(Sales, "/api/projects/job-costs")]
    [InlineData(Finance, "/api/admin/users")]
    public async Task Roles_are_refused_data_outside_their_access(string email, string url)
    {
        var res = await _app.As(email).GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("doesn't have access", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Project_managers_only_see_their_own_projects_and_invoices()
    {
        var projects = await Get(Pm, "/api/projects?status=all");
        var pms = projects.GetProperty("projects").EnumerateArray().Select(p => p.GetProperty("projectManager").GetString()).Distinct().ToList();
        Assert.Equal(new[] { "Grace Lindqvist" }, pms);

        var all = await Get(Finance, "/api/projects?status=all");
        Assert.True(all.GetProperty("count").GetInt32() > projects.GetProperty("count").GetInt32());

        // Someone else's project looks the same as one that doesn't exist.
        var other = all.GetProperty("projects").EnumerateArray().First(p => p.GetProperty("projectManager").GetString() != "Grace Lindqvist").GetProperty("code").GetString();
        var res = await _app.As(Pm).GetAsync($"/api/projects/detail?code={other}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);

        var pmAging = (await Get(Pm, "/api/receivables/aging")).GetProperty("totals").GetProperty("total").GetDecimal();
        var allAging = (await Get(Finance, "/api/receivables/aging")).GetProperty("totals").GetProperty("total").GetDecimal();
        Assert.True(pmAging < allAging);
    }

    [Fact]
    public async Task Sales_sees_projects_without_costs()
    {
        var projects = await Get(Sales, "/api/projects");
        Assert.False(projects.GetProperty("costsVisible").GetBoolean());
        foreach (var p in projects.GetProperty("projects").EnumerateArray())
        {
            Assert.False(p.TryGetProperty("costToDate", out _));
            Assert.False(p.TryGetProperty("projectedMarginPct", out _));
        }
        var insights = await Get(Sales, "/api/insights");
        Assert.All(insights.GetProperty("insights").EnumerateArray(), i => Assert.Equal("Pipeline", i.GetProperty("area").GetString()));
    }

    [Fact]
    public async Task Yearly_results_add_up_to_the_ledger()
    {
        using var scope = _app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var invoices = db.Invoices.ToList();
        var costs = db.JobCosts.ToList();
        var company = db.Company.Single();

        var years = (await Get(Finance, "/api/financials/by-year")).GetProperty("years").EnumerateArray().ToList();
        foreach (var y in years)
        {
            var year = y.GetProperty("year").GetInt32();
            var revenue = invoices.Where(i => i.IssueDate.Year == year && i.IssueDate >= company.DataStartDate && i.IssueDate <= company.AsOfDate).Sum(i => i.Amount);
            var cost = costs.Where(c => c.Month.Year == year && c.Month >= company.DataStartDate && c.Month <= company.AsOfDate).Sum(c => c.Amount);
            Assert.Equal(Math.Round(revenue), y.GetProperty("results").GetProperty("revenue").GetDecimal());
            Assert.Equal(Math.Round(cost), y.GetProperty("results").GetProperty("costOfRevenue").GetDecimal());
        }
        Assert.Equal(4, years.Count); // Dec 2023 through Nov 2026
    }

    [Fact]
    public async Task Planted_problems_are_found()
    {
        var titles = (await Get(Finance, "/api/insights")).GetProperty("insights").EnumerateArray().Select(i => i.GetProperty("title").GetString()!).ToList();
        Assert.Contains(titles, t => t.Contains("Tidewater") && t.Contains("over budget"));
        Assert.Contains(titles, t => t.Contains("Summit Ridge Properties is paying more slowly"));
        Assert.Contains(titles, t => t.Contains("Bluewater"));
    }

    [Fact]
    public async Task Digest_is_trimmed_to_the_role()
    {
        var pm = await Get(Pm, "/api/digest");
        var sections = pm.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("title").GetString()).ToList();
        Assert.DoesNotContain("Cash", sections);
        Assert.DoesNotContain("Pipeline", sections);
        Assert.Contains("Your projects", sections);

        var fin = await Get(Finance, "/api/digest");
        Assert.Contains("Cash", fin.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task Saved_dashboards_cannot_include_widgets_the_role_cannot_see()
    {
        var client = _app.As(Sales);
        var created = await client.PostAsJsonAsync("/api/dashboards", new { name = "Sneaky", layout = new[] { new { widget = "cash-trend", size = "full" }, new { widget = "pipeline", size = "half" } } });
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var widgets = body.GetProperty("layout").EnumerateArray().Select(l => l.GetProperty("widget").GetString()).ToList();
        Assert.Equal(new[] { "pipeline" }, widgets);
    }

    [Fact]
    public async Task Bad_periods_get_a_clear_message()
    {
        var res = await _app.As(Finance).GetAsync("/api/financials/summary?period=someday");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("ytd", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("2025-Q3", "2025-07-01", "2025-09-30")]
    [InlineData("last-quarter", "2026-07-01", "2026-09-30")]
    [InlineData("ytd", "2026-01-01", "2026-11-30")]
    [InlineData("2025-02", "2025-02-01", "2025-02-28")]
    [InlineData("last-12-months", "2025-12-01", "2026-11-30")]
    [InlineData("2023", "2023-12-01", "2023-12-31")]
    public void Periods_parse(string text, string start, string end)
    {
        var p = Periods.Parse(text, new DateOnly(2026, 11, 30), new DateOnly(2023, 12, 1));
        Assert.Equal(DateOnly.Parse(start), p.Start);
        Assert.Equal(DateOnly.Parse(end), p.End);
    }

    [Fact]
    public async Task Connector_file_lists_every_tool()
    {
        var doc = await _app.Factory.CreateClient().GetFromJsonAsync<JsonElement>("/connector/swagger.json");
        Assert.Equal("2.0", doc.GetProperty("swagger").GetString());
        var ops = doc.GetProperty("paths").EnumerateObject().Select(p => p.Value.GetProperty("get").GetProperty("operationId").GetString()).ToList();
        Assert.Equal(ToolCatalog.All.Select(t => t.OperationId), ops);
    }
}
