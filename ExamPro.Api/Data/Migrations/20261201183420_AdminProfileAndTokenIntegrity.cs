using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExamPro.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AdminProfileAndTokenIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Written as guarded SQL so the migration is safe on databases where some of these
            // columns/indexes were already added by hand. Nothing is dropped and no data is deleted
            // except admin tokens that point to an administrator that no longer exists (dead sessions).
            migrationBuilder.Sql(@"
IF COL_LENGTH(N'dbo.Admins', N'Email') IS NULL
    ALTER TABLE [Admins] ADD [Email] nvarchar(200) NOT NULL CONSTRAINT [DF_Admins_Email] DEFAULT N'';
IF COL_LENGTH(N'dbo.Admins', N'FullName') IS NULL
    ALTER TABLE [Admins] ADD [FullName] nvarchar(200) NOT NULL CONSTRAINT [DF_Admins_FullName] DEFAULT N'';
IF COL_LENGTH(N'dbo.Admins', N'PasswordSalt') IS NULL
    ALTER TABLE [Admins] ADD [PasswordSalt] nvarchar(256) NULL;
IF COL_LENGTH(N'dbo.Admins', N'Role') IS NULL
    ALTER TABLE [Admins] ADD [Role] nvarchar(50) NOT NULL CONSTRAINT [DF_Admins_Role] DEFAULT N'Administrator';");

            migrationBuilder.Sql(@"UPDATE [Admins] SET [FullName] = [Username] WHERE [FullName] = N'';");

            migrationBuilder.Sql(@"
DELETE t FROM [AdminTokens] t WHERE NOT EXISTS (SELECT 1 FROM [Admins] a WHERE a.[Id] = t.[AdminId]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AdminTokens_AdminId' AND object_id = OBJECT_ID(N'dbo.AdminTokens'))
    CREATE INDEX [IX_AdminTokens_AdminId] ON [AdminTokens] ([AdminId]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AdminTokens_ExpiresAtUtc' AND object_id = OBJECT_ID(N'dbo.AdminTokens'))
    CREATE INDEX [IX_AdminTokens_ExpiresAtUtc] ON [AdminTokens] ([ExpiresAtUtc]);
IF OBJECT_ID(N'dbo.FK_AdminTokens_Admins_AdminId', N'F') IS NULL
    ALTER TABLE [AdminTokens] ADD CONSTRAINT [FK_AdminTokens_Admins_AdminId]
        FOREIGN KEY ([AdminId]) REFERENCES [Admins] ([Id]) ON DELETE CASCADE;");

            // ExamSessionQuestions / StudentAnswers have no foreign key to ExamSessions. If ExamSessions
            // was emptied and its identity reset, rows left behind would be attached to the next new
            // sessions (ghost questions, or unique-index failures when a student starts an exam).
            // Move the identity past every session id still referenced. No rows are deleted.
            migrationBuilder.Sql(@"
DECLARE @maxRef int = (SELECT MAX(id) FROM (
    SELECT MAX([ExamSessionId]) AS id FROM [ExamSessionQuestions]
    UNION ALL SELECT MAX([ExamSessionId]) FROM [StudentAnswers]
    UNION ALL SELECT MAX([Id]) FROM [ExamSessions]) x);
-- After a TRUNCATE the next id is the reseed value itself, otherwise reseed + 1, so reseed to
-- @maxRef + 1: both cases then stay clear of the referenced ids.
DECLARE @next int = @maxRef + 1;
IF @maxRef IS NOT NULL AND (IDENT_CURRENT(N'dbo.ExamSessions') < @maxRef
    OR NOT EXISTS (SELECT 1 FROM [ExamSessions]))
    DBCC CHECKIDENT (N'dbo.ExamSessions', RESEED, @next);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AdminTokens_Admins_AdminId",
                table: "AdminTokens");

            migrationBuilder.DropIndex(
                name: "IX_AdminTokens_AdminId",
                table: "AdminTokens");

            migrationBuilder.DropIndex(
                name: "IX_AdminTokens_ExpiresAtUtc",
                table: "AdminTokens");

            migrationBuilder.DropColumn(
                name: "Email",
                table: "Admins");

            migrationBuilder.DropColumn(
                name: "FullName",
                table: "Admins");

            migrationBuilder.DropColumn(
                name: "PasswordSalt",
                table: "Admins");

            migrationBuilder.DropColumn(
                name: "Role",
                table: "Admins");
        }
    }
}
