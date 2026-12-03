using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[Route("api/sessions")]
public class ExamSessionsController(ExamDbContext db, AuditService audit, RollNumberQuestionRule rollRule) : ApiControllerBase
{
    // Network latency allowance for answers sent in the last moments of the exam.
    private static readonly TimeSpan AnswerGrace = TimeSpan.FromSeconds(5);
    private static readonly string[] Options = { "A", "B", "C", "D" };

    /// <summary>
    /// Starts an exam, or resumes the student's unfinished attempt (e.g. after a PC restart).
    /// One attempt per student per exam: a submitted attempt cannot be started again
    /// unless an administrator voids it.
    /// Later calls (answer, submit) identify the attempt by SessionId + RollNumber; no token is used.
    /// </summary>
    [HttpPost("start"), EnableRateLimiting("public")]
    public async Task<IActionResult> Start(StartExamRequest request)
    {
        var roll = Clean(request.RollNumber);
        var student = await db.Students.FirstOrDefaultAsync(s => s.RollNumber == roll && s.IsActive);
        if (student is null) return Fail(404, "No active student was found with this roll number.");

        var exam = await db.Exams.FirstOrDefaultAsync(e => e.Id == request.ExamId && e.IsPublished && e.DeletedAtUtc == null);
        if (exam is null) return Fail(404, "This exam is not available.");

        // Exam schedule: new attempts only inside the availability window (an attempt already
        // started may still be resumed until its own time runs out).
        var opensAt = exam.AvailableFromUtc;
        var closesAt = exam.AvailableUntilUtc;
        bool hasOpenAttempt = await db.ExamSessions.AnyAsync(s =>
            s.ExamId == exam.Id && s.StudentId == student.Id && s.Status == SessionStatus.InProgress);
        if (!hasOpenAttempt && opensAt.HasValue && DateTime.UtcNow < opensAt.Value)
            return Fail(403, $"This exam opens at {opensAt.Value.ToLocalTime():dd MMM yyyy HH:mm}.");
        if (!hasOpenAttempt && closesAt.HasValue && DateTime.UtcNow >= closesAt.Value)
            return Fail(403, "This exam has closed.");

        if (!string.IsNullOrEmpty(exam.AccessCode) &&
            !string.Equals(Clean(request.AccessCode), exam.AccessCode, StringComparison.OrdinalIgnoreCase))
        {
            audit.Record("Session.AccessDenied", $"Exam #{exam.Id}: wrong access code", student.RollNumber);
            await db.SaveChangesAsync();
            return Fail(403, "The exam access code is incorrect. Ask your invigilator for the code.");
        }

        await using var tx = await db.Database.BeginTransactionAsync();

        // Serialise starts for the same student + exam, so a double click cannot create two attempts.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"EXEC sp_getapplock @Resource = {"exam-start:" + exam.Id + ":" + student.Id}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000");

        var attempts = await db.ExamSessions
            .Where(s => s.ExamId == exam.Id && s.StudentId == student.Id && s.Status != SessionStatus.Voided)
            .OrderByDescending(s => s.Id)
            .ToListAsync();

        if (attempts.Any(s => SessionStatus.IsFinished(s.Status)))
            return Fail(409, "You have already submitted this exam.");

        var now = DateTime.UtcNow;

        // Attempts whose time ran out while the client was away are graded now.
        var expired = attempts.Where(s => s.EndsAtUtc <= now).ToList();
        foreach (var old in expired)
        {
            old.SubmittedAtUtc = old.EndsAtUtc;
            await SessionGrader.GradeAsync(db, old, exam, SessionStatus.AutoSubmitted);
        }

        var active = attempts.FirstOrDefault(s => s.EndsAtUtc > now);
        if (active is null && expired.Count > 0)
        {
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Fail(409, "Your time for this exam has ended. It was submitted automatically.");
        }

        bool resumed = active is not null;
        List<ExamQuestionDto> questions;
        List<SavedAnswerDto> saved = new();

        if (active is not null)
        {
            questions = await (
                from sq in db.ExamSessionQuestions
                join q in db.Questions on sq.QuestionId equals q.Id
                where sq.ExamSessionId == active.Id
                orderby sq.DisplayOrder
                select new ExamQuestionDto(q.Id, q.Text, q.OptionA, q.OptionB, q.OptionC, q.OptionD, sq.DisplayOrder))
                .ToListAsync();

            saved = await db.StudentAnswers
                .Where(a => a.ExamSessionId == active.Id)
                .Select(a => new SavedAnswerDto(a.QuestionId, a.SelectedOption))
                .ToListAsync();

            audit.Record("Session.Resume", $"Session #{active.Id}, exam #{exam.Id}", student.RollNumber);
        }
        else
        {
            // Which questions this student may get is decided here, on the server, from the roll number
            // stored in the database (e.g. roll numbers starting "26" -> Fundamentals of C++ only).
            bool restricted = rollRule.AppliesTo(student.RollNumber);
            var pool = rollRule.PoolFor(db, exam, student.RollNumber);

            // Random selection runs in SQL (ORDER BY NEWID()), not in memory.
            var selected = await pool
                .OrderBy(_ => Guid.NewGuid())
                .Take(exam.QuestionCount)
                .Select(q => new { q.Id, q.Text, q.OptionA, q.OptionB, q.OptionC, q.OptionD })
                .ToListAsync();

            if (selected.Count < exam.QuestionCount)
                return Fail(400, restricted
                    ? $"Not enough active {rollRule.PoolName} questions are available for this exam ({selected.Count} of {exam.QuestionCount}). Please inform your invigilator."
                    : "Not enough active questions are available for this exam. Please inform your invigilator.");

            active = new ExamSession
            {
                ExamId = exam.Id,
                StudentId = student.Id,
                StartedAtUtc = now,
                EndsAtUtc = now.AddMinutes(exam.DurationMinutes)
            };
            db.ExamSessions.Add(active);
            await db.SaveChangesAsync();

            db.ExamSessionQuestions.AddRange(selected.Select((q, index) => new ExamSessionQuestion
            {
                ExamSessionId = active.Id,
                QuestionId = q.Id,
                DisplayOrder = index + 1
            }));

            questions = selected
                .Select((q, index) => new ExamQuestionDto(q.Id, q.Text, q.OptionA, q.OptionB, q.OptionC, q.OptionD, index + 1))
                .ToList();

            audit.Record("Session.Start",
                $"Session #{active.Id}, exam #{exam.Id}" + (restricted ? $", questions from {rollRule.PoolName} only (roll number starts with {rollRule.RollPrefix})" : ""),
                student.RollNumber);
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return Ok(new StartExamResponse(active.Id, active.EndsAtUtc, questions,
            exam.Title, student.FullName, resumed, saved, DateTime.UtcNow, student.RollNumber));
    }

    [HttpPost("answer")]
    public async Task<IActionResult> SaveAnswer(SaveAnswerRequest request)
    {
        var session = await FindSessionAsync(request.SessionId, request.RollNumber);
        if (session is null) return Fail(404, SessionNotFound);
        if (session.Status != SessionStatus.InProgress) return Fail(409, "This exam has already been submitted.");
        if (DateTime.UtcNow > session.EndsAtUtc + AnswerGrace) return Fail(400, "Exam time has expired.");

        var option = Clean(request.SelectedOption).ToUpperInvariant();
        if (!Options.Contains(option)) return Fail(400, "Invalid option.");

        var belongsToSession = await db.ExamSessionQuestions.AnyAsync(q =>
            q.ExamSessionId == request.SessionId && q.QuestionId == request.QuestionId);
        if (!belongsToSession) return Fail(400, "This question is not part of this exam session.");

        var answer = await db.StudentAnswers.FirstOrDefaultAsync(a =>
            a.ExamSessionId == request.SessionId && a.QuestionId == request.QuestionId);
        if (answer is null)
            db.StudentAnswers.Add(new StudentAnswer
            {
                ExamSessionId = request.SessionId,
                QuestionId = request.QuestionId,
                SelectedOption = option,
                SavedAtUtc = DateTime.UtcNow
            });
        else
        {
            answer.SelectedOption = option;
            answer.SavedAtUtc = DateTime.UtcNow;
        }

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException) when (answer is null)
        {
            // Another request inserted this answer at the same moment (unique index on
            // session + question). Update that row instead of failing with a 500.
            db.ChangeTracker.Clear();
            var existing = await db.StudentAnswers.FirstAsync(a =>
                a.ExamSessionId == request.SessionId && a.QuestionId == request.QuestionId);
            existing.SelectedOption = option;
            existing.SavedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        return Ok(new { saved = true });
    }

    /// <summary>Grades and closes the session. Safe to retry: an already graded session returns its receipt (never its marks).</summary>
    [HttpPost("submit")]
    public async Task<IActionResult> Submit(SubmitExamRequest request)
    {
        var session = await FindSessionAsync(request.SessionId, request.RollNumber);
        if (session is null) return Fail(404, SessionNotFound);

        var exam = await db.Exams.FindAsync(session.ExamId);
        if (exam is null) return Fail(404, "Exam record not found.");

        if (session.Status == SessionStatus.InProgress)
        {
            var status = DateTime.UtcNow <= session.EndsAtUtc + AnswerGrace
                ? SessionStatus.Submitted
                : SessionStatus.AutoSubmitted;

            session.SubmittedAtUtc = DateTime.UtcNow;
            await SessionGrader.GradeAsync(db, session, exam, status);

            var rollNumber = await db.Students.Where(s => s.Id == session.StudentId)
                .Select(s => s.RollNumber).FirstOrDefaultAsync();
            audit.Record("Session.Submit", $"Session #{session.Id}, exam #{exam.Id}, {session.CorrectAnswers}/{session.TotalQuestions}", rollNumber);
            await db.SaveChangesAsync();
        }
        else if (!SessionStatus.IsFinished(session.Status))
        {
            return Fail(409, "This exam attempt is no longer active.");
        }

        // Receipt only: the student's PC never receives marks (see SubmitExamResponse).
        var sessionQuestions = db.ExamSessionQuestions.Where(x => x.ExamSessionId == session.Id).Select(x => x.QuestionId);
        int total = session.TotalQuestions ?? await sessionQuestions.CountAsync();
        int answered = await db.StudentAnswers
            .CountAsync(a => a.ExamSessionId == session.Id && sessionQuestions.Contains(a.QuestionId));
        return Ok(new SubmitExamResponse(session.Id, session.Status, answered, total, session.SubmittedAtUtc));
    }

    private const string SessionNotFound =
        "This exam session was not found for this roll number. Please sign in again.";

    /// <summary>Finds an exam attempt by its id and the roll number of the student who owns it.</summary>
    private async Task<ExamSession?> FindSessionAsync(int sessionId, string? rollNumber)
    {
        var roll = Clean(rollNumber);
        if (roll.Length == 0) return null;

        return await (
            from s in db.ExamSessions
            join st in db.Students on s.StudentId equals st.Id
            where s.Id == sessionId && st.RollNumber == roll
            select s)
            .FirstOrDefaultAsync();
    }
}
