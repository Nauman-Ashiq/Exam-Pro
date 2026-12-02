using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExamPro.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AdminAuthResultsAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccessToken",
                table: "ExamSessions",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "CorrectAnswers",
                table: "ExamSessions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TotalQuestions",
                table: "ExamSessions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AccessCode",
                table: "Exams",
                type: "nvarchar(12)",
                maxLength: 12,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "PassingPercentage",
                table: "Exams",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 50m);

            migrationBuilder.AddColumn<string>(
                name: "Subject",
                table: "Exams",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            // Backfill result counts for sessions created before these columns existed,
            // so old attempts show up correctly in the results screen.
            migrationBuilder.Sql(@"
UPDATE s SET TotalQuestions =
    (SELECT COUNT(*) FROM ExamSessionQuestions sq WHERE sq.ExamSessionId = s.Id)
FROM ExamSessions s;

UPDATE s SET CorrectAnswers =
    (SELECT COUNT(*) FROM StudentAnswers a
        JOIN ExamSessionQuestions sq ON sq.ExamSessionId = a.ExamSessionId AND sq.QuestionId = a.QuestionId
        JOIN Questions q ON q.Id = a.QuestionId
     WHERE a.ExamSessionId = s.Id AND a.SelectedOption = q.CorrectOption)
FROM ExamSessions s
WHERE s.Status IN ('Submitted', 'AutoSubmitted');");

            migrationBuilder.CreateTable(
                name: "Admins",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Username = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    PasswordHash = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastLoginAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Admins", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AdminTokens",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AdminId = table.Column<int>(type: "int", nullable: false),
                    Token = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdminTokens", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditLogs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Actor = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Action = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Details = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    IpAddress = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditLogs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExamSessions_AccessToken",
                table: "ExamSessions",
                column: "AccessToken");

            migrationBuilder.CreateIndex(
                name: "IX_ExamSessions_ExamId_StudentId",
                table: "ExamSessions",
                columns: new[] { "ExamId", "StudentId" });

            migrationBuilder.CreateIndex(
                name: "IX_Exams_AccessCode",
                table: "Exams",
                column: "AccessCode");

            migrationBuilder.CreateIndex(
                name: "IX_Admins_Username",
                table: "Admins",
                column: "Username",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AdminTokens_Token",
                table: "AdminTokens",
                column: "Token",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_AtUtc",
                table: "AuditLogs",
                column: "AtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Admins");

            migrationBuilder.DropTable(
                name: "AdminTokens");

            migrationBuilder.DropTable(
                name: "AuditLogs");

            migrationBuilder.DropIndex(
                name: "IX_ExamSessions_AccessToken",
                table: "ExamSessions");

            migrationBuilder.DropIndex(
                name: "IX_ExamSessions_ExamId_StudentId",
                table: "ExamSessions");

            migrationBuilder.DropIndex(
                name: "IX_Exams_AccessCode",
                table: "Exams");

            migrationBuilder.DropColumn(
                name: "AccessToken",
                table: "ExamSessions");

            migrationBuilder.DropColumn(
                name: "CorrectAnswers",
                table: "ExamSessions");

            migrationBuilder.DropColumn(
                name: "TotalQuestions",
                table: "ExamSessions");

            migrationBuilder.DropColumn(
                name: "AccessCode",
                table: "Exams");

            migrationBuilder.DropColumn(
                name: "PassingPercentage",
                table: "Exams");

            migrationBuilder.DropColumn(
                name: "Subject",
                table: "Exams");
        }
    }
}
