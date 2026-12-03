using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;
using ExamPro.Api.Models;

namespace ExamPro.Api.Services;

/// <summary>
/// Validation and normalisation rules for students and questions. Used by the add/edit
/// endpoints and by the Import Center, so a record is accepted by one exactly when it is
/// accepted by the other.
/// </summary>
public static partial class RecordRules
{
    public static readonly string[] Options = { "A", "B", "C", "D" };
    public static readonly string[] Difficulties = { "Basic", "Intermediate", "Advanced" };

    public const int MaxRollNumber = 50;
    public const int MaxFullName = 150;
    public const int MaxDepartment = 100;
    public const int MaxSemester = 20;
    public const int MaxEmail = 200;
    public const int MaxSubject = 100;
    public const int MaxTopic = 100;
    public const int MaxQuestionText = 4000;
    public const int MaxOptionText = 1000;
    public const int MaxExplanation = 4000;

    public static string Clean(string? value) => value?.Trim() ?? "";

    // ------------------------------------------------------------------ Students

    public sealed record StudentInput(string? FullName, string? RollNumber, string? Department,
        string? Semester, string? Email, string? Status = null);

    /// <summary>Builds a student from raw input. Returns every problem found, not just the first.</summary>
    public static (Student? Student, List<string> Errors) BuildStudent(StudentInput input)
    {
        var errors = new List<string>();
        var name = CollapseSpaces(Clean(input.FullName));
        var roll = Clean(input.RollNumber);
        var department = Clean(input.Department);
        var semester = Clean(input.Semester);
        var email = Clean(input.Email).ToLowerInvariant();

        if (roll.Length == 0) errors.Add("Roll number is required.");
        else if (roll.Length > MaxRollNumber) errors.Add($"Roll number must be {MaxRollNumber} characters or fewer.");
        else if (!RollPattern().IsMatch(roll)) errors.Add("Roll number may contain only letters, digits, '-', '_', '/' and '.'.");

        if (name.Length == 0) errors.Add("Full name is required.");
        else if (name.Length > MaxFullName) errors.Add($"Full name must be {MaxFullName} characters or fewer.");

        if (department.Length > MaxDepartment) errors.Add($"Department must be {MaxDepartment} characters or fewer.");
        if (semester.Length > MaxSemester) errors.Add($"Class / semester must be {MaxSemester} characters or fewer.");

        if (email.Length > 0)
        {
            if (email.Length > MaxEmail) errors.Add($"Email must be {MaxEmail} characters or fewer.");
            else if (!IsEmail(email)) errors.Add($"\"{input.Email}\" is not a valid email address.");
        }

        bool active = true;
        var status = Clean(input.Status);
        if (status.Length > 0)
        {
            if (status.Equals("Active", StringComparison.OrdinalIgnoreCase) || status is "1" || status.Equals("true", StringComparison.OrdinalIgnoreCase) || status.Equals("yes", StringComparison.OrdinalIgnoreCase))
                active = true;
            else if (status.Equals("Inactive", StringComparison.OrdinalIgnoreCase) || status is "0" || status.Equals("false", StringComparison.OrdinalIgnoreCase) || status.Equals("no", StringComparison.OrdinalIgnoreCase))
                active = false;
            else
                errors.Add("Status must be Active or Inactive.");
        }

        if (errors.Count > 0) return (null, errors);

        return (new Student
        {
            FullName = name,
            RollNumber = roll,
            Department = department,
            Semester = semester,
            Email = email,
            IsActive = active
        }, errors);
    }

    private static bool IsEmail(string email)
    {
        if (email.Contains(' ') || !email.Contains('@')) return false;
        try
        {
            var address = new MailAddress(email);
            return address.Address == email && address.Host.Contains('.');
        }
        catch (FormatException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9\-_/\.]*$")]
    private static partial Regex RollPattern();

    // ------------------------------------------------------------------ Questions

    public sealed record QuestionInput(string? Text, string? OptionA, string? OptionB, string? OptionC, string? OptionD,
        string? CorrectOption, string? Subject, string? Topic, string? Difficulty, string? Explanation = null);

    public static (Question? Question, List<string> Errors) BuildQuestion(QuestionInput input)
    {
        var errors = new List<string>();
        var text = Clean(input.Text);
        var options = new[] { Clean(input.OptionA), Clean(input.OptionB), Clean(input.OptionC), Clean(input.OptionD) };

        if (text.Length == 0) errors.Add("Question text is required.");
        else if (text.Length > MaxQuestionText) errors.Add($"Question text must be {MaxQuestionText} characters or fewer.");

        for (int i = 0; i < 4; i++)
        {
            if (options[i].Length == 0) errors.Add($"Option {Options[i]} is required.");
            else if (options[i].Length > MaxOptionText) errors.Add($"Option {Options[i]} must be {MaxOptionText} characters or fewer.");
        }

        // Exact comparison: in programming questions "b" and "B" (or "\n" and "\N") are different answers.
        if (options.All(o => o.Length > 0) &&
            options.Distinct(StringComparer.Ordinal).Count() < 4)
            errors.Add("The four options must all be different.");

        var correct = ResolveCorrectOption(input.CorrectOption, options);
        if (correct is null)
            errors.Add(Clean(input.CorrectOption).Length == 0
                ? "Correct answer is required (A, B, C or D)."
                : $"Correct answer \"{Clean(input.CorrectOption)}\" is invalid. Use A, B, C or D.");

        var difficulty = ResolveDifficulty(input.Difficulty);
        if (difficulty is null)
            errors.Add($"Difficulty \"{Clean(input.Difficulty)}\" is invalid. Use Basic, Intermediate or Advanced (Easy, Normal and Hard are also accepted).");

        var subject = Clean(input.Subject);
        var topic = Clean(input.Topic);
        var explanation = Clean(input.Explanation);
        if (subject.Length > MaxSubject) errors.Add($"Subject must be {MaxSubject} characters or fewer.");
        if (topic.Length > MaxTopic) errors.Add($"Category / topic must be {MaxTopic} characters or fewer.");
        if (explanation.Length > MaxExplanation) errors.Add($"Explanation must be {MaxExplanation} characters or fewer.");

        if (errors.Count > 0) return (null, errors);

        return (new Question
        {
            Text = text,
            OptionA = options[0],
            OptionB = options[1],
            OptionC = options[2],
            OptionD = options[3],
            CorrectOption = correct!,
            Subject = subject,
            Topic = topic,
            Difficulty = difficulty!,
            Explanation = explanation,
            IsActive = true
        }, errors);
    }

    /// <summary>Accepts A–D, 1–4, "Option B", or the exact text of one of the options.</summary>
    public static string? ResolveCorrectOption(string? value, string[] options)
    {
        var v = Clean(value);
        if (v.Length == 0) return null;
        if (v.StartsWith("option", StringComparison.OrdinalIgnoreCase)) v = v[6..].Trim();
        var upper = v.ToUpperInvariant();
        if (Options.Contains(upper)) return upper;
        if (upper is "1" or "2" or "3" or "4") return Options[upper[0] - '1'];

        int match = Array.FindIndex(options, o => o.Length > 0 && o.Equals(Clean(value), StringComparison.OrdinalIgnoreCase));
        return match >= 0 ? Options[match] : null;
    }

    /// <summary>Maps the stored difficulty names and common aliases (Easy/Normal/Hard) to the stored names.</summary>
    public static string? ResolveDifficulty(string? value)
    {
        var v = Clean(value).ToLowerInvariant();
        return v switch
        {
            "" or "basic" or "easy" or "beginner" or "low" or "1" => "Basic",
            "intermediate" or "normal" or "medium" or "moderate" or "average" or "2" => "Intermediate",
            "advanced" or "hard" or "difficult" or "high" or "expert" or "3" => "Advanced",
            _ => null
        };
    }

    /// <summary>Key used to detect duplicate questions: same subject and same text, ignoring case, spacing and punctuation at the end.</summary>
    public static string QuestionKey(string subject, string text) =>
        Normalize(subject) + "\u001f" + Normalize(text).TrimEnd('?', '.', ':', ' ');

    public static string Normalize(string? value)
    {
        var s = CollapseSpaces(Clean(value)).ToLowerInvariant();
        return s;
    }

    private static string CollapseSpaces(string value)
    {
        if (value.Length == 0) return value;
        var sb = new StringBuilder(value.Length);
        bool space = false;
        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!space) sb.Append(' ');
                space = true;
            }
            else
            {
                sb.Append(c);
                space = false;
            }
        }
        return sb.ToString().Trim();
    }
}
