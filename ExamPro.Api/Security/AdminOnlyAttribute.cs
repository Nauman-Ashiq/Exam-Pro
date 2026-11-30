using ExamPro.Api.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Security;

/// <summary>
/// Requires a valid administrator bearer token ("Authorization: Bearer &lt;token&gt;").
/// The signed-in admin is available through <see cref="AdminContext"/>.
/// </summary>
public sealed class AdminOnlyAttribute() : TypeFilterAttribute(typeof(AdminAuthFilter));

public sealed record AdminIdentity(int AdminId, string Username);

public static class AdminContext
{
    private const string ItemKey = "ExamPro.Admin";

    public static AdminIdentity? GetAdmin(this HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var value) ? value as AdminIdentity : null;

    internal static void SetAdmin(this HttpContext context, AdminIdentity admin) =>
        context.Items[ItemKey] = admin;
}

public sealed class AdminAuthFilter(ExamDbContext db) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var header = context.HttpContext.Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";

        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            context.Result = Unauthorized("Administrator sign-in is required.");
            return;
        }

        var tokenHash = TokenHelper.HashToken(header[prefix.Length..].Trim());
        var now = DateTime.UtcNow;

        var admin = await (
            from t in db.AdminTokens
            join a in db.Admins on t.AdminId equals a.Id
            where t.Token == tokenHash && t.ExpiresAtUtc > now && a.IsActive
            select new AdminIdentity(a.Id, a.Username))
            .FirstOrDefaultAsync(context.HttpContext.RequestAborted);

        if (admin is null)
        {
            context.Result = Unauthorized("Your session has expired. Please sign in again.");
            return;
        }

        context.HttpContext.SetAdmin(admin);
    }

    private static ObjectResult Unauthorized(string message) =>
        new(new ProblemDetails { Status = StatusCodes.Status401Unauthorized, Title = message })
        { StatusCode = StatusCodes.Status401Unauthorized };
}
