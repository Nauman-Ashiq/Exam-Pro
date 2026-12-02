using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Security;
using ExamPro.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[Route("api/admin")]
public class AdminController(ExamDbContext db, AuditService audit) : ApiControllerBase
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(8);
    private const int MinPasswordLength = 8;

    /// <summary>True until the first administrator account has been created.</summary>
    [HttpGet("setup")]
    public async Task<AdminSetupStatus> SetupStatus() => new(!await db.Admins.AnyAsync());

    /// <summary>Creates the first administrator. Only allowed while no administrator exists.</summary>
    [HttpPost("setup"), EnableRateLimiting("login")]
    public async Task<IActionResult> Setup(AdminLoginRequest request)
    {
        var error = ValidateCredentials(request.Username, request.Password);
        if (error != null) return Fail(400, error);

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync(
            "EXEC sp_getapplock @Resource = 'admin-setup', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000");

        if (await db.Admins.AnyAsync())
            return Fail(409, "An administrator account already exists. Please sign in.");

        var admin = new Admin
        {
            Username = Clean(request.Username),
            FullName = Clean(request.Username),
            PasswordHash = PasswordHasher.Hash(request.Password)
        };
        db.Admins.Add(admin);
        audit.Record("Admin.Setup", $"First administrator '{admin.Username}' created", admin.Username);
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return Ok(await IssueTokenAsync(admin));
    }

    [HttpPost("login"), EnableRateLimiting("login")]
    public async Task<IActionResult> Login(AdminLoginRequest request)
    {
        var username = Clean(request.Username);
        var admin = await db.Admins.FirstOrDefaultAsync(a => a.Username == username);

        if (admin is null || !admin.IsActive || !PasswordHasher.Verify(request.Password ?? "", admin.PasswordHash))
        {
            audit.Record("Admin.LoginFailed", $"Username '{username}'", username.Length == 0 ? "anonymous" : username);
            await db.SaveChangesAsync();
            return Fail(401, "Incorrect username or password.");
        }

        admin.LastLoginAtUtc = DateTime.UtcNow;
        audit.Record("Admin.Login", "Signed in", admin.Username);

        // Housekeeping: drop expired tokens.
        var now = DateTime.UtcNow;
        await db.AdminTokens.Where(t => t.ExpiresAtUtc < now).ExecuteDeleteAsync();

        return Ok(await IssueTokenAsync(admin));
    }

    [HttpPost("logout"), AdminOnly]
    public async Task<IActionResult> Logout()
    {
        var hash = TokenHelper.HashToken(CurrentBearerToken());
        await db.AdminTokens.Where(t => t.Token == hash).ExecuteDeleteAsync();
        audit.Record("Admin.Logout", "Signed out");
        await db.SaveChangesAsync();
        return NoContent();
    }

    // Only called from [AdminOnly] actions, where the filter has already checked the header format.
    private string CurrentBearerToken() =>
        Request.Headers.Authorization.ToString()["Bearer ".Length..].Trim();

    [HttpPost("password"), AdminOnly]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        var identity = HttpContext.GetAdmin()!;
        var admin = await db.Admins.FindAsync(identity.AdminId);
        if (admin is null) return Fail(404, "Administrator not found.");

        if (!PasswordHasher.Verify(request.CurrentPassword ?? "", admin.PasswordHash))
            return Fail(400, "The current password is incorrect.");

        var error = ValidateCredentials(admin.Username, request.NewPassword);
        if (error != null) return Fail(400, error);

        admin.PasswordHash = PasswordHasher.Hash(request.NewPassword);
        admin.PasswordSalt = null; // legacy column; the salt is embedded in PasswordHash

        // Sign out every other session of this administrator; the current one stays valid.
        var currentHash = TokenHelper.HashToken(CurrentBearerToken());
        var revoked = await db.AdminTokens
            .Where(t => t.AdminId == admin.Id && t.Token != currentHash)
            .ExecuteDeleteAsync();

        audit.Record("Admin.ChangePassword", $"Password changed; {revoked} other session(s) signed out");
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpGet("admins"), AdminOnly]
    public async Task<IEnumerable<AdminDto>> Admins() =>
        await db.Admins.OrderBy(a => a.Username)
            .Select(a => new AdminDto(a.Id, a.Username, a.IsActive, a.CreatedAtUtc, a.LastLoginAtUtc))
            .ToListAsync();

    [HttpPost("admins"), AdminOnly]
    public async Task<IActionResult> CreateAdmin(CreateAdminRequest request)
    {
        var error = ValidateCredentials(request.Username, request.Password);
        if (error != null) return Fail(400, error);

        var username = Clean(request.Username);
        if (await db.Admins.AnyAsync(a => a.Username == username))
            return Fail(409, "This username is already taken.");

        var admin = new Admin { Username = username, FullName = username, PasswordHash = PasswordHasher.Hash(request.Password) };
        db.Admins.Add(admin);
        audit.Record("Admin.Create", $"Administrator '{username}' created");
        await db.SaveChangesAsync();
        return Ok(new AdminDto(admin.Id, admin.Username, admin.IsActive, admin.CreatedAtUtc, admin.LastLoginAtUtc));
    }

    [HttpGet("stats"), AdminOnly]
    public async Task<DashboardStatsDto> Stats()
    {
        await SessionGrader.FinalizeExpiredAsync(db);

        var finished = db.ExamSessions.Where(s =>
            s.Status == SessionStatus.Submitted || s.Status == SessionStatus.AutoSubmitted);

        var graded = await (
            from s in finished
            join e in db.Exams on s.ExamId equals e.Id
            where s.TotalQuestions > 0
            select new { Pct = (decimal)s.CorrectAnswers!.Value * 100m / s.TotalQuestions!.Value, e.PassingPercentage })
            .ToListAsync();

        var recent = await ResultsController.Query(db)
            .Where(r => r.Status != SessionStatus.Voided)
            .OrderByDescending(r => r.SessionId)
            .Take(8)
            .ToListAsync();

        return new DashboardStatsDto(
            ActiveStudents: await db.Students.CountAsync(s => s.IsActive),
            ActiveQuestions: await db.Questions.CountAsync(q => q.IsActive),
            TotalExams: await db.Exams.CountAsync(),
            PublishedExams: await db.Exams.CountAsync(e => e.IsPublished),
            SessionsInProgress: await db.ExamSessions.CountAsync(s => s.Status == SessionStatus.InProgress),
            SessionsCompleted: await finished.CountAsync(),
            AveragePercentage: graded.Count == 0 ? 0 : Math.Round(graded.Average(g => g.Pct), 1),
            PassRate: graded.Count == 0 ? 0 : Math.Round(graded.Count(g => g.Pct >= g.PassingPercentage) * 100m / graded.Count, 1),
            RecentResults: ResultsController.Finish(recent));
    }

    [HttpGet("audit"), AdminOnly]
    public async Task<IEnumerable<AuditLogDto>> AuditLog([FromQuery] int take = 300) =>
        await db.AuditLogs.OrderByDescending(a => a.Id)
            .Take(Math.Clamp(take, 1, 2000))
            .Select(a => new AuditLogDto(a.Id, a.AtUtc, a.Actor, a.Action, a.Details, a.IpAddress))
            .ToListAsync();

    private async Task<AdminLoginResponse> IssueTokenAsync(Admin admin)
    {
        var token = TokenHelper.NewToken();
        var expires = DateTime.UtcNow.Add(TokenLifetime);
        db.AdminTokens.Add(new AdminToken { AdminId = admin.Id, Token = TokenHelper.HashToken(token), ExpiresAtUtc = expires });
        await db.SaveChangesAsync();
        return new AdminLoginResponse(token, admin.Username, expires);
    }

    private static string? ValidateCredentials(string? username, string? password)
    {
        var name = Clean(username);
        if (name.Length is < 3 or > 64) return "Username must be between 3 and 64 characters.";
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            return $"Password must be at least {MinPasswordLength} characters.";
        if (password.Length > 128) return "Password must be 128 characters or fewer.";
        return null;
    }
}
