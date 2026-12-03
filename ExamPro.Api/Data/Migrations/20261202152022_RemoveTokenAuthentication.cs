using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExamPro.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveTokenAuthentication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Token authentication was removed. Only token hashes are dropped here:
            // students, exams, questions, sessions, answers, results and audit rows are untouched.
            // Guarded so it also works on older databases that never had some of these objects.
            migrationBuilder.Sql(@"
IF OBJECT_ID(N'[AdminTokens]', N'U') IS NOT NULL
    DROP TABLE [AdminTokens];

IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ExamSessions_AccessToken' AND object_id = OBJECT_ID(N'[ExamSessions]'))
    DROP INDEX [IX_ExamSessions_AccessToken] ON [ExamSessions];

IF COL_LENGTH(N'ExamSessions', N'AccessToken') IS NOT NULL
BEGIN
    DECLARE @df sysname = (
        SELECT d.name FROM sys.default_constraints d
        JOIN sys.columns c ON c.default_object_id = d.object_id
        WHERE d.parent_object_id = OBJECT_ID(N'[ExamSessions]') AND c.name = N'AccessToken');
    IF @df IS NOT NULL EXEC(N'ALTER TABLE [ExamSessions] DROP CONSTRAINT [' + @df + N']');
    ALTER TABLE [ExamSessions] DROP COLUMN [AccessToken];
END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccessToken",
                table: "ExamSessions",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "AdminTokens",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AdminId = table.Column<int>(type: "int", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Token = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdminTokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AdminTokens_Admins_AdminId",
                        column: x => x.AdminId,
                        principalTable: "Admins",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExamSessions_AccessToken",
                table: "ExamSessions",
                column: "AccessToken");

            migrationBuilder.CreateIndex(
                name: "IX_AdminTokens_AdminId",
                table: "AdminTokens",
                column: "AdminId");

            migrationBuilder.CreateIndex(
                name: "IX_AdminTokens_ExpiresAtUtc",
                table: "AdminTokens",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AdminTokens_Token",
                table: "AdminTokens",
                column: "Token",
                unique: true);
        }
    }
}
