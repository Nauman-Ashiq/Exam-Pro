using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[ApiController]
[Route("api/sessions")]
public class ExamSessionsController(ExamDbContext db) : ControllerBase
{
    [HttpPost("start")]
    public async Task<IActionResult> Start(StartExamRequest request)
    {
        var exam = await db.Exams.FirstOrDefaultAsync(e => e.Id == request.ExamId && e.IsPublished);
        var student = await db.Students.FirstOrDefaultAsync(s => s.Id == request.StudentId && s.IsActive);
        if (exam is null || student is null) return NotFound("Published exam or active student not found.");

        var pool = await db.Questions.Where(q => q.IsActive).ToListAsync();
        if (pool.Count < exam.QuestionCount) return BadRequest("Not enough active questions.");

        var selected = pool.OrderBy(_ => Guid.NewGuid()).Take(exam.QuestionCount).ToList();
        var session = new ExamSession
        {
            ExamId = exam.Id, StudentId = student.Id,
            StartedAtUtc = DateTime.UtcNow,
            EndsAtUtc = DateTime.UtcNow.AddMinutes(exam.DurationMinutes)
        };
        db.ExamSessions.Add(session);
        await db.SaveChangesAsync();

        var sessionQuestions = selected.Select((q, index) => new ExamSessionQuestion
        {
            ExamSessionId = session.Id, QuestionId = q.Id, DisplayOrder = index + 1
        }).ToList();
        db.ExamSessionQuestions.AddRange(sessionQuestions);
        await db.SaveChangesAsync();

        var response = selected.Select((q, index) => new ExamQuestionDto(
            q.Id, q.Text, q.OptionA, q.OptionB, q.OptionC, q.OptionD, index + 1)).ToList();

        return Ok(new StartExamResponse(session.Id, session.EndsAtUtc, response));
    }

    [HttpPost("answer")]
    public async Task<IActionResult> SaveAnswer(SaveAnswerRequest request)
    {
        var session = await db.ExamSessions.FirstOrDefaultAsync(s =>
            s.Id == request.SessionId && s.Status == "InProgress");
        if (session is null) return NotFound("Active exam session not found.");
        if (DateTime.UtcNow > session.EndsAtUtc) return BadRequest("Exam time has expired.");

        var option = (request.SelectedOption ?? "").Trim().ToUpperInvariant();
        if (!new[] { "A", "B", "C", "D" }.Contains(option)) return BadRequest("Invalid option.");
        var belongsToSession = await db.ExamSessionQuestions.AnyAsync(q =>
            q.ExamSessionId == request.SessionId && q.QuestionId == request.QuestionId);
        if (!belongsToSession) return BadRequest("This question is not part of this exam session.");

        var answer = await db.StudentAnswers.FirstOrDefaultAsync(a =>
            a.ExamSessionId == request.SessionId && a.QuestionId == request.QuestionId);
        if (answer is null)
            db.StudentAnswers.Add(new StudentAnswer
            {
                ExamSessionId = request.SessionId, QuestionId = request.QuestionId,
                SelectedOption = option, SavedAtUtc = DateTime.UtcNow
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

    [HttpPost("submit")]
    public async Task<IActionResult> Submit(SubmitExamRequest request)
    {
        var session = await db.ExamSessions.FirstOrDefaultAsync(s => s.Id == request.SessionId);
        if (session is null) return NotFound();
        if (session.Status != "InProgress") return Conflict("This exam has already been submitted.");

        var exam = await db.Exams.FindAsync(session.ExamId);
        if (exam is null) return NotFound("Exam record not found.");

        var questionIds = await db.ExamSessionQuestions
            .Where(x => x.ExamSessionId == session.Id).Select(x => x.QuestionId).ToListAsync();
        var answers = await db.StudentAnswers.Where(a => a.ExamSessionId == session.Id).ToListAsync();
        var questions = await db.Questions.Where(q => questionIds.Contains(q.Id)).ToListAsync();

        var correct = answers.Count(a => questions.Any(q =>
            q.Id == a.QuestionId && q.CorrectOption == a.SelectedOption));

        session.Score = correct * exam.MarksPerQuestion;
        session.Status = "Submitted";
        session.SubmittedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();

        return Ok(new
        {
            sessionId = session.Id,
            correctAnswers = correct,
            totalQuestions = questionIds.Count,
            score = session.Score
        });
    }
}
