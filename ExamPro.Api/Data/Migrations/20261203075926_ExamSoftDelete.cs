using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExamPro.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ExamSoftDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAtUtc",
                table: "Exams",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DeletedAtUtc",
                table: "Exams");
        }
    }
}
