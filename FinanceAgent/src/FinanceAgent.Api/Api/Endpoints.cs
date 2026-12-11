using System.Text.Json;
using FinanceAgent.Api.Data;
using FinanceAgent.Api.Security;
using FinanceAgent.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace FinanceAgent.Api.Api;

public static class Endpoints
{
    private static readonly JsonSerializerOptions LayoutJson = new(JsonSerializerDefaults.Web);

    public sealed record DashboardDto(int Id, string Name, int SortOrder, LayoutItem[] Layout);
    public sealed record DashboardInput(string? Name, LayoutItem[]? Layout);
    public sealed record UserDto(int Id, string Name, string Email, string Role, string Title, bool Active);
    public sealed record UserInput(string? Name, string? Email, string? Role, string? Title, bool? Active);

    public static void Map(WebApplication app)
    {
        // Agent tools (also used by the dashboard).
        foreach (var tool in ToolCatalog.All)
        {
            var t = tool;
            app.MapGet(t.Path, (HttpContext ctx) => Results.Ok(t.Handler(ctx, ctx.AppUser(), ctx.RequestServices)))
               .WithName(t.OperationId);
        }

        app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));

        // Stand-in agent for demos on one computer (no AI, no internet). Copilot Studio replaces it in production.
        app.MapGet("/api/agent/welcome", (HttpContext ctx, FinanceAgent.Api.Agent.DemoAgent agent) => Results.Ok(agent.Welcome(ctx.AppUser())));
        app.MapPost("/api/agent/chat", (HttpContext ctx, FinanceAgent.Api.Agent.DemoAgent agent, FinanceAgent.Api.Agent.AgentRequest request) =>
            Results.Ok(agent.Ask(ctx.AppUser(), request)));

        app.MapGet("/api/config", (IConfiguration config, AppDbContext db) =>
        {
            var mode = config["Auth:Mode"] ?? AuthModes.EntraId;
            return Results.Ok(new
            {
                authMode = mode,
                entra = mode == AuthModes.EntraId ? new
                {
                    clientId = config["Auth:EntraId:ClientId"],
                    tenantId = config["Auth:EntraId:TenantId"],
                    scope = config["Auth:EntraId:Scope"] ?? $"api://{config["Auth:EntraId:ClientId"]}/access_as_user",
                } : null,
                copilotEmbedUrl = config["CopilotStudio:EmbedUrl"],
                copilotTeamsUrl = config["CopilotStudio:TeamsUrl"],
                // Only in demo mode, so the sign-in picker can list the sample people.
                demoUsers = mode == AuthModes.Demo
                    ? db.Users.AsNoTracking().Where(u => u.Active).OrderBy(u => u.Id).Select(u => new { u.Name, u.Email, u.Role, u.Title }).ToList()
                    : null,
            });
        });

        app.MapGet("/connector/swagger.json", (HttpContext ctx, IConfiguration config, string? auth) =>
        {
            var host = config["PublicHost"] ?? ctx.Request.Host.Value ?? "localhost";
            var kind = string.Equals(auth, "demo", StringComparison.OrdinalIgnoreCase) ? SwaggerGenerator.AuthKind.Demo : SwaggerGenerator.AuthKind.EntraId;
            return Results.Content(SwaggerGenerator.ToJson(SwaggerGenerator.Build(host, kind)), "application/json");
        });

        // ---------- dashboards ----------

        app.MapGet("/api/widgets", (HttpContext ctx) => Results.Ok(Widgets.For(ctx.AppUser())));

        app.MapGet("/api/dashboards", async (HttpContext ctx, AppDbContext db) =>
        {
            var u = ctx.AppUser();
            var rows = await db.Dashboards.Where(d => d.UserId == u.User.Id).OrderBy(d => d.SortOrder).ThenBy(d => d.Id).ToListAsync();
            if (rows.Count == 0)
            {
                var order = 0;
                foreach (var (name, layout) in Widgets.Defaults(u))
                    db.Dashboards.Add(new Dashboard { UserId = u.User.Id, Name = name, SortOrder = order++, LayoutJson = JsonSerializer.Serialize(layout, LayoutJson) });
                await db.SaveChangesAsync();
                rows = await db.Dashboards.Where(d => d.UserId == u.User.Id).OrderBy(d => d.SortOrder).ToListAsync();
            }
            return Results.Ok(rows.Select(d => ToDto(u, d)));
        });

        app.MapPost("/api/dashboards", async (HttpContext ctx, AppDbContext db, DashboardInput input) =>
        {
            var u = ctx.AppUser();
            var count = await db.Dashboards.CountAsync(d => d.UserId == u.User.Id);
            if (count >= 20) return Results.BadRequest(new { error = "You can have up to 20 dashboards." });
            var d = new Dashboard
            {
                UserId = u.User.Id,
                Name = CleanName(input.Name) ?? "New dashboard",
                SortOrder = count,
                LayoutJson = JsonSerializer.Serialize(Widgets.Clean(u, input.Layout ?? new[] { new LayoutItem("kpis", "full") }), LayoutJson),
            };
            db.Dashboards.Add(d);
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(u, d));
        });

        app.MapPut("/api/dashboards/{id:int}", async (int id, HttpContext ctx, AppDbContext db, DashboardInput input) =>
        {
            var u = ctx.AppUser();
            var d = await db.Dashboards.FirstOrDefaultAsync(x => x.Id == id && x.UserId == u.User.Id);
            if (d is null) return Results.NotFound(new { error = "Dashboard not found." });
            if (CleanName(input.Name) is { } name) d.Name = name;
            if (input.Layout is not null) d.LayoutJson = JsonSerializer.Serialize(Widgets.Clean(u, input.Layout), LayoutJson);
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(u, d));
        });

        app.MapDelete("/api/dashboards/{id:int}", async (int id, HttpContext ctx, AppDbContext db) =>
        {
            var u = ctx.AppUser();
            var d = await db.Dashboards.FirstOrDefaultAsync(x => x.Id == id && x.UserId == u.User.Id);
            if (d is null) return Results.NotFound(new { error = "Dashboard not found." });
            db.Dashboards.Remove(d);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // ---------- user administration ----------

        app.MapGet("/api/admin/users", async (HttpContext ctx, AppDbContext db) =>
        {
            ctx.AppUser().Require(Permissions.Admin);
            var users = await db.Users.AsNoTracking().OrderBy(u => u.Name).ToListAsync();
            return Results.Ok(new
            {
                roles = Roles.All.Select(r => new { role = r, permissions = Permissions.ByRole[r].Select(p => Permissions.Descriptions[p]), projectScope = r == Roles.ProjectManager ? "own projects only" : "all projects" }),
                users = users.Select(ToDto),
            });
        });

        app.MapPost("/api/admin/users", async (HttpContext ctx, AppDbContext db, FinanceDataStore store, UserInput input) =>
        {
            ctx.AppUser().Require(Permissions.Admin);
            if (string.IsNullOrWhiteSpace(input.Email) || string.IsNullOrWhiteSpace(input.Name)) return Results.BadRequest(new { error = "Name and email are required." });
            if (input.Role is null || !Roles.All.Contains(input.Role)) return Results.BadRequest(new { error = "Role must be one of: " + string.Join(", ", Roles.All) });
            var email = input.Email.Trim().ToLowerInvariant();
            if (await db.Users.AnyAsync(u => u.Email.ToLower() == email)) return Results.Conflict(new { error = "A user with that email already exists." });
            var user = new AppUser { Name = input.Name.Trim(), Email = email, Role = input.Role, Title = input.Title?.Trim() ?? "", Active = input.Active ?? true };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            store.Set(FinanceData.Load(db));
            return Results.Ok(ToDto(user));
        });

        app.MapPut("/api/admin/users/{id:int}", async (int id, HttpContext ctx, AppDbContext db, FinanceDataStore store, UserInput input) =>
        {
            var me = ctx.AppUser();
            me.Require(Permissions.Admin);
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user is null) return Results.NotFound(new { error = "User not found." });
            if (input.Role is not null && !Roles.All.Contains(input.Role)) return Results.BadRequest(new { error = "Role must be one of: " + string.Join(", ", Roles.All) });
            if (user.Id == me.User.Id && ((input.Role is not null && input.Role != Roles.Admin) || input.Active == false))
                return Results.BadRequest(new { error = "You can't remove your own admin access. Ask another administrator." });
            if (!string.IsNullOrWhiteSpace(input.Email))
            {
                var email = input.Email.Trim().ToLowerInvariant();
                if (await db.Users.AnyAsync(u => u.Id != id && u.Email.ToLower() == email)) return Results.Conflict(new { error = "Another user already has that email." });
                user.Email = email;
            }
            if (!string.IsNullOrWhiteSpace(input.Name)) user.Name = input.Name.Trim();
            if (input.Title is not null) user.Title = input.Title.Trim();
            if (input.Role is not null) user.Role = input.Role;
            if (input.Active is not null) user.Active = input.Active.Value;
            await db.SaveChangesAsync();
            store.Set(FinanceData.Load(db));
            return Results.Ok(ToDto(user));
        });
    }

    private static string? CleanName(string? name)
    {
        var n = name?.Trim();
        if (string.IsNullOrEmpty(n)) return null;
        return n.Length > 60 ? n[..60] : n;
    }

    private static DashboardDto ToDto(UserContext u, Dashboard d)
    {
        LayoutItem[] layout;
        try { layout = JsonSerializer.Deserialize<LayoutItem[]>(d.LayoutJson, LayoutJson) ?? Array.Empty<LayoutItem>(); }
        catch (JsonException) { layout = Array.Empty<LayoutItem>(); }
        return new(d.Id, d.Name, d.SortOrder, Widgets.Clean(u, layout));
    }

    private static UserDto ToDto(AppUser u) => new(u.Id, u.Name, u.Email, u.Role, u.Title, u.Active);
}
