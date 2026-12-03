using ExamPro.Api.Data;
using ExamPro.Api.Models;
using Microsoft.Extensions.Options;

namespace ExamPro.Api.Services;

/// <summary>
/// Settings for the roll-number question rule (appsettings.json, section "RollNumberQuestionRule").
/// Students whose roll number starts with <see cref="RollPrefix"/> only ever receive active questions
/// of <see cref="Subject"/> whose category is one of <see cref="Categories"/>. Everyone else gets
/// the exam's normal question pool.
/// </summary>
public sealed class RollNumberQuestionRuleOptions
{
    public const string Section = "RollNumberQuestionRule";

    public bool Enabled { get; set; } = true;

    /// <summary>Compared with the first characters of the student's stored roll number (digits only).</summary>
    public string RollPrefix { get; set; } = "26";

    /// <summary>Shown in audit entries and messages.</summary>
    public string PoolName { get; set; } = "Fundamentals of C++";

    public string Subject { get; set; } = "";

    /// <summary>Question categories (stored in Questions.Topic) that make up the pool.</summary>
    public List<string> Categories { get; set; } = new();
}

/// <summary>
/// Decides which questions a student's new exam attempt may be drawn from, based on the roll number
/// stored in the database (never on anything the client sends).
/// </summary>
public sealed class RollNumberQuestionRule
{
    private readonly RollNumberQuestionRuleOptions options;
    private readonly string prefix;
    private readonly List<string> categories;

    public RollNumberQuestionRule(IOptions<RollNumberQuestionRuleOptions> settings, ILogger<RollNumberQuestionRule> logger)
    {
        options = settings.Value;
        prefix = (options.RollPrefix ?? "").Trim();
        categories = options.Categories.Select(c => (c ?? "").Trim()).Where(c => c.Length > 0).Distinct().ToList();

        // A broken configuration must never restrict students by accident: the rule is switched off instead.
        string? problem =
            prefix.Length == 0 || !prefix.All(char.IsAsciiDigit) ? $"RollPrefix \"{options.RollPrefix}\" must be one or more digits" :
            string.IsNullOrWhiteSpace(options.Subject) ? "Subject is empty" :
            categories.Count == 0 ? "Categories is empty" : null;

        IsActive = options.Enabled && problem == null;
        if (options.Enabled && problem != null)
            logger.LogWarning("Roll-number question rule is switched OFF: {Problem} (appsettings.json, section {Section}).", problem, RollNumberQuestionRuleOptions.Section);
    }

    public bool IsActive { get; }
    public string RollPrefix => prefix;
    public string PoolName => options.PoolName;
    public string Subject => options.Subject.Trim();
    public IReadOnlyList<string> Categories => categories;

    /// <summary>
    /// True when the rule applies to this roll number: it starts with the configured prefix (after
    /// trimming spaces). Empty, short or differently formatted roll numbers never match, so those
    /// students get the normal pool.
    /// </summary>
    public bool AppliesTo(string? rollNumber)
    {
        if (!IsActive) return false;
        var roll = (rollNumber ?? "").Trim();
        return roll.Length > prefix.Length && roll.StartsWith(prefix, StringComparison.Ordinal);
    }

    /// <summary>Active questions of the restricted pool (subject + categories).</summary>
    public IQueryable<Question> RestrictedPool(ExamDbContext db)
    {
        var subject = Subject;
        var list = categories;
        return db.Questions.Where(q => q.IsActive && q.Subject == subject && list.Contains(q.Topic));
    }

    /// <summary>The pool a new attempt for this student is drawn from.</summary>
    public IQueryable<Question> PoolFor(ExamDbContext db, Exam exam, string? rollNumber) =>
        AppliesTo(rollNumber) ? RestrictedPool(db) : Controllers.ExamsController.QuestionPool(db, exam);
}
