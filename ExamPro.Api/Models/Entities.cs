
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
    public int QuestionCount { get; set; } = 20;
    public int DurationMinutes { get; set; } = 30;
    public decimal MarksPerQuestion { get; set; } = 1;
    public bool IsPublished { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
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
    public string Status { get; set; } = "InProgress";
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
