using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace FinanceAgent.Tests;

public class AgentTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;
    public AgentTests(AppFixture app) => _app = app;

    private async Task<JsonElement> Ask(string email, string message, JsonElement? context = null)
    {
        var res = await _app.As(email).PostAsJsonAsync("/api/agent/chat", new { message, context });
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string[] Tools(JsonElement reply) => reply.GetProperty("toolCalls").EnumerateArray().Select(t => t.GetProperty("tool").GetString()!).ToArray();
    private static string Text(JsonElement reply) => string.Join(" ", reply.GetProperty("blocks").EnumerateArray().Select(b => b.TryGetProperty("text", out var t) ? t.GetString() : ""));

    [Theory]
    [InlineData("How much cash do we have?", "getCashPosition")]
    [InlineData("Which projects are over budget?", "listProjects")]
    [InlineData("What was gross margin in Q3 2025?", "getFinancialSummary")]
    [InlineData("Who owes us money?", "getReceivablesAging")]
    [InlineData("Which invoices are more than 90 days overdue?", "getOverdueInvoices")]
    [InlineData("What bills are due in the next 14 days?", "getUpcomingBills")]
    [InlineData("What's in the pipeline?", "getPipeline")]
    [InlineData("Anything I should worry about?", "getInsights")]
    [InlineData("Give me my weekly update", "getWeeklyDigest")]
    [InlineData("tell me about the Tidewater lab", "getProjectDetail")]
    [InlineData("Show results by year", "getResultsByYear")]
    public async Task Picks_the_right_tool(string question, string tool)
    {
        Assert.Contains(tool, Tools(await Ask("alex.moreno@bramblewood.example", question)));
    }

    [Fact]
    public async Task Follow_ups_reuse_the_last_question()
    {
        var first = await Ask("alex.moreno@bramblewood.example", "What was revenue this year?");
        var second = await Ask("alex.moreno@bramblewood.example", "what about 2025?", first.GetProperty("context"));
        var call = second.GetProperty("toolCalls")[0];
        Assert.Equal("getFinancialSummary", call.GetProperty("tool").GetString());
        Assert.Equal("2025", call.GetProperty("args").GetProperty("period").GetString());
    }

    [Fact]
    public async Task The_agent_cannot_get_around_access_levels()
    {
        var cash = await Ask("grace.lindqvist@bramblewood.example", "How much cash do we have?");
        Assert.Equal("denied", cash.GetProperty("toolCalls")[0].GetProperty("status").GetString());
        Assert.DoesNotContain("$", Text(cash));

        // Another PM's project is "not found", not revealed.
        var other = await Ask("grace.lindqvist@bramblewood.example", "tell me about P26-020");
        Assert.Contains("couldn't find", Text(other));

        var margin = await Ask("jordan.ellis@bramblewood.example", "what's our gross margin?");
        Assert.Contains("doesn't have access", Text(margin));
    }

    [Fact]
    public async Task Off_topic_questions_get_a_helpful_answer()
    {
        var reply = await Ask("alex.moreno@bramblewood.example", "what's the weather like?");
        Assert.Empty(Tools(reply));
        Assert.Contains("not sure", Text(reply));
    }
}
