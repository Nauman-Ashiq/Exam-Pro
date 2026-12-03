using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[Route("api/questions")]
public class QuestionsController(ExamDbContext db, AuditService audit) : ApiControllerBase
{
    /// <summary>Question bank for administrators (includes the correct option and explanation).</summary>
    [HttpGet]
    public async Task<IEnumerable<QuestionAdminDto>> Get(
        [FromQuery] bool includeInactive = false,
        [FromQuery] string? subject = null,
        [FromQuery] string? search = null,
        [FromQuery] string? difficulty = null,
        [FromQuery] string? category = null,
        [FromQuery] DateTime? createdFromUtc = null,
        [FromQuery] DateTime? createdToUtc = null)
    {
        var query = db.Questions.AsNoTracking();
        if (!includeInactive) query = query.Where(q => q.IsActive);
        if (!string.IsNullOrWhiteSpace(subject)) query = query.Where(q => q.Subject == subject.Trim());
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(q => q.Topic == category.Trim());
        if (!string.IsNullOrWhiteSpace(difficulty))
        {
            var level = RecordRules.ResolveDifficulty(difficulty) ?? difficulty.Trim();
            query = query.Where(q => q.Difficulty == level);
        }
        if (createdFromUtc.HasValue) query = query.Where(q => q.CreatedAtUtc >= createdFromUtc.Value);
        if (createdToUtc.HasValue) query = query.Where(q => q.CreatedAtUtc < createdToUtc.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(q => q.Text.Contains(term) || q.Topic.Contains(term));
        }

        return await query
            .OrderByDescending(q => q.Id)
            .Select(q => new QuestionAdminDto(q.Id, q.Text, q.OptionA, q.OptionB, q.OptionC, q.OptionD,
                q.CorrectOption, q.Subject, q.Topic, q.Difficulty, q.IsActive, q.Explanation, q.CreatedAtUtc))
            .ToListAsync();
    }

    [HttpGet("subjects")]
    public async Task<IEnumerable<string>> Subjects() =>
        await db.Questions.Where(q => q.IsActive && q.Subject != "")
            .Select(q => q.Subject).Distinct().OrderBy(s => s).ToListAsync();

    [HttpPost]
    public async Task<IActionResult> Create(SaveQuestionRequest request)
    {
        var (question, errors) = Build(request);
        if (question is null) return Fail(400, string.Join(" ", errors));

        var duplicate = await FindDuplicateAsync(question, null);
        if (duplicate != null) return Fail(409, $"This question is already in the bank (question #{duplicate}).");

        question.CreatedAtUtc = DateTime.UtcNow;
        db.Questions.Add(question);
        await db.SaveChangesAsync();
        audit.Record("Question.Create", $"#{question.Id} [{question.Subject}] {Short(question.Text)}");
        await db.SaveChangesAsync();

        return Ok(new { question.Id });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, SaveQuestionRequest request)
    {
        var question = await db.Questions.FindAsync(id);
        if (question is null) return Fail(404, "Question not found.");

        var (updated, errors) = Build(request);
        if (updated is null) return Fail(400, string.Join(" ", errors));

        var duplicate = await FindDuplicateAsync(updated, id);
        if (duplicate != null) return Fail(409, $"Another question with the same text already exists in this subject (question #{duplicate}).");

        question.Text = updated.Text;
        question.OptionA = updated.OptionA;
        question.OptionB = updated.OptionB;
        question.OptionC = updated.OptionC;
        question.OptionD = updated.OptionD;
        question.CorrectOption = updated.CorrectOption;
        question.Subject = updated.Subject;
        question.Topic = updated.Topic;
        question.Difficulty = updated.Difficulty;
        question.Explanation = updated.Explanation;

        audit.Record("Question.Update", $"#{question.Id} {Short(question.Text)}");
        await db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>
    /// Legacy all-or-nothing JSON import (kept for compatibility). The admin console uses the
    /// Import Center (api/import), which previews rows, detects duplicates and keeps a history.
    /// </summary>
    [HttpPost("bulk")]
    public async Task<IActionResult> BulkImport(List<BulkQuestionRequest> requests)
    {
        if (requests == null || requests.Count == 0) return Fail(400, "No questions were provided.");
        if (requests.Count > 1000) return Fail(400, "Maximum 1000 questions can be imported at once.");

        var questions = new List<Question>(requests.Count);
        var now = DateTime.UtcNow;
        for (int i = 0; i < requests.Count; i++)
        {
            var r = requests[i];
            var (question, errors) = RecordRules.BuildQuestion(new RecordRules.QuestionInput(
                r.Text, r.OptionA, r.OptionB, r.OptionC, r.OptionD, r.CorrectOption, r.Subject, r.Topic, r.Difficulty));
            if (question is null) return Fail(400, $"Question {i + 1}: {string.Join(" ", errors)}");
            question.CreatedAtUtc = now;
            questions.Add(question);
        }

        db.Questions.AddRange(questions);
        audit.Record("Question.BulkImport", $"{questions.Count} question(s) imported");
        await db.SaveChangesAsync();

        return Ok(new { success = true, message = "Questions imported successfully.", totalImported = questions.Count });
    }

    [HttpDelete("{id:int}")]
    public Task<IActionResult> Deactivate(int id) => SetActive(id, false);

    [HttpPost("{id:int}/activate")]
    public Task<IActionResult> Activate(int id) => SetActive(id, true);

    /// <summary>
    /// Permanently deletes a question. Refused when any exam attempt used it, so past results
    /// stay complete; deactivate those questions instead.
    /// </summary>
    [HttpDelete("{id:int}/permanent")]
    public async Task<IActionResult> DeletePermanently(int id)
    {
        var question = await db.Questions.FindAsync(id);
        if (question is null) return Fail(404, "Question not found.");

        int uses = await db.ExamSessionQuestions.CountAsync(x => x.QuestionId == id);
        if (uses > 0)
            return Fail(409, $"Question #{id} was used in {uses} exam attempt(s), so it cannot be deleted. Deactivate it instead.");

        db.Questions.Remove(question);
        audit.Record("Question.Delete", $"#{question.Id} [{question.Subject}] {Short(question.Text)}");
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("bulk/deactivate")]
    public Task<IActionResult> BulkDeactivate(BulkIdsRequest request) => BulkSetActive(request, false);

    [HttpPost("bulk/activate")]
    public Task<IActionResult> BulkActivate(BulkIdsRequest request) => BulkSetActive(request, true);

    /// <summary>Deletes the selected questions that no exam attempt used; the others are skipped and reported.</summary>
    [HttpPost("bulk/delete")]
    public async Task<IActionResult> BulkDelete(BulkIdsRequest request)
    {
        var ids = StudentsController.Ids(request);
        if (ids.Count == 0) return Fail(400, "Select at least one question.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var used = await db.ExamSessionQuestions.Where(x => ids.Contains(x.QuestionId)).Select(x => x.QuestionId).Distinct().ToListAsync();
        var deletable = ids.Except(used).ToList();
        int deleted = await db.Questions.Where(q => deletable.Contains(q.Id)).ExecuteDeleteAsync();

        var messages = new List<string>();
        if (used.Count > 0)
            messages.Add($"{used.Count} question(s) were used in exam attempts and were not deleted (deactivate them instead).");
        audit.Record("Question.BulkDelete", $"{deleted} deleted, {used.Count} kept (used in attempts)");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new BulkResultDto(ids.Count, deleted, ids.Count - deleted, messages));
    }

    // ------------------------------------------------------------------ Clear entire question bank

    public const string ClearDeactivateAll = "DeactivateAll";
    public const string ClearDeleteUnused = "DeleteUnused";

    /// <summary>Questions referenced by any exam attempt (assigned to it, or answered in it).</summary>
    private IQueryable<int> UsedQuestionIds() =>
        db.ExamSessionQuestions.Select(x => x.QuestionId)
            .Union(db.StudentAnswers.Select(a => a.QuestionId));

    /// <summary>Counts over the whole bank, shown before clearing it.</summary>
    [HttpGet("bank-summary")]
    public async Task<QuestionBankSummaryDto> BankSummary()
    {
        var used = UsedQuestionIds();
        int total = await db.Questions.CountAsync();
        int active = await db.Questions.CountAsync(q => q.IsActive);
        int usedCount = await db.Questions.CountAsync(q => used.Contains(q.Id));
        return new QuestionBankSummaryDto(total, active, total - active, usedCount, total - usedCount,
            await db.Exams.CountAsync(e => e.IsPublished));
    }

    /// <summary>
    /// Clears the ENTIRE question bank (every question in the database, not a page or a selection).
    /// DeactivateAll: all active questions are deactivated; nothing is deleted.
    /// DeleteUnused: questions never used by an exam attempt are permanently deleted; questions used by
    /// attempts are never deleted — they are deactivated instead, so results and history stay complete.
    /// Runs in one transaction and is recorded in the audit log.
    /// </summary>
    [HttpPost("clear")]
    public async Task<IActionResult> ClearBank(ClearQuestionBankRequest request)
    {
        var mode = Clean(request.Mode);
        if (mode != ClearDeactivateAll && mode != ClearDeleteUnused)
            return Fail(400, $"Mode must be {ClearDeactivateAll} or {ClearDeleteUnused}.");
        if (!request.Confirm)
            return Fail(400, "Clearing the question bank must be confirmed (confirm = true).");

        await using var tx = await db.Database.BeginTransactionAsync();
        // Block question imports (and a second clear from another PC) until this transaction ends.
        await db.Database.ExecuteSqlRawAsync(
            "EXEC sp_getapplock @Resource = 'import:Questions', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 60000");

        var used = UsedQuestionIds();
        int totalBefore = await db.Questions.CountAsync();
        int deleted = 0, deactivated, skipped;
        var messages = new List<string>();

        if (mode == ClearDeactivateAll)
        {
            deactivated = await db.Questions.Where(q => q.IsActive)
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.IsActive, false));
            skipped = totalBefore - deactivated;
            if (skipped > 0) messages.Add($"{skipped} question(s) were already inactive.");
        }
        else
        {
            // Used questions: never deleted, only deactivated.
            deactivated = await db.Questions.Where(q => q.IsActive && used.Contains(q.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.IsActive, false));
            deleted = await db.Questions.Where(q => !used.Contains(q.Id)).ExecuteDeleteAsync();
            skipped = totalBefore - deleted - deactivated;
            int kept = totalBefore - deleted;
            if (kept > 0)
                messages.Add($"{kept} question(s) used by previous exam attempts were kept (inactive) so results stay complete.");
        }

        int remaining = totalBefore - deleted;
        int activeAfter = await db.Questions.CountAsync(q => q.IsActive);
        int published = await db.Exams.CountAsync(e => e.IsPublished);
        if (activeAfter == 0 && published > 0)
            messages.Add($"{published} published exam(s) now have no active questions; students cannot start them until questions are added or activated.");

        audit.Record("Question.ClearBank",
            $"{mode}: {totalBefore} question(s) before; {deleted} deleted, {deactivated} deactivated, {skipped} skipped; {remaining} remain");
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return Ok(new ClearQuestionBankResultDto(mode, totalBefore, deleted, deactivated, skipped, remaining, messages));
    }

    /// <summary>
    /// Sets the difficulty of the selected questions (by id, or by subject + categories) in one
    /// statement and transaction, with one audit entry. Attempts already started keep their questions;
    /// exams that filter by difficulty draw from the new levels for students who start afterwards.
    /// </summary>
    [HttpPost("bulk/difficulty")]
    public async Task<IActionResult> BulkSetDifficulty(BulkDifficultyRequest request)
    {
        var level = RecordRules.ResolveDifficulty(request.Difficulty);
        if (level is null || Clean(request.Difficulty).Length == 0)
            return Fail(400, "Difficulty must be Basic, Intermediate or Advanced (Easy, Normal and Hard are also accepted).");

        IQueryable<Question> target;
        string scope;
        var ids = (request.Ids ?? new List<int>()).Distinct().ToList();
        if (ids.Count > 0)
        {
            target = db.Questions.Where(q => ids.Contains(q.Id));
            scope = $"{ids.Count} selected question(s)";
        }
        else if (request.Subject != null && request.Categories is { Count: > 0 })
        {
            var subject = Clean(request.Subject) == DataController.NoneLabel ? "" : Clean(request.Subject);
            var categories = request.Categories.Select(c => Clean(c) == DataController.NoneLabel ? "" : Clean(c)).Distinct().ToList();
            target = db.Questions.Where(q => q.Subject == subject && categories.Contains(q.Topic));
            scope = $"subject \"{subject}\", {categories.Count} categor{(categories.Count == 1 ? "y" : "ies")}: {string.Join(", ", categories)}";
        }
        else
            return Fail(400, "Give question ids, or a subject and one or more categories.");

        await using var tx = await db.Database.BeginTransactionAsync();
        int matched = await target.CountAsync();
        if (matched == 0) return Fail(404, "No questions match the selection.");
        int changed = await target.Where(q => q.Difficulty != level).ExecuteUpdateAsync(s => s.SetProperty(q => q.Difficulty, level));

        audit.Record("Question.BulkDifficulty", $"{level}: {changed} changed of {matched} matched ({scope})");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new BulkResultDto(matched, changed, matched - changed,
            matched - changed > 0 ? new[] { $"{matched - changed} question(s) were already {level}." } : Array.Empty<string>()));
    }

    private async Task<IActionResult> BulkSetActive(BulkIdsRequest request, bool active)
    {
        var ids = StudentsController.Ids(request);
        if (ids.Count == 0) return Fail(400, "Select at least one question.");
        int updated = await db.Questions.Where(q => ids.Contains(q.Id) && q.IsActive != active)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, active));
        audit.Record(active ? "Question.BulkActivate" : "Question.BulkDeactivate", $"{updated} of {ids.Count} question(s)");
        await db.SaveChangesAsync();
        return Ok(new BulkResultDto(ids.Count, updated, ids.Count - updated, Array.Empty<string>()));
    }

    private async Task<IActionResult> SetActive(int id, bool active)
    {
        var question = await db.Questions.FindAsync(id);
        if (question is null) return Fail(404, "Question not found.");

        question.IsActive = active;
        audit.Record(active ? "Question.Activate" : "Question.Deactivate", $"#{question.Id}");
        await db.SaveChangesAsync();
        return NoContent();
    }

    private async Task<int?> FindDuplicateAsync(Question question, int? ignoreId)
    {
        var key = RecordRules.QuestionKey(question.Subject, question.Text);
        var sameSubject = await db.Questions.AsNoTracking()
            .Where(q => q.Subject == question.Subject && q.Id != ignoreId)
            .Select(q => new { q.Id, q.Subject, q.Text })
            .ToListAsync();
        return sameSubject.FirstOrDefault(q => RecordRules.QuestionKey(q.Subject, q.Text) == key)?.Id;
    }

    private static (Question? Question, List<string> Errors) Build(SaveQuestionRequest r) =>
        RecordRules.BuildQuestion(new RecordRules.QuestionInput(r.Text, r.OptionA, r.OptionB, r.OptionC, r.OptionD,
            r.CorrectOption, r.Subject, r.Topic, r.Difficulty, r.Explanation));

    private static string Short(string text) => text.Length <= 80 ? text : text[..80] + "…";
}
