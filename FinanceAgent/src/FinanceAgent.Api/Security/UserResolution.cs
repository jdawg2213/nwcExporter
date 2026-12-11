using System.Security.Claims;
using FinanceAgent.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceAgent.Api.Security;

public static class AuthModes
{
    /// <summary>Pick a sample user from a list. For trying the app with sample data only.</summary>
    public const string Demo = "Demo";
    /// <summary>Microsoft Entra ID (work account) sign-in. Use this for real data.</summary>
    public const string EntraId = "EntraId";
}

/// <summary>
/// Works out who is calling every /api request and attaches a UserContext.
/// Demo mode: the X-Demo-User header holds a sample user's email.
/// EntraId mode: a validated Microsoft access token; its email/UPN is matched to the Users table.
/// Roles come from the Users table, which administrators manage in the app.
/// </summary>
public sealed class UserResolutionMiddleware
{
    public const string DemoHeader = "X-Demo-User";
    private static readonly string[] Open = { "/api/config", "/api/health" };
    private static readonly string[] EmailClaims = { "preferred_username", "upn", "email", ClaimTypes.Email, ClaimTypes.Upn, "unique_name" };

    private readonly RequestDelegate _next;
    private readonly string _mode;

    public UserResolutionMiddleware(RequestDelegate next, IConfiguration config)
    {
        _next = next;
        _mode = config["Auth:Mode"] ?? AuthModes.EntraId;
    }

    public async Task InvokeAsync(HttpContext ctx, AppDbContext db)
    {
        var path = ctx.Request.Path.Value ?? "";
        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) || Open.Any(o => path.Equals(o, StringComparison.OrdinalIgnoreCase)))
        {
            await _next(ctx);
            return;
        }

        string? email;
        if (_mode == AuthModes.Demo)
        {
            email = ctx.Request.Headers[DemoHeader].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(email))
            {
                await Fail(ctx, 401, $"Demo mode: send the {DemoHeader} header with a sample user's email.");
                return;
            }
        }
        else
        {
            if (ctx.User.Identity?.IsAuthenticated != true)
            {
                await Fail(ctx, 401, "Sign in with your work account.");
                return;
            }
            email = EmailClaims.Select(c => ctx.User.FindFirst(c)?.Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        }

        var normalized = email?.Trim().ToLowerInvariant() ?? "";
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email.ToLower() == normalized && u.Active);
        if (user is null)
        {
            await Fail(ctx, 403, $"{email} isn't set up in Finance Agent. Ask an administrator to add you.");
            return;
        }

        ctx.Items[nameof(UserContext)] = new UserContext(user);
        await _next(ctx);
    }

    private static Task Fail(HttpContext ctx, int status, string message)
    {
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsJsonAsync(new { error = message });
    }
}

public static class HttpContextUserExtensions
{
    public static UserContext AppUser(this HttpContext ctx) =>
        ctx.Items[nameof(UserContext)] as UserContext ?? throw new InvalidOperationException("No user on this request.");
}
