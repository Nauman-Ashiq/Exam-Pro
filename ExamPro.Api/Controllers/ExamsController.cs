using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Security;
using ExamPro.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[Route("api/exams")]
public class ExamsController(ExamDbContext db, AuditService audit) : ApiControllerBase
{
    /// <summary>All exams with settings and attempt counts (administrators).</summary>
    [HttpGet, AdminOnly]
    public async Task<IEnumerable<ExamDto>> Get()
    {
        return await db.Exams
            .OrderByDescending(e => e.Id)
            .Select(e => new ExamDto(
                e.Id, e.Title, e.QuestionCount, e.DurationMinutes, e.MarksPerQuestion, e.IsPublished,
                e.Subject, e.PassingPercentage, e.AccessCode,
                db.ExamSessions.Count(s => s.ExamId == e.Id),
                e.CreatedAtUtc))
            .ToListAsync();
    }

    /// <summary>Published exams for the student portal. Access codes are never returned here.</summary>
    [HttpGet("available")]
    public async Task<IEnumerable<AvailableExamDto>> Available()
    {
        return await db.Exams
            .Where(e => e.IsPublished)
            .OrderBy(e => e.Title)
            .Select(e => new AvailableExamDto(e.Id, e.Title, e.Subject, e.QuestionCount,
                e.DurationMinutes, e.MarksPerQuestion, e.AccessCode != ""))
            .ToListAsync();
    }

    [HttpPost, AdminOnly]
    public async Task<IActionResult> Create(SaveExamRequest request)
    {
        var error = Validate(request);
        if (error != null) return Fail(400, error);

        var exam = new Exam();
        Apply(exam, request);
        db.Exams.Add(exam);
        await db.SaveChangesAsync();

        audit.Record("Exam.Create", $"#{exam.Id} {exam.Title}");
        await db.SaveChangesAsync();
        return Ok(await ToDtoAsync(exam));
    }

    [HttpPut("{id:int}"), AdminOnly]
    public async Task<IActionResult> Update(int id, SaveExamRequest request)
    {
        var error = Validate(request);
        if (error != null) return Fail(400, error);

        var exam = await db.Exams.FindAsync(id);
        if (exam is null) return Fail(404, "Exam not found.");

        Apply(exam, request);

        if (exam.IsPublished)
        {
            var poolError = await CheckQuestionPoolAsync(exam);
            if (poolError != null) return Fail(400, poolError);
        }

        audit.Record("Exam.Update", $"#{exam.Id} {exam.Title}");
        await db.SaveChangesAsync();
        return Ok(await ToDtoAsync(exam));
    }

    // POST: api/exams/{id}/publish — also issues an access code if the exam has none.
    [HttpPost("{id:int}/publish"), AdminOnly]
    public async Task<IActionResult> Publish(int id)
    {
        var exam = await db.Exams.FindAsync(id);
        if (exam is null) return Fail(404, "Exam not found.");

        var poolError = await CheckQuestionPoolAsync(exam);
        if (poolError != null) return Fail(400, poolError);

        exam.IsPublished = true;
        if (string.IsNullOrEmpty(exam.AccessCode))
            exam.AccessCode = TokenHelper.NewAccessCode();

        audit.Record("Exam.Publish", $"#{exam.Id} {exam.Title}");
        await db.SaveChangesAsync();
        return Ok(await ToDtoAsync(exam));
    }

    [HttpPost("{id:int}/unpublish"), AdminOnly]
    public async Task<IActionResult> Unpublish(int id)
    {
        var exam = await db.Exams.FindAsync(id);
        if (exam is null) return Fail(404, "Exam not found.");

        exam.IsPublished = false;
        audit.Record("Exam.Unpublish", $"#{exam.Id} {exam.Title}");
        await db.SaveChangesAsync();
        return Ok(await ToDtoAsync(exam));
    }

    /// <summary>Issues a new access code, or clears it (clear=true) so no code is required.</summary>
    [HttpPost("{id:int}/access-code"), AdminOnly]
    public async Task<IActionResult> ResetAccessCode(int id, [FromQuery] bool clear = false)
    {
        var exam = await db.Exams.FindAsync(id);
        if (exam is null) return Fail(404, "Exam not found.");

        exam.AccessCode = clear ? "" : TokenHelper.NewAccessCode();
        audit.Record("Exam.AccessCode", $"#{exam.Id} {(clear ? "cleared" : "regenerated")}");
        await db.SaveChangesAsync();
        return Ok(await ToDtoAsync(exam));
    }

    // Starting an exam is handled by POST api/sessions/start (ExamSessionsController).

    private async Task<string?> CheckQuestionPoolAsync(Exam exam)
    {
        var pool = db.Questions.Where(q => q.IsActive);
        if (!string.IsNullOrEmpty(exam.Subject)) pool = pool.Where(q => q.Subject == exam.Subject);

        int available = await pool.CountAsync();
        if (available >= exam.QuestionCount) return null;

        return string.IsNullOrEmpty(exam.Subject)
            ? $"The question bank has {available} active question(s); this exam needs {exam.QuestionCount}."
            : $"Subject \"{exam.Subject}\" has {available} active question(s); this exam needs {exam.QuestionCount}.";
    }

    private static string? Validate(SaveExamRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title)) return "Exam title is required.";
        if (request.QuestionCount is < 1 or > 500) return "Question count must be between 1 and 500.";
        if (request.DurationMinutes is < 1 or > 600) return "Duration must be between 1 and 600 minutes.";
        if (request.MarksPerQuestion <= 0 || request.MarksPerQuestion > 100) return "Marks per question must be greater than 0 and at most 100.";
        if (request.PassingPercentage is < 0 or > 100) return "Passing percentage must be between 0 and 100.";
        if (Clean(request.Subject).Length > 100) return "Subject must be 100 characters or fewer.";
        return null;
    }

    private static void Apply(Exam exam, SaveExamRequest request)
    {
        exam.Title = request.Title.Trim();
        exam.QuestionCount = request.QuestionCount;
        exam.DurationMinutes = request.DurationMinutes;
        exam.MarksPerQuestion = request.MarksPerQuestion;
        exam.Subject = Clean(request.Subject);
        if (request.PassingPercentage.HasValue) exam.PassingPercentage = request.PassingPercentage.Value;
    }

    private async Task<ExamDto> ToDtoAsync(Exam e) => new(
        e.Id, e.Title, e.QuestionCount, e.DurationMinutes, e.MarksPerQuestion, e.IsPublished,
        e.Subject, e.PassingPercentage, e.AccessCode,
        await db.ExamSessions.CountAsync(s => s.ExamId == e.Id),
        e.CreatedAtUtc);
}
