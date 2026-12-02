using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Services;

/// <summary>
/// Offline administrator password reset, run on the server from a console:
///
///   dotnet run --project ExamPro.Api -- reset-admin --username "Muhammad Nauman"
///
/// This is deliberately NOT an HTTP endpoint: only someone who can run the API on the server
/// (and therefore already has database access through its connection string) can use it.
///
/// The new password is read from the EXAMPRO_ADMIN_PASSWORD environment variable or, when that
/// is not set, typed twice at a hidden prompt. It is never logged, printed or written to disk.
///
/// Rules:
/// - Existing administrator: password replaced, account re-activated, all of its sessions revoked.
/// - Unknown username and NO administrator exists yet: the account is created (first-time setup).
/// - Unknown username while other administrators exist: refused, unless --rename-from names an
///   existing administrator whose account is then renamed (its history is kept). This never adds
///   an extra administrator account.
/// </summary>
public static class AdminAccountTool
{
    public const string CommandName = "reset-admin";
    public const string PasswordVariable = "EXAMPRO_ADMIN_PASSWORD";
    private const int MinPasswordLength = 8;
    private const int MaxPasswordLength = 128;

    public static bool IsRequested(string[] args) =>
        args.Length > 0 && args[0].Equals(CommandName, StringComparison.OrdinalIgnoreCase);

    /// <returns>Process exit code (0 = success).</returns>
    public static async Task<int> RunAsync(string[] args, ExamDbContext db, ILogger logger)
    {
        var username = Option(args, "--username")?.Trim();
        var renameFrom = Option(args, "--rename-from")?.Trim();

        if (string.IsNullOrEmpty(username) || username.Length is < 3 or > 64)
        {
            Console.Error.WriteLine("Usage: reset-admin --username \"<name, 3-64 characters>\" [--rename-from \"<existing username>\"]");
            Console.Error.WriteLine($"Password: set {PasswordVariable}, or type it at the prompt.");
            return 2;
        }

        var password = ReadPassword();
        if (password is null) return 2;

        var admin = await db.Admins.FirstOrDefaultAsync(a => a.Username == username);
        string action;

        if (admin is null && !string.IsNullOrEmpty(renameFrom))
        {
            admin = await db.Admins.FirstOrDefaultAsync(a => a.Username == renameFrom);
            if (admin is null)
            {
                Console.Error.WriteLine($"No administrator named '{renameFrom}' exists.");
                return 1;
            }
            admin.Username = username;
            if (string.IsNullOrWhiteSpace(admin.FullName) || admin.FullName == renameFrom) admin.FullName = username;
            action = $"renamed from '{renameFrom}' and password reset";
        }
        else if (admin is null)
        {
            if (await db.Admins.AnyAsync())
            {
                Console.Error.WriteLine($"No administrator named '{username}' exists, and other administrators do.");
                Console.Error.WriteLine("Refusing to create an additional account. Use --rename-from \"<existing username>\" to rename one,");
                Console.Error.WriteLine("or sign in to the admin console and create the account there.");
                return 1;
            }
            admin = new Admin { Username = username, FullName = username };
            db.Admins.Add(admin);
            action = "created (first administrator)";
        }
        else
        {
            action = "password reset";
        }

        admin.PasswordHash = PasswordHasher.Hash(password);
        admin.PasswordSalt = null;
        admin.IsActive = true;

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.SaveChangesAsync();

        // Invalidate every existing sign-in of this account.
        var revoked = await db.AdminTokens.Where(t => t.AdminId == admin.Id).ExecuteDeleteAsync();

        db.AuditLogs.Add(new AuditLog
        {
            Actor = "server-console",
            Action = "Admin.PasswordReset",
            Details = $"Administrator '{admin.Username}' {action}; {revoked} session(s) revoked",
            IpAddress = "local"
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        logger.LogInformation("Administrator '{Username}' {Action}; {Revoked} session(s) revoked.", admin.Username, action, revoked);
        Console.WriteLine($"Done: administrator '{admin.Username}' {action}. {revoked} existing session(s) were signed out.");
        return 0;
    }

    private static string? ReadPassword()
    {
        var fromEnv = Environment.GetEnvironmentVariable(PasswordVariable);
        string? password;

        if (!string.IsNullOrEmpty(fromEnv))
        {
            password = fromEnv;
        }
        else if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine($"Set {PasswordVariable} or run interactively to type the password.");
            return null;
        }
        else
        {
            password = Prompt("New password: ");
            if (Prompt("Confirm password: ") != password)
            {
                Console.Error.WriteLine("The passwords do not match.");
                return null;
            }
        }

        if (password.Length is < MinPasswordLength or > MaxPasswordLength)
        {
            Console.Error.WriteLine($"The password must be {MinPasswordLength}-{MaxPasswordLength} characters.");
            return null;
        }
        return password;
    }

    // Reads a line without echoing it.
    private static string Prompt(string label)
    {
        Console.Write(label);
        var chars = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (chars.Length > 0) chars.Length--; continue; }
            if (!char.IsControl(key.KeyChar)) chars.Append(key.KeyChar);
        }
        Console.WriteLine();
        return chars.ToString();
    }

    private static string? Option(string[] args, string name)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
