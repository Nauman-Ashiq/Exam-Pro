using ExamPro.Api.Data;
using ExamPro.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Services;

public sealed record GradeResult(int CorrectAnswers, int TotalQuestions, decimal Score, decimal MaxScore, decimal Percentage, bool Passed);

/// <summary>Grades exam sessions on the server. Correct answers never leave the API.</summary>
public static class SessionGrader
{
    /// <summary>Grades the session and marks it finished with the given status. Caller saves changes.</summary>
    public static async Task<GradeResult> GradeAsync(ExamDbContext db, ExamSession session, Exam exam, string finalStatus, CancellationToken ct = default)
    {
        var questionIds = db.ExamSessionQuestions
            .Where(x => x.ExamSessionId == session.Id)
            .Select(x => x.QuestionId);

        int total = await questionIds.CountAsync(ct);

        // Only answers to questions that belong to this session count.
        int correct = await (
            from a in db.StudentAnswers
            join q in db.Questions on a.QuestionId equals q.Id
            where a.ExamSessionId == session.Id
                  && questionIds.Contains(a.QuestionId)
                  && a.SelectedOption == q.CorrectOption
            select a.Id).CountAsync(ct);

        session.CorrectAnswers = correct;
        session.TotalQuestions = total;
        session.Score = correct * exam.MarksPerQuestion;
        session.Status = finalStatus;
        session.SubmittedAtUtc ??= DateTime.UtcNow;

        return Describe(session, exam);
    }

    public static GradeResult Describe(ExamSession session, Exam exam)
    {
        int total = session.TotalQuestions ?? 0;
        int correct = session.CorrectAnswers ?? 0;
        decimal maxScore = total * exam.MarksPerQuestion;
        decimal score = session.Score ?? 0;
        decimal percentage = total == 0 ? 0 : Math.Round(correct * 100m / total, 2);
        return new GradeResult(correct, total, score, maxScore, percentage, percentage >= exam.PassingPercentage);
    }

    /// <summary>Grades every in-progress session whose time ran out (plus a short grace period).</summary>
    public static async Task<int> FinalizeExpiredAsync(ExamDbContext db, CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddSeconds(-30);
        var expired = await db.ExamSessions
            .Where(s => s.Status == SessionStatus.InProgress && s.EndsAtUtc < cutoff)
            .Take(200)
            .ToListAsync(ct);
        if (expired.Count == 0) return 0;

        var examIds = expired.Select(s => s.ExamId).Distinct().ToList();
        var exams = await db.Exams.Where(e => examIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);

        foreach (var session in expired)
        {
            if (!exams.TryGetValue(session.ExamId, out var exam)) continue;
            session.SubmittedAtUtc = session.EndsAtUtc;
            await GradeAsync(db, session, exam, SessionStatus.AutoSubmitted, ct);
        }

        await db.SaveChangesAsync(ct);
        return expired.Count;
    }
}

/// <summary>Periodically auto-submits sessions whose exam time has run out (e.g. the lab PC crashed).</summary>
public sealed class ExpiredSessionFinalizer(IServiceScopeFactory scopes, ILogger<ExpiredSessionFinalizer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ExamDbContext>();
                int count = await SessionGrader.FinalizeExpiredAsync(db, stoppingToken);
                if (count > 0) logger.LogInformation("Auto-submitted {Count} expired exam session(s).", count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Failed to finalize expired exam sessions.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
