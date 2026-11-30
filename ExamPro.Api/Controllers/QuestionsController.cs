using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Security;
using ExamPro.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[Route("api/questions"), AdminOnly]
public class QuestionsController(ExamDbContext db, AuditService audit) : ApiControllerBase
{
    private static readonly string[] Options = { "A", "B", "C", "D" };
    private static readonly string[] Difficulties = { "Basic", "Intermediate", "Advanced" };

    /// <summary>Question bank for administrators (includes the correct option).</summary>
    [HttpGet]
    public async Task<IEnumerable<QuestionAdminDto>> Get(
        [FromQuery] bool includeInactive = false,
        [FromQuery] string? subject = null,
        [FromQuery] string? search = null)
    {
        var query = db.Questions.AsNoTracking();
        if (!includeInactive) query = query.Where(q => q.IsActive);
        if (!string.IsNullOrWhiteSpace(subject)) query = query.Where(q => q.Subject == subject.Trim());
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(q => q.Text.Contains(term) || q.Topic.Contains(term));
        }

        return await query
            .OrderByDescending(q => q.Id)
            .Select(q => new QuestionAdminDto(q.Id, q.Text, q.OptionA, q.OptionB, q.OptionC, q.OptionD,
                q.CorrectOption, q.Subject, q.Topic, q.Difficulty, q.IsActive))
            .ToListAsync();
    }

    [HttpGet("subjects")]
    public async Task<IEnumerable<string>> Subjects() =>
        await db.Questions.Where(q => q.IsActive && q.Subject != "")
            .Select(q => q.Subject).Distinct().OrderBy(s => s).ToListAsync();

    [HttpPost]
    public async Task<IActionResult> Create(SaveQuestionRequest request)
    {
        var (question, error) = Build(request.Text, request.OptionA, request.OptionB, request.OptionC, request.OptionD,
            request.CorrectOption, request.Subject, request.Topic, request.Difficulty);
        if (error != null) return Fail(400, error);

        db.Questions.Add(question!);
        await db.SaveChangesAsync();
        audit.Record("Question.Create", $"#{question!.Id} [{question.Subject}] {Short(question.Text)}");
        await db.SaveChangesAsync();

        return Ok(new { question.Id });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, SaveQuestionRequest request)
    {
        var question = await db.Questions.FindAsync(id);
        if (question is null) return Fail(404, "Question not found.");

        var (updated, error) = Build(request.Text, request.OptionA, request.OptionB, request.OptionC, request.OptionD,
            request.CorrectOption, request.Subject, request.Topic, request.Difficulty);
        if (error != null) return Fail(400, error);

        question.Text = updated!.Text;
        question.OptionA = updated.OptionA;
        question.OptionB = updated.OptionB;
        question.OptionC = updated.OptionC;
        question.OptionD = updated.OptionD;
        question.CorrectOption = updated.CorrectOption;
        question.Subject = updated.Subject;
        question.Topic = updated.Topic;
        question.Difficulty = updated.Difficulty;

        audit.Record("Question.Update", $"#{question.Id} {Short(question.Text)}");
        await db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Import up to 1000 questions in one all-or-nothing request.</summary>
    [HttpPost("bulk")]
    public async Task<IActionResult> BulkImport(List<BulkQuestionRequest> requests)
    {
        if (requests == null || requests.Count == 0)
            return Fail(400, "No questions were provided.");

        if (requests.Count > 1000)
            return Fail(400, "Maximum 1000 questions can be imported at once.");

        var questions = new List<Question>(requests.Count);

        for (int i = 0; i < requests.Count; i++)
        {
            var r = requests[i];
            var (question, error) = Build(r.Text, r.OptionA, r.OptionB, r.OptionC, r.OptionD,
                r.CorrectOption, r.Subject, r.Topic, r.Difficulty);
            if (error != null) return Fail(400, $"Question {i + 1}: {error}");
            questions.Add(question!);
        }

        // SaveChanges runs the whole insert in one transaction.
        db.Questions.AddRange(questions);
        audit.Record("Question.BulkImport", $"{questions.Count} question(s) imported");
        await db.SaveChangesAsync();

        return Ok(new
        {
            success = true,
            message = "Questions imported successfully.",
            totalImported = questions.Count
        });
    }

    [HttpDelete("{id:int}")]
    public Task<IActionResult> Deactivate(int id) => SetActive(id, false);

    [HttpPost("{id:int}/activate")]
    public Task<IActionResult> Activate(int id) => SetActive(id, true);

    private async Task<IActionResult> SetActive(int id, bool active)
    {
        var question = await db.Questions.FindAsync(id);
        if (question is null) return Fail(404, "Question not found.");

        question.IsActive = active;
        audit.Record(active ? "Question.Activate" : "Question.Deactivate", $"#{question.Id}");
        await db.SaveChangesAsync();
        return NoContent();
    }

    private static (Question? Question, string? Error) Build(
        string? text, string? a, string? b, string? c, string? d,
        string? correctOption, string? subject, string? topic, string? difficulty)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (null, "Question text is required.");

        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b) ||
            string.IsNullOrWhiteSpace(c) || string.IsNullOrWhiteSpace(d))
            return (null, "All four options (A, B, C, D) are required.");

        var correct = Clean(correctOption).ToUpperInvariant();
        if (!Options.Contains(correct))
            return (null, "Correct option must be A, B, C, or D.");

        // Normalise to the canonical spelling.
        var level = Difficulties.FirstOrDefault(x => x.Equals(
            string.IsNullOrWhiteSpace(difficulty) ? "Basic" : difficulty.Trim(),
            StringComparison.OrdinalIgnoreCase));
        if (level is null)
            return (null, "Difficulty must be Basic, Intermediate, or Advanced.");

        return (new Question
        {
            Text = text.Trim(),
            OptionA = a.Trim(),
            OptionB = b.Trim(),
            OptionC = c.Trim(),
            OptionD = d.Trim(),
            CorrectOption = correct,
            Subject = Clean(subject),
            Topic = Clean(topic),
            Difficulty = level,
            IsActive = true
        }, null);
    }

    private static string Short(string text) => text.Length <= 80 ? text : text[..80] + "…";
}
