namespace ExamPro.Api.Contracts;

// ---------------------------------------------------------------- Students

public record StudentDto(
    int Id,
    string FullName,
    string RollNumber,
    string Department,
    string Semester,
    bool IsActive
);

// Optional fields are nullable so [ApiController] validation does not treat them as required.
public record SaveStudentRequest(
    string FullName,
    string RollNumber,
    string? Department = null,
    string? Semester = null
);

/// <summary>Student portal sign-in: the server looks the roll number up; the client never downloads the student list.</summary>
public record StudentLookupRequest(string RollNumber);

// ---------------------------------------------------------------- Questions

/// <summary>Question without the correct answer.</summary>
public record QuestionDto(
    int Id,
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    string Subject,
    string Topic,
    string Difficulty
);

/// <summary>Question as administrators see it, including the correct answer.</summary>
public record QuestionAdminDto(
    int Id,
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    string CorrectOption,
    string Subject,
    string Topic,
    string Difficulty,
    bool IsActive
);

public record SaveQuestionRequest(
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    string CorrectOption,
    string? Subject = null,
    string? Topic = null,
    string? Difficulty = "Basic"
);

public record BulkQuestionRequest(
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    string CorrectOption,
    string? Subject = null,
    string? Topic = null,
    string? Difficulty = "Basic"
);

// ---------------------------------------------------------------- Exams

public record ExamDto(
    int Id,
    string Title,
    int QuestionCount,
    int DurationMinutes,
    decimal MarksPerQuestion,
    bool IsPublished,
    string Subject = "",
    decimal PassingPercentage = 50,
    string AccessCode = "",
    int Attempts = 0,
    DateTime CreatedAtUtc = default
);

public record SaveExamRequest(
    string Title,
    int QuestionCount,
    int DurationMinutes,
    decimal MarksPerQuestion,
    string? Subject = null,
    decimal? PassingPercentage = null
);

/// <summary>Published exam as shown in the student portal (no access code).</summary>
public record AvailableExamDto(
    int Id,
    string Title,
    string Subject,
    int QuestionCount,
    int DurationMinutes,
    decimal MarksPerQuestion,
    bool RequiresAccessCode
);

// ---------------------------------------------------------------- Exam sessions

public record StartExamRequest(int ExamId, string RollNumber, string? AccessCode = null);

public record ExamQuestionDto(
    int QuestionId,
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    int DisplayNumber
);

public record SavedAnswerDto(int QuestionId, string SelectedOption);

public record StartExamResponse(
    int SessionId,
    DateTime EndsAtUtc,
    IReadOnlyList<ExamQuestionDto> Questions,
    string AccessToken = "",
    string ExamTitle = "",
    string StudentName = "",
    bool Resumed = false,
    IReadOnlyList<SavedAnswerDto>? SavedAnswers = null,
    DateTime ServerTimeUtc = default
);

/// <summary>Answer autosave. The session token is sent in the X-Session-Token header.</summary>
public record SaveAnswerRequest(
    int SessionId,
    int QuestionId,
    string SelectedOption
);

/// <summary>Exam submission. The session token is sent in the X-Session-Token header.</summary>
public record SubmitExamRequest(int SessionId);

/// <summary>
/// Submission receipt for the student's PC. Deliberately contains no marks (no correct count, score,
/// percentage or pass/fail): the attempt is still graded and stored, and results are released to
/// administrators only, through the admin-only Results endpoints.
/// </summary>
public record SubmitExamResponse(
    int SessionId,
    string Status,
    int AnsweredQuestions,
    int TotalQuestions,
    DateTime? SubmittedAtUtc
);

// ---------------------------------------------------------------- Administration

public record AdminLoginRequest(string Username, string Password);

public record AdminLoginResponse(string Token, string Username, DateTime ExpiresAtUtc);

public record AdminSetupStatus(bool SetupRequired);

public record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public record CreateAdminRequest(string Username, string Password);

public record AdminDto(int Id, string Username, bool IsActive, DateTime CreatedAtUtc, DateTime? LastLoginAtUtc);

public record ResultDto(
    int SessionId,
    int ExamId,
    string ExamTitle,
    int StudentId,
    string StudentName,
    string RollNumber,
    string Status,
    DateTime StartedAtUtc,
    DateTime? SubmittedAtUtc,
    int CorrectAnswers,
    int TotalQuestions,
    decimal Score,
    decimal MaxScore,
    decimal Percentage,
    bool? Passed
);

public record DashboardStatsDto(
    int ActiveStudents,
    int ActiveQuestions,
    int TotalExams,
    int PublishedExams,
    int SessionsInProgress,
    int SessionsCompleted,
    decimal AveragePercentage,
    decimal PassRate,
    IReadOnlyList<ResultDto> RecentResults
);

public record AuditLogDto(long Id, DateTime AtUtc, string Actor, string Action, string Details, string IpAddress);
