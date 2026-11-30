
using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[ApiController]
[Route("api/exams")]
public class ExamsController(ExamDbContext db) : ControllerBase
{
    // GET: api/exams
    // Get all exams
    [HttpGet]
    public async Task<IEnumerable<ExamDto>> Get()
    {
        return await db.Exams
            .OrderByDescending(e => e.Id)
            .Select(e => new ExamDto(
                e.Id,
                e.Title,
                e.QuestionCount,
                e.DurationMinutes,
                e.MarksPerQuestion,
                e.IsPublished
            ))
            .ToListAsync();
    }

    // POST: api/exams
    // Create a new exam
    [HttpPost]
    public async Task<IActionResult> Create(SaveExamRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title) ||
            request.QuestionCount < 1 ||
            request.DurationMinutes < 1 ||
            request.MarksPerQuestion <= 0)
        {
            return BadRequest("Enter valid exam settings.");
        }

        var exam = new Exam
        {
            Title = request.Title.Trim(),
            QuestionCount = request.QuestionCount,
            DurationMinutes = request.DurationMinutes,
            MarksPerQuestion = request.MarksPerQuestion
        };

        db.Exams.Add(exam);

        await db.SaveChangesAsync();

        return Ok(new ExamDto(
            exam.Id,
            exam.Title,
            exam.QuestionCount,
            exam.DurationMinutes,
            exam.MarksPerQuestion,
            exam.IsPublished
        ));
    }

    // POST: api/exams/{id}/publish
    // Publish an exam
    [HttpPost("{id:int}/publish")]
    public async Task<IActionResult> Publish(int id)
    {
        var exam = await db.Exams.FindAsync(id);

        if (exam is null)
            return NotFound("Exam not found.");

        if (await db.Questions.CountAsync(q => q.IsActive) < exam.QuestionCount)
            return BadRequest("The question bank does not contain enough active questions.");

        exam.IsPublished = true;

        await db.SaveChangesAsync();

        return NoContent();
    }

    // POST: api/exams/start
    // Start an exam for a student
    [HttpPost("start")]
    public async Task<IActionResult> Start(StartExamRequest request)
    {
        // 1. Find the exam
        var exam = await db.Exams.FindAsync(request.ExamId);

        if (exam is null)
            return NotFound("Exam not found.");

        if (!exam.IsPublished)
            return BadRequest("This exam is not published.");

        // 2. Find the student
        var student = await db.Students.FindAsync(request.StudentId);

        if (student is null || !student.IsActive)
            return BadRequest("Student not found or inactive.");

        // 3. Randomly select active questions
        var questions = await db.Questions
            .Where(q => q.IsActive)
            .OrderBy(q => Guid.NewGuid())
            .Take(exam.QuestionCount)
            .ToListAsync();

        if (questions.Count < exam.QuestionCount)
            return BadRequest("Not enough active questions available.");

        // 4. Create a new exam session
        var startTime = DateTime.UtcNow;
        var endTime = startTime.AddMinutes(exam.DurationMinutes);

        var session = new ExamSession
        {
            ExamId = exam.Id,
            StudentId = student.Id,
            StartedAtUtc = startTime,
            EndsAtUtc = endTime,
            Status = "InProgress"
        };

        db.ExamSessions.Add(session);

        // Save the session first to generate its ID
        await db.SaveChangesAsync();

        // 5. Save selected questions in the session
        for (int i = 0; i < questions.Count; i++)
        {
            var sessionQuestion = new ExamSessionQuestion
            {
                ExamSessionId = session.Id,
                QuestionId = questions[i].Id,
                DisplayOrder = i + 1
            };

            db.ExamSessionQuestions.Add(sessionQuestion);
        }

        await db.SaveChangesAsync();

        // 6. Prepare questions without correct answers
        var questionDtos = questions
            .Select((q, index) => new ExamQuestionDto(
                q.Id,
                q.Text,
                q.OptionA,
                q.OptionB,
                q.OptionC,
                q.OptionD,
                index + 1
            ))
            .ToList();

        // 7. Return exam session details
        return Ok(new StartExamResponse(
            session.Id,
            session.EndsAtUtc,
            questionDtos
        ));
    }
}
