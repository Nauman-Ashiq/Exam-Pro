using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Security;
using ExamPro.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[Route("api/results")]
public class ResultsController(ExamDbContext db, AuditService audit) : ApiControllerBase
{
    // Member-initialised (not a positional record) so EF Core can translate filters applied after the projection.
    public sealed class ResultRow
    {
        public int SessionId { get; init; }
        public int ExamId { get; init; }
        public string ExamTitle { get; init; } = "";
        public int StudentId { get; init; }
        public string StudentName { get; init; } = "";
        public string RollNumber { get; init; } = "";
        public string Status { get; init; } = "";
        public DateTime StartedAtUtc { get; init; }
        public DateTime? SubmittedAtUtc { get; init; }
        public int? CorrectAnswers { get; init; }
        public int? TotalQuestions { get; init; }
        public decimal? Score { get; init; }
        public decimal MarksPerQuestion { get; init; }
        public decimal PassingPercentage { get; init; }
    }

    [HttpGet]
    public async Task<IEnumerable<ResultDto>> Get(
        [FromQuery] int? examId = null,
        [FromQuery] bool includeVoided = false,
        [FromQuery] string? rollNumber = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null)
    {
        // Make sure attempts whose time ran out show their final result.
        await SessionGrader.FinalizeExpiredAsync(db);

        var query = Query(db);
        if (examId.HasValue) query = query.Where(r => r.ExamId == examId.Value);
        if (!includeVoided) query = query.Where(r => r.Status != SessionStatus.Voided);
        if (!string.IsNullOrWhiteSpace(rollNumber)) query = query.Where(r => r.RollNumber == rollNumber.Trim());
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(r => r.StudentName.Contains(term) || r.RollNumber.Contains(term) || r.ExamTitle.Contains(term));
        }
        // Date filters apply to when the attempt started.
        if (fromUtc.HasValue) query = query.Where(r => r.StartedAtUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(r => r.StartedAtUtc < toUtc.Value);

        return Finish(await query.OrderByDescending(r => r.SessionId).ToListAsync());
    }

    /// <summary>
    /// Voids an attempt so the student can sit the exam again. Nothing is deleted:
    /// the attempt, its answers and its score stay in the database marked "Voided".
    /// </summary>
    [HttpPost("{sessionId:int}/void")]
    public async Task<IActionResult> Void(int sessionId)
    {
        var session = await db.ExamSessions.FindAsync(sessionId);
        if (session is null) return Fail(404, "Exam attempt not found.");
        if (session.Status == SessionStatus.Voided) return NoContent();

        var previous = session.Status;
        session.Status = SessionStatus.Voided;
        // A voided attempt is no longer InProgress, so an open exam window can no longer save or submit.
        audit.Record("Result.Void", $"Session #{session.Id} (was {previous}), exam #{session.ExamId}, student #{session.StudentId}");
        await db.SaveChangesAsync();
        return NoContent();
    }

    internal static IQueryable<ResultRow> Query(ExamDbContext db) =>
        from s in db.ExamSessions
        join e in db.Exams on s.ExamId equals e.Id
        join st in db.Students on s.StudentId equals st.Id
        select new ResultRow
        {
            SessionId = s.Id, ExamId = e.Id, ExamTitle = e.DeletedAtUtc == null ? e.Title : e.Title + " (deleted)",
            StudentId = st.Id, StudentName = st.FullName, RollNumber = st.RollNumber,
            Status = s.Status, StartedAtUtc = s.StartedAtUtc, SubmittedAtUtc = s.SubmittedAtUtc,
            CorrectAnswers = s.CorrectAnswers, TotalQuestions = s.TotalQuestions, Score = s.Score,
            MarksPerQuestion = e.MarksPerQuestion, PassingPercentage = e.PassingPercentage
        };

    internal static List<ResultDto> Finish(IEnumerable<ResultRow> rows) => rows.Select(r =>
    {
        int total = r.TotalQuestions ?? 0;
        int correct = r.CorrectAnswers ?? 0;
        bool graded = SessionStatus.IsFinished(r.Status);
        decimal pct = total == 0 ? 0 : Math.Round(correct * 100m / total, 2);
        return new ResultDto(r.SessionId, r.ExamId, r.ExamTitle, r.StudentId, r.StudentName, r.RollNumber,
            r.Status, r.StartedAtUtc, r.SubmittedAtUtc, correct, total, r.Score ?? 0, total * r.MarksPerQuestion,
            pct, graded ? pct >= r.PassingPercentage : null);
    }).ToList();
}
