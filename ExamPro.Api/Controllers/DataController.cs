using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

/// <summary>Data Management dashboard statistics and the catalog (subjects, categories, difficulty levels, departments, classes).</summary>
[Route("api/data")]
public class DataController(ExamDbContext db, AuditService audit) : ApiControllerBase
{
    [HttpGet("summary")]
    public async Task<DataSummaryDto> Summary()
    {
        var since = DateTime.UtcNow.AddDays(-7);

        var entities = new List<EntityCountDto>
        {
            new("Students", await db.Students.CountAsync(), await db.Students.CountAsync(s => s.IsActive),
                await db.Students.CountAsync(s => s.CreatedAtUtc >= since)),
            new("Questions", await db.Questions.CountAsync(), await db.Questions.CountAsync(q => q.IsActive),
                await db.Questions.CountAsync(q => q.CreatedAtUtc >= since)),
            new("Exams", await db.Exams.CountAsync(e => e.DeletedAtUtc == null), await db.Exams.CountAsync(e => e.IsPublished && e.DeletedAtUtc == null),
                await db.Exams.CountAsync(e => e.CreatedAtUtc >= since && e.DeletedAtUtc == null)),
            new("Results", await db.ExamSessions.CountAsync(s => s.Status != SessionStatus.Voided),
                await db.ExamSessions.CountAsync(s => s.Status == SessionStatus.Submitted || s.Status == SessionStatus.AutoSubmitted),
                await db.ExamSessions.CountAsync(s => s.StartedAtUtc >= since)),
            new("Administrators", await db.Admins.CountAsync(), await db.Admins.CountAsync(a => a.IsActive),
                await db.Admins.CountAsync(a => a.CreatedAtUtc >= since)),
            new("Subjects", await db.Questions.Where(q => q.Subject != "").Select(q => q.Subject).Distinct().CountAsync(),
                await db.Questions.Where(q => q.IsActive && q.Subject != "").Select(q => q.Subject).Distinct().CountAsync(), 0),
            new("Categories", await db.Questions.Where(q => q.Topic != "").Select(q => new { q.Subject, q.Topic }).Distinct().CountAsync(),
                await db.Questions.Where(q => q.IsActive && q.Topic != "").Select(q => new { q.Subject, q.Topic }).Distinct().CountAsync(), 0),
            new("Departments", await db.Students.Where(s => s.Department != "").Select(s => s.Department).Distinct().CountAsync(),
                await db.Students.Where(s => s.IsActive && s.Department != "").Select(s => s.Department).Distinct().CountAsync(), 0),
        };

        var batches = db.ImportBatches.AsNoTracking();
        var recent = await batches.OrderByDescending(b => b.Id).Take(8).ToListAsync();

        return new DataSummaryDto(
            entities,
            ImportsTotal: await batches.CountAsync(),
            ImportedRecords: await batches.SumAsync(b => (int?)b.InsertedRows) ?? 0,
            FailedImportRows: await batches.SumAsync(b => (int?)b.FailedRows) ?? 0,
            DuplicateImportRows: await batches.SumAsync(b => (int?)b.DuplicateRows) ?? 0,
            ImportsLast7Days: await batches.CountAsync(b => b.AtUtc >= since),
            RecentImports: recent.Select(ImportService.ToDto).ToList());
    }

    [HttpGet("catalog")]
    public async Task<CatalogDto> Catalog()
    {
        var subjects = await db.Questions
            .GroupBy(q => q.Subject)
            .Select(g => new { Name = g.Key, Total = g.Count(), Active = g.Count(q => q.IsActive) })
            .ToListAsync();
        var examSubjects = await db.Exams.Where(e => e.DeletedAtUtc == null).GroupBy(e => e.Subject).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();

        var categories = await db.Questions
            .GroupBy(q => new { q.Subject, q.Topic })
            .Select(g => new { g.Key.Subject, g.Key.Topic, Total = g.Count(), Active = g.Count(q => q.IsActive) })
            .ToListAsync();

        var difficulties = await db.Questions
            .GroupBy(q => q.Difficulty)
            .Select(g => new { Name = g.Key, Total = g.Count(), Active = g.Count(q => q.IsActive) })
            .ToListAsync();
        var examDifficulties = await db.Exams.Where(e => e.Difficulty != "" && e.DeletedAtUtc == null).GroupBy(e => e.Difficulty)
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync();

        var departments = await db.Students
            .GroupBy(s => s.Department)
            .Select(g => new { Name = g.Key, Total = g.Count(), Active = g.Count(s => s.IsActive) })
            .ToListAsync();
        var classes = await db.Students
            .GroupBy(s => s.Semester)
            .Select(g => new { Name = g.Key, Total = g.Count(), Active = g.Count(s => s.IsActive) })
            .ToListAsync();

        // Every difficulty level is listed, even if no question uses it yet.
        var levels = RecordRules.Difficulties.Select(level =>
        {
            var d = difficulties.FirstOrDefault(x => x.Name == level);
            return new CatalogItemDto(level, d?.Total ?? 0, d?.Active ?? 0, examDifficulties.FirstOrDefault(x => x.Key == level)?.Count ?? 0);
        }).ToList();

        return new CatalogDto(
            subjects.OrderBy(s => s.Name).Select(s => new CatalogItemDto(Label(s.Name), s.Total, s.Active,
                examSubjects.FirstOrDefault(e => e.Key == s.Name)?.Count ?? 0)).ToList(),
            categories.OrderBy(c => c.Subject).ThenBy(c => c.Topic)
                .Select(c => new CatalogItemDto(Label(c.Topic), c.Total, c.Active, 0, Label(c.Subject))).ToList(),
            levels,
            departments.OrderBy(d => d.Name).Select(d => new CatalogItemDto(Label(d.Name), d.Total, d.Active)).ToList(),
            classes.OrderBy(c => c.Name).Select(c => new CatalogItemDto(Label(c.Name), c.Total, c.Active)).ToList());
    }

    public const string NoneLabel = "(none)";
    private static string Label(string value) => value.Length == 0 ? NoneLabel : value;
    private static string Unlabel(string? value) => RecordRules.Clean(value) == NoneLabel ? "" : RecordRules.Clean(value);

    /// <summary>
    /// Renames a subject, category, department or class on every record that uses it, in one
    /// transaction. Renaming onto a name that already exists merges the two. Exams that draw from
    /// a renamed subject are updated too, so they keep drawing the same questions.
    /// </summary>
    [HttpPost("catalog/rename")]
    public async Task<IActionResult> Rename(CatalogRenameRequest request)
    {
        var from = Unlabel(request.From);
        var to = RecordRules.Clean(request.To);
        var kind = RecordRules.Clean(request.Kind);

        if (to.Length == 0) return Fail(400, "Enter the new name.");
        if (to == NoneLabel) return Fail(400, $"\"{NoneLabel}\" cannot be used as a name.");
        if (from == to) return Fail(400, "The new name is the same as the current one.");

        int max = kind switch
        {
            "Subject" => RecordRules.MaxSubject,
            "Category" => RecordRules.MaxTopic,
            "Department" => RecordRules.MaxDepartment,
            "Class" => RecordRules.MaxSemester,
            _ => -1
        };
        if (max < 0) return Fail(400, "Kind must be Subject, Category, Department or Class.");
        if (to.Length > max) return Fail(400, $"The name must be {max} characters or fewer.");

        await using var tx = await db.Database.BeginTransactionAsync();
        int records, exams = 0;
        switch (kind)
        {
            case "Subject":
                records = await db.Questions.Where(q => q.Subject == from).ExecuteUpdateAsync(s => s.SetProperty(q => q.Subject, to));
                exams = await db.Exams.Where(e => e.Subject == from && from != "").ExecuteUpdateAsync(s => s.SetProperty(e => e.Subject, to));
                break;
            case "Category":
                var subject = Unlabel(request.Subject);
                records = await db.Questions.Where(q => q.Topic == from && q.Subject == subject)
                    .ExecuteUpdateAsync(s => s.SetProperty(q => q.Topic, to));
                break;
            case "Department":
                records = await db.Students.Where(s => s.Department == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.Department, to));
                break;
            default:
                records = await db.Students.Where(s => s.Semester == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.Semester, to));
                break;
        }

        if (records == 0 && exams == 0) return Fail(404, $"No records use the {kind.ToLowerInvariant()} \"{Label(from)}\".");

        audit.Record($"Catalog.Rename{kind}", $"\"{Label(from)}\" → \"{to}\": {records} record(s), {exams} exam(s)");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new CatalogRenameResult(records, exams));
    }
}
