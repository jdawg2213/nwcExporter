using System.Text.Json;
using System.Text.Json.Serialization;
using FinanceAgent.Api.Api;
using FinanceAgent.Api.Data;
using FinanceAgent.Api.Security;
using FinanceAgent.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;

// Command-line tasks (run them from the project folder):
//   dotnet run -- --reseed                      rebuild the sample database
//   dotnet run -- --export-csv <folder>         write every sample table to CSV
//   dotnet run -- --export-connector <folder>   write the Copilot Studio connector files (needs --host)
var command = args.FirstOrDefault(a => a is "--reseed" or "--export-csv" or "--export-connector");

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var authMode = config["Auth:Mode"] ?? AuthModes.EntraId;

var dbPath = config["Database:Path"] ?? "financeagent.db";
if (!Path.IsPathRooted(dbPath)) dbPath = Path.Combine(builder.Environment.ContentRootPath, dbPath);
builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));

builder.Services.AddSingleton<FinanceDataStore>();
builder.Services.AddSingleton<FinanceService>();
builder.Services.AddSingleton<InsightService>();
builder.Services.AddSingleton<DigestService>();
builder.Services.AddSingleton<FinanceAgent.Api.Agent.DemoAgent>();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    // Null fields are left out, so the connector never sees a null where its schema says number.
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

if (authMode == AuthModes.EntraId)
{
    var tenant = config["Auth:EntraId:TenantId"];
    var clientId = config["Auth:EntraId:ClientId"];
    if (command is null && (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(clientId)))
        throw new InvalidOperationException(
            "Auth:Mode is EntraId but Auth:EntraId:TenantId or Auth:EntraId:ClientId is missing. " +
            "Fill them in (see README), or set Auth:Mode to Demo to try the app with sample data.");

    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
    {
        o.Authority = $"https://login.microsoftonline.com/{tenant}/v2.0";
        o.TokenValidationParameters.ValidAudiences = new[] { clientId, $"api://{clientId}", config["Auth:EntraId:Audience"] }.Where(a => !string.IsNullOrEmpty(a));
        // Copilot Studio connectors can get v1 tokens; the web app gets v2. Accept both issuers for this tenant.
        o.TokenValidationParameters.ValidIssuers = new[] { $"https://login.microsoftonline.com/{tenant}/v2.0", $"https://sts.windows.net/{tenant}/" };
    });
    builder.Services.AddAuthorization();
}

var app = builder.Build();

// ---------- database ----------
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (command == "--reseed") db.Database.EnsureDeleted();
    db.Database.EnsureCreated();
    if (!db.Company.Any())
    {
        var asOf = config["SampleData:AsOfDate"] is { Length: > 0 } fixedDate
            ? DateOnly.Parse(fixedDate)
            : SampleDataGenerator.DefaultAsOf(DateOnly.FromDateTime(DateTime.Today));
        new SampleDataGenerator(asOf).Populate(db);
        app.Logger.LogInformation("Created the sample database at {Path}, as of {AsOf}.", dbPath, asOf);
    }
    app.Services.GetRequiredService<FinanceDataStore>().Set(FinanceData.Load(db));

    if (command == "--reseed") { Console.WriteLine($"Rebuilt {dbPath}."); return; }
    if (command == "--export-csv")
    {
        var folder = args.SkipWhile(a => a != "--export-csv").Skip(1).FirstOrDefault() ?? "sample-data";
        CsvExporter.Export(db, folder);
        Console.WriteLine($"Wrote CSV files to {Path.GetFullPath(folder)}.");
        return;
    }
    if (command == "--export-connector")
    {
        var folder = args.SkipWhile(a => a != "--export-connector").Skip(1).FirstOrDefault() ?? "connector";
        var host = config["host"] ?? config["PublicHost"] ?? "YOUR-APP.azurewebsites.net";
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "finance-agent.swagger.json"), SwaggerGenerator.ToJson(SwaggerGenerator.Build(host, SwaggerGenerator.AuthKind.EntraId)));
        File.WriteAllText(Path.Combine(folder, "finance-agent.demo.swagger.json"), SwaggerGenerator.ToJson(SwaggerGenerator.Build(host, SwaggerGenerator.AuthKind.Demo)));
        Console.WriteLine($"Wrote connector files for {host} to {Path.GetFullPath(folder)}.");
        return;
    }
}

if (authMode == AuthModes.Demo)
    app.Logger.LogWarning("Running in Demo sign-in mode: anyone who can reach this app can pick any user. Use it with sample data only.");

// ---------- pipeline ----------
var embedOrigin = Uri.TryCreate(config["CopilotStudio:EmbedUrl"], UriKind.Absolute, out var embed) ? $"{embed.Scheme}://{embed.Host}" : "";
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["Referrer-Policy"] = "same-origin";
    h["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
        $"connect-src 'self' https://login.microsoftonline.com; frame-src {(embedOrigin == "" ? "" : embedOrigin + " ")}https://login.microsoftonline.com; frame-ancestors 'self'";
    await next();
});

// Turn known errors into clear JSON messages; the agent can relay them.
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (AccessDeniedException ex) { await Error(ctx, 403, ex.Message); }
    catch (PeriodException ex) { await Error(ctx, 400, ex.Message); }
    catch (KeyNotFoundException ex) { await Error(ctx, 404, ex.Message); }
});

app.UseDefaultFiles();
app.UseStaticFiles();
if (authMode == AuthModes.EntraId)
{
    app.UseAuthentication();
    app.UseAuthorization();
}
app.UseMiddleware<UserResolutionMiddleware>();
Endpoints.Map(app);

app.Run();

static Task Error(HttpContext ctx, int status, string message)
{
    ctx.Response.StatusCode = status;
    return ctx.Response.WriteAsJsonAsync(new { error = message });
}

public partial class Program { } // lets the tests start the app
