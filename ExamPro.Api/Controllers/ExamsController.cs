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
    [HttpGet]
    public async Task<IEnumerable<ExamDto>> Get()
    {
        return await db.Exams
            .Where(e => e.DeletedAtUtc == null)
            .OrderByDescending(e => e.Id)
            .Select(e => new ExamDto(
                e.Id, e.Title, e.QuestionCount, e.DurationMinutes, e.MarksPerQuestion, e.IsPublished,
                e.Subject, e.PassingPercentage, e.AccessCode,
                db.ExamSessions.Count(s => s.ExamId == e.Id),
                e.CreatedAtUtc, e.Difficulty, e.AvailableFromUtc, e.AvailableUntilUtc))
            .ToListAsync();
    }

    /// <summary>
    /// Published exams that are open now (inside their availability window) for the student portal.
    /// Access codes are never returned here.
    /// </summary>
    [HttpGet("available")]
    public async Task<IEnumerable<AvailableExamDto>> Available()
    {
        var now = DateTime.UtcNow;
        return await db.Exams
            .Where(e => e.IsPublished && e.DeletedAtUtc == null
                        && (e.AvailableFromUtc == null || e.AvailableFromUtc <= now)
                        && (e.AvailableUntilUtc == null || e.AvailableUntilUtc > now))
            .OrderBy(e => e.Title)
            .Select(e => new AvailableExamDto(e.Id, e.Title, e.Subject, e.QuestionCount,
                e.DurationMinutes, e.MarksPerQuestion, e.AccessCode != "", e.AvailableUntilUtc))
            .ToListAsync();
    }

    [HttpPost]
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

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, SaveExamRequest request)
    {
        var error = Validate(request);
        if (error != null) return Fail(400, error);

        var exam = await FindActiveAsync(id);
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
    [HttpPost("{id:int}/publish")]
    public async Task<IActionResult> Publish(int id)
    {
        var exam = await FindActiveAsync(id);
        if (exam is null) return Fail(404, "Exam not found.");

        var poolError = await CheckQuestionPoolAsync(exam);
        if (poolError != null) return Fail(400, poolError);

        exam.IsPublished = true;
        if (string.IsNullOrEmpty(exam.AccessCode))
            exam.AccessCode = AccessCodeHelper.NewAccessCode();

        audit.Record("Exam.Publish", $"#{exam.Id} {exam.Title}");
        await db.SaveChangesAsync();
        return Ok(await ToDtoAsync(exam));
    }

    [HttpPost("{id:int}/unpublish")]
    public async Task<IActionResult> Unpublish(int id)
    {
        var exam = await FindActiveAsync(id);
        if (exam is null) return Fail(404, "Exam not found.");

        exam.IsPublished = false;
        audit.Record("Exam.Unpublish", $"#{exam.Id} {exam.Title}");
        await db.SaveChangesAsync();
        return Ok(await ToDtoAsync(exam));
    }

    /// <summary>
    /// Deletes an exam (Draft or Published).
    /// - Never attempted: the exam row is removed (nothing refers to it).
    /// - Attempted (results exist, including voided attempts): soft delete. The exam is unpublished, its
    ///   access code removed and it is hidden everywhere, but the row stays so every result is preserved.
    /// - A student is sitting it right now: 409, nothing changes.
    /// Returns 200 with what was done, 404 if the exam does not exist (or was already deleted).
    /// </summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var exam = await FindActiveAsync(id);
        if (exam is null) return Fail(404, "Exam not found. It may already have been deleted.");

        int inProgress = await db.ExamSessions.CountAsync(s => s.ExamId == id && s.Status == SessionStatus.InProgress);
        if (inProgress > 0)
            return Fail(409, $"{inProgress} student(s) are sitting \"{exam.Title}\" right now, so it cannot be deleted. " +
                             "Unpublish it, wait until they have submitted (or the time runs out), then delete it.");

        int attempts = await db.ExamSessions.CountAsync(s => s.ExamId == id);
        string mode;
        if (attempts == 0)
        {
            db.Exams.Remove(exam);
            mode = "Deleted";
            audit.Record("Exam.Delete", $"#{exam.Id} \"{exam.Title}\" deleted ({(exam.IsPublished ? "was published" : "draft")}, no attempts)");
        }
        else
        {
            exam.DeletedAtUtc = DateTime.UtcNow;
            exam.IsPublished = false;
            exam.AccessCode = "";
            mode = "Archived";
            audit.Record("Exam.Delete", $"#{exam.Id} \"{exam.Title}\" deleted; {attempts} attempt(s) and their results kept (exam hidden, access code removed)");
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new ExamDeleteResultDto(id, exam.Title, mode, attempts));
    }

    /// <summary>An exam that has not been deleted.</summary>
    private Task<Exam?> FindActiveAsync(int id) =>
        db.Exams.FirstOrDefaultAsync(e => e.Id == id && e.DeletedAtUtc == null);

    /// <summary>Issues a new access code, or clears it (clear=true) so no code is required.</summary>
    [HttpPost("{id:int}/access-code")]
    public async Task<IActionResult> ResetAccessCode(int id, [FromQuery] bool clear = false)
    {
        var exam = await FindActiveAsync(id);
        if (exam is null) return Fail(404, "Exam not found.");

        exam.AccessCode = clear ? "" : AccessCodeHelper.NewAccessCode();
        audit.Record("Exam.AccessCode", $"#{exam.Id} {(clear ? "cleared" : "regenerated")}");
        await db.SaveChangesAsync();
        return Ok(await ToDtoAsync(exam));
    }

    // Starting an exam is handled by POST api/sessions/start (ExamSessionsController).

    /// <summary>Active questions an exam can draw from (its subject and difficulty filters).</summary>
    internal static IQueryable<Question> QuestionPool(ExamDbContext db, Exam exam)
    {
        var pool = db.Questions.Where(q => q.IsActive);
        if (!string.IsNullOrEmpty(exam.Subject)) pool = pool.Where(q => q.Subject == exam.Subject);
        if (!string.IsNullOrEmpty(exam.Difficulty)) pool = pool.Where(q => q.Difficulty == exam.Difficulty);
        return pool;
    }

    private async Task<string?> CheckQuestionPoolAsync(Exam exam)
    {
        int available = await QuestionPool(db, exam).CountAsync();
        if (available >= exam.QuestionCount) return null;

        var scope = string.IsNullOrEmpty(exam.Subject) ? "The question bank" : $"Subject \"{exam.Subject}\"";
        if (!string.IsNullOrEmpty(exam.Difficulty)) scope += $" ({exam.Difficulty} difficulty)";
        return $"{scope} has {available} active question(s); this exam needs {exam.QuestionCount}.";
    }

    private static string? Validate(SaveExamRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title)) return "Exam title is required.";
        if (request.QuestionCount is < 1 or > 500) return "Question count must be between 1 and 500.";
        if (request.DurationMinutes is < 1 or > 600) return "Duration must be between 1 and 600 minutes.";
        if (request.MarksPerQuestion <= 0 || request.MarksPerQuestion > 100) return "Marks per question must be greater than 0 and at most 100.";
        if (request.PassingPercentage is < 0 or > 100) return "Passing percentage must be between 0 and 100.";
        if (Clean(request.Subject).Length > 100) return "Subject must be 100 characters or fewer.";
        if (Clean(request.Difficulty).Length > 0 && RecordRules.ResolveDifficulty(request.Difficulty) is null)
            return "Difficulty must be Basic, Intermediate, Advanced, or empty for any difficulty.";
        if (request.AvailableFromUtc.HasValue && request.AvailableUntilUtc.HasValue &&
            request.AvailableUntilUtc <= request.AvailableFromUtc)
            return "The exam must close after it opens.";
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
        exam.Difficulty = Clean(request.Difficulty).Length == 0 ? "" : RecordRules.ResolveDifficulty(request.Difficulty)!;
        exam.AvailableFromUtc = AsUtc(request.AvailableFromUtc);
        exam.AvailableUntilUtc = AsUtc(request.AvailableUntilUtc);
    }

    private static DateTime? AsUtc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Local } v => v.ToUniversalTime(),
        { } v => DateTime.SpecifyKind(v, DateTimeKind.Utc)
    };

    private async Task<ExamDto> ToDtoAsync(Exam e) => new(
        e.Id, e.Title, e.QuestionCount, e.DurationMinutes, e.MarksPerQuestion, e.IsPublished,
        e.Subject, e.PassingPercentage, e.AccessCode,
        await db.ExamSessions.CountAsync(s => s.ExamId == e.Id),
        e.CreatedAtUtc, e.Difficulty, e.AvailableFromUtc, e.AvailableUntilUtc);
}
