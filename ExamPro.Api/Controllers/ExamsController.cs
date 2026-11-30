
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

    // Starting an exam is handled by POST api/sessions/start (ExamSessionsController).
}
