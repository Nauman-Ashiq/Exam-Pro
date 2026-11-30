
using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[ApiController]
[Route("api/questions")]
public class QuestionsController(ExamDbContext db) : ControllerBase
{
    // Get all active questions (without correct answers)
    [HttpGet]
    public async Task<IEnumerable<QuestionDto>> Get()
    {
        return await db.Questions
            .Where(q => q.IsActive)
            .OrderByDescending(q => q.Id)
            .Select(q => new QuestionDto(
                q.Id,
                q.Text,
                q.OptionA,
                q.OptionB,
                q.OptionC,
                q.OptionD,
                q.Subject,
                q.Topic,
                q.Difficulty
            ))
            .ToListAsync();
    }

    // Add one question
    [HttpPost]
    public async Task<IActionResult> Create(SaveQuestionRequest request)
    {
        var correct = (request.CorrectOption ?? "")
            .Trim()
            .ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(request.Text) ||
            !new[] { "A", "B", "C", "D" }.Contains(correct))
        {
            return BadRequest(
                "Question text and correct option A, B, C, or D are required."
            );
        }

        var question = new Question
        {
            Text = request.Text.Trim(),
            OptionA = request.OptionA,
            OptionB = request.OptionB,
            OptionC = request.OptionC,
            OptionD = request.OptionD,
            CorrectOption = correct,
            Subject = request.Subject ?? "",
            Topic = request.Topic ?? "",
            Difficulty = "Basic"
        };

        db.Questions.Add(question);
        await db.SaveChangesAsync();

        return Ok(new { question.Id });
    }

    // Import multiple questions in one request
    [HttpPost("bulk")]
    public async Task<IActionResult> BulkImport(
        List<BulkQuestionRequest> requests)
    {
        if (requests == null || requests.Count == 0)
            return BadRequest("No questions were provided.");

        if (requests.Count > 1000)
            return BadRequest("Maximum 1000 questions can be imported at once.");

        var questions = new List<Question>();

        foreach (var request in requests)
        {
            var correct = (request.CorrectOption ?? "")
                .Trim()
                .ToUpperInvariant();

            var difficulty = (request.Difficulty ?? "Basic")
                .Trim();

            if (string.IsNullOrWhiteSpace(request.Text) ||
                string.IsNullOrWhiteSpace(request.OptionA) ||
                string.IsNullOrWhiteSpace(request.OptionB) ||
                string.IsNullOrWhiteSpace(request.OptionC) ||
                string.IsNullOrWhiteSpace(request.OptionD))
            {
                return BadRequest("Every question must have question text and all four options.");
            }

            if (!new[] { "A", "B", "C", "D" }.Contains(correct))
                return BadRequest("CorrectOption must be A, B, C, or D.");

            if (!new[] { "Basic", "Intermediate", "Advanced" }
                .Contains(difficulty, StringComparer.OrdinalIgnoreCase))
            {
                return BadRequest(
                    "Difficulty must be Basic, Intermediate, or Advanced."
                );
            }

            questions.Add(new Question
            {
                Text = request.Text.Trim(),
                OptionA = request.OptionA.Trim(),
                OptionB = request.OptionB.Trim(),
                OptionC = request.OptionC.Trim(),
                OptionD = request.OptionD.Trim(),
                CorrectOption = correct,
                Subject = request.Subject?.Trim() ?? "",
                Topic = request.Topic?.Trim() ?? "",
                Difficulty = difficulty,
                IsActive = true
            });
        }

        await using var transaction =
            await db.Database.BeginTransactionAsync();

        db.Questions.AddRange(questions);
        await db.SaveChangesAsync();

        await transaction.CommitAsync();

        return Ok(new
        {
            success = true,
            message = "Questions imported successfully.",
            totalImported = questions.Count
        });
    }

    // Deactivate a question
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Deactivate(int id)
    {
        var question = await db.Questions.FindAsync(id);

        if (question is null)
            return NotFound();

        question.IsActive = false;

        await db.SaveChangesAsync();

        return NoContent();
    }
}

// Request model for bulk question import
public class BulkQuestionRequest
{
    public string Text { get; set; } = "";
    public string OptionA { get; set; } = "";
    public string OptionB { get; set; } = "";
    public string OptionC { get; set; } = "";
    public string OptionD { get; set; } = "";
    public string CorrectOption { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Topic { get; set; } = "";
    public string Difficulty { get; set; } = "Basic";
}
