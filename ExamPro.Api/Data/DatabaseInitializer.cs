using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace ExamPro.Api.Data;

/// <summary>
/// Brings the database schema up to date with EF Core migrations.
///
/// Older installs created the schema with EnsureCreated, which leaves no
/// __EFMigrationsHistory table. Running Migrate() on such a database would try
/// to create tables that already exist. For those databases we first record the
/// InitialCreate migration as applied (its tables are already there), then apply
/// the remaining migrations normally. No table or column is dropped.
/// </summary>
public static class DatabaseInitializer
{
    private const string InitialMigrationId = "20261130174801_InitialCreate";

    public static async Task InitializeAsync(ExamDbContext db, ILogger logger, CancellationToken ct = default)
    {
        if (await IsLegacyEnsureCreatedDatabaseAsync(db, ct))
        {
            logger.LogWarning("Existing database has no migration history. Recording {Migration} as the baseline.", InitialMigrationId);

            var productVersion = typeof(DbContext).Assembly
                .GetName().Version?.ToString(3) ?? "8.0.11";

            await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId]));
IF NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = {0})
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES ({0}, {1});",
                new object[] { InitialMigrationId, productVersion }, ct);
        }

        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        if (pending.Count > 0)
        {
            logger.LogInformation("Applying {Count} database migration(s): {Migrations}", pending.Count, string.Join(", ", pending));
            await db.Database.MigrateAsync(ct);
        }
        else
        {
            logger.LogInformation("Database schema is up to date.");
        }
    }

    // True when the database exists, already holds the original tables, but has never been migrated.
    private static async Task<bool> IsLegacyEnsureCreatedDatabaseAsync(ExamDbContext db, CancellationToken ct)
    {
        var creator = db.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(ct))
            return false;

        var hasHistory = await ScalarAsync(db,
            "SELECT CASE WHEN OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL THEN 0 ELSE 1 END", ct);
        if (hasHistory == 1)
        {
            // History table exists; it is only "legacy" if it is empty and the tables exist.
            var rows = await ScalarAsync(db, "SELECT COUNT(*) FROM [__EFMigrationsHistory]", ct);
            if (rows > 0) return false;
        }

        var hasExams = await ScalarAsync(db,
            "SELECT CASE WHEN OBJECT_ID(N'[Exams]') IS NULL THEN 0 ELSE 1 END", ct);
        return hasExams == 1;
    }

    private static async Task<int> ScalarAsync(ExamDbContext db, string sql, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var openedHere = connection.State != System.Data.ConnectionState.Open;
        if (openedHere) await connection.OpenAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            var result = await command.ExecuteScalarAsync(ct);
            return Convert.ToInt32(result);
        }
        finally
        {
            if (openedHere) await connection.CloseAsync();
        }
    }
}
