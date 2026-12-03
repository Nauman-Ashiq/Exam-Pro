
namespace ExamPro.Api.Models;

public class Student
{
    public int Id { get; set; }
    public string FullName { get; set; } = "";
    public string RollNumber { get; set; } = "";
    public string Department { get; set; } = "";
    public string Semester { get; set; } = "";
    public string Email { get; set; } = "";
    public bool IsActive { get; set; } = true;

    // Null for students created before the Data Management module existed.
    public DateTime? CreatedAtUtc { get; set; }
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
    public string Difficulty { get; set; } = "Basic";

    // Optional explanation of the correct answer. Administrators only; never sent to students.
    public string Explanation { get; set; } = "";

    public bool IsActive { get; set; } = true;

    // Null for questions created before the Data Management module existed.
    public DateTime? CreatedAtUtc { get; set; }
}

public class Exam
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Subject { get; set; } = "";

    public int QuestionCount { get; set; } = 20;
    public int DurationMinutes { get; set; } = 30;

    public decimal MarksPerQuestion { get; set; } = 1;
    public decimal PassingPercentage { get; set; } = 50;

    public bool IsPublished { get; set; }
    public string AccessCode { get; set; } = "";

    // Question selection: "" = any difficulty, otherwise only questions of this difficulty are drawn.
    public string Difficulty { get; set; } = "";

    // Availability window (exam schedule). Null = no limit on that side.
    public DateTime? AvailableFromUtc { get; set; }
    public DateTime? AvailableUntilUtc { get; set; }

    // Soft delete: set when an exam that students have attempted is deleted. The exam is hidden from
    // admins and students, but the row stays so its attempts and results remain complete.
    public DateTime? DeletedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public static class SessionStatus
{
    public const string InProgress = "InProgress";
    public const string Submitted = "Submitted";
    public const string AutoSubmitted = "AutoSubmitted";
    public const string Voided = "Voided";

    public static bool IsFinished(string status) =>
        status is Submitted or AutoSubmitted;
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

    // PBKDF2-SHA256, format v1$iterations$saltBase64$hashBase64 (see PasswordHasher).
    // The salt is embedded in this string.
    public string PasswordHash { get; set; } = "";

    // Legacy column kept for compatibility with older ExamPro databases that stored a separate salt.
    // It is NOT used by PasswordHasher and is always null for hashes written by this version.
    public string? PasswordSalt { get; set; }

    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = "Administrator";

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAtUtc { get; set; }
}

public static class ImportStatus
{
    public const string Completed = "Completed";
    public const string CompletedWithErrors = "CompletedWithErrors";
    public const string Failed = "Failed";
}

/// <summary>One file import (students or questions) run from the admin console's Import Center.</summary>
public class ImportBatch
{
    public int Id { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = "";

    public string EntityType { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FileType { get; set; } = "";
    // SHA-256 of the file, used to warn when the same file is imported twice.
    public string FileHash { get; set; } = "";

    public int TotalRows { get; set; }
    public int InsertedRows { get; set; }
    public int FailedRows { get; set; }
    public int DuplicateRows { get; set; }
    public int SkippedRows { get; set; }

    public string Status { get; set; } = ImportStatus.Completed;
    public string Message { get; set; } = "";

    // JSON array of { row, status, messages } for every row that was not imported.
    public string ErrorReport { get; set; } = "[]";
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
