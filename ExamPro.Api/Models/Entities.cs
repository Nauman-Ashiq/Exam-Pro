
namespace ExamPro.Api.Models;

public class Student
{
    public int Id { get; set; }
    public string FullName { get; set; } = "";
    public string RollNumber { get; set; } = "";
    public string Department { get; set; } = "";
    public string Semester { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public class Question
{
    public int Id { get; set; }

    public string Text { get; set; } = "";

    public string OptionA { get; set; } = "";
    public string OptionB { get; set; } = "";
    public string OptionC { get; set; } = "";
    public string OptionD { get; set; } = "";

    // Never expose this property to student clients.
    public string CorrectOption { get; set; } = "A";

    public string Subject { get; set; } = "";
    public string Topic { get; set; } = "";

    // Basic, Intermediate, Advanced
    public string Difficulty { get; set; } = "Basic";

    public bool IsActive { get; set; } = true;
}

public class Exam
{
    public int Id { get; set; }
    public string Title { get; set; } = "";

    // Optional: when set, questions are drawn only from this subject. Empty = whole bank.
    public string Subject { get; set; } = "";

    public int QuestionCount { get; set; } = 20;
    public int DurationMinutes { get; set; } = 30;
    public decimal MarksPerQuestion { get; set; } = 1;
    public decimal PassingPercentage { get; set; } = 50;
    public bool IsPublished { get; set; }

    // Short code the invigilator announces; students enter it with their roll number.
    public string AccessCode { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public static class SessionStatus
{
    public const string InProgress = "InProgress";
    public const string Submitted = "Submitted";
    public const string AutoSubmitted = "AutoSubmitted"; // graded by the server after time ran out
    public const string Voided = "Voided"; // cancelled by an administrator; the student may sit the exam again

    public static bool IsFinished(string status) => status is Submitted or AutoSubmitted;
}

public class ExamSession
{
    public int Id { get; set; }
    public int ExamId { get; set; }
    public int StudentId { get; set; }
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime EndsAtUtc { get; set; }
    public DateTime? SubmittedAtUtc { get; set; }
    public decimal? Score { get; set; }
    public int? CorrectAnswers { get; set; }
    public int? TotalQuestions { get; set; }
    public string Status { get; set; } = SessionStatus.InProgress;

    // Secret given to the exam client at start/resume; required to save answers or submit.
    public string AccessToken { get; set; } = "";
}

public class ExamSessionQuestion
{
    public int Id { get; set; }
    public int ExamSessionId { get; set; }
    public int QuestionId { get; set; }
    public int DisplayOrder { get; set; }
}

public class StudentAnswer
{
    public int Id { get; set; }
    public int ExamSessionId { get; set; }
    public int QuestionId { get; set; }
    public string SelectedOption { get; set; } = "";
    public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;
}

public class Admin
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAtUtc { get; set; }
}

public class AdminToken
{
    public int Id { get; set; }
    public int AdminId { get; set; }
    public string Token { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
}

public class AuditLog
{
    public long Id { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string Details { get; set; } = "";
    public string IpAddress { get; set; } = "";
}
