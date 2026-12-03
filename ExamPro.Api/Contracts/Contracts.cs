namespace ExamPro.Api.Contracts;

// ---------------------------------------------------------------- Students

public record StudentDto(
    int Id,
    string FullName,
    string RollNumber,
    string Department,
    string Semester,
    bool IsActive,
    string Email = "",
    DateTime? CreatedAtUtc = null
);

// Optional fields are nullable so [ApiController] validation does not treat them as required.
public record SaveStudentRequest(
    string FullName,
    string RollNumber,
    string? Department = null,
    string? Semester = null,
    string? Email = null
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
    bool IsActive,
    string Explanation = "",
    DateTime? CreatedAtUtc = null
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
    string? Difficulty = "Basic",
    string? Explanation = null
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
    DateTime CreatedAtUtc = default,
    string Difficulty = "",
    DateTime? AvailableFromUtc = null,
    DateTime? AvailableUntilUtc = null
);

public record SaveExamRequest(
    string Title,
    int QuestionCount,
    int DurationMinutes,
    decimal MarksPerQuestion,
    string? Subject = null,
    decimal? PassingPercentage = null,
    string? Difficulty = null,
    DateTime? AvailableFromUtc = null,
    DateTime? AvailableUntilUtc = null
);

/// <summary>Published exam as shown in the student portal (no access code).</summary>
public record AvailableExamDto(
    int Id,
    string Title,
    string Subject,
    int QuestionCount,
    int DurationMinutes,
    decimal MarksPerQuestion,
    bool RequiresAccessCode,
    DateTime? AvailableUntilUtc = null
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
    string ExamTitle = "",
    string StudentName = "",
    bool Resumed = false,
    IReadOnlyList<SavedAnswerDto>? SavedAnswers = null,
    DateTime ServerTimeUtc = default,
    string RollNumber = ""
);

/// <summary>
/// Answer autosave. The attempt is identified by its session id plus the roll number of the
/// student it belongs to (no token or special header is needed).
/// </summary>
public record SaveAnswerRequest(
    int SessionId,
    string RollNumber,
    int QuestionId,
    string SelectedOption
);

/// <summary>Exam submission, identified by session id plus the student's roll number.</summary>
public record SubmitExamRequest(int SessionId, string RollNumber);

/// <summary>
/// Submission receipt for the student's PC. Deliberately contains no marks (no correct count, score,
/// percentage or pass/fail): the attempt is still graded and stored, and results are released to
/// administrators only, through the Results endpoints used by the administration console.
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

/// <summary>Result of a successful username/password check. No token is issued.</summary>
public record AdminLoginResponse(int AdminId, string Username);

public record AdminSetupStatus(bool SetupRequired);

public record ChangePasswordRequest(string Username, string CurrentPassword, string NewPassword);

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

// ---------------------------------------------------------------- Data management: import

/// <summary>One data row read from an import file. Values are keyed by the file's column headers.</summary>
public record ImportRowDto(int RowNumber, Dictionary<string, string?> Values);

/// <summary>
/// Rows read by the admin console from an Excel, CSV or JSON file. The server maps the columns,
/// validates every row and (for commit) inserts the valid ones in one transaction.
/// </summary>
public record ImportRequest(
    string EntityType,
    string FileName,
    string FileType,
    string? FileHash,
    List<ImportRowDto> Rows
);

/// <summary>Valid = will be inserted; Invalid = has errors; Duplicate = repeats a row in the file or a record already in the database.</summary>
public record ImportRowResult(int RowNumber, string Status, IReadOnlyList<string> Messages, string Summary);

public record ImportPreviewDto(
    string EntityType,
    int TotalRows,
    int ValidRows,
    int InvalidRows,
    int DuplicateRows,
    int ToInsert,
    int ToSkip,
    IReadOnlyList<string> MappedColumns,
    IReadOnlyList<string> MissingColumns,
    IReadOnlyList<string> IgnoredColumns,
    IReadOnlyList<ImportRowResult> Rows,
    DateTime? PreviouslyImportedAtUtc
);

public record ImportResultDto(
    int ImportId,
    string Status,
    string Message,
    int TotalRows,
    int InsertedRows,
    int FailedRows,
    int DuplicateRows,
    int SkippedRows,
    IReadOnlyList<ImportRowResult> Rows
);

public record ImportBatchDto(
    int Id,
    DateTime AtUtc,
    string Actor,
    string EntityType,
    string FileName,
    string FileType,
    int TotalRows,
    int InsertedRows,
    int FailedRows,
    int DuplicateRows,
    int SkippedRows,
    string Status,
    string Message
);

public record ImportBatchDetailDto(ImportBatchDto Batch, IReadOnlyList<ImportRowResult> Errors);

// ---------------------------------------------------------------- Data management: catalog & summary

public record CatalogItemDto(string Name, int Total, int Active, int UsedByExams = 0, string Parent = "");

public record CatalogDto(
    IReadOnlyList<CatalogItemDto> Subjects,
    IReadOnlyList<CatalogItemDto> Categories,
    IReadOnlyList<CatalogItemDto> Difficulties,
    IReadOnlyList<CatalogItemDto> Departments,
    IReadOnlyList<CatalogItemDto> Classes
);

/// <summary>Kind: Subject, Category, Department or Class. Renaming onto an existing name merges the two.</summary>
public record CatalogRenameRequest(string Kind, string From, string To, string? Subject = null);

public record CatalogRenameResult(int RecordsUpdated, int ExamsUpdated);

public record EntityCountDto(string Entity, int Total, int Active, int AddedLast7Days);

public record DataSummaryDto(
    IReadOnlyList<EntityCountDto> Entities,
    int ImportsTotal,
    int ImportedRecords,
    int FailedImportRows,
    int DuplicateImportRows,
    int ImportsLast7Days,
    IReadOnlyList<ImportBatchDto> RecentImports
);

/// <summary>Bulk activate/deactivate/delete of selected records.</summary>
public record BulkIdsRequest(List<int> Ids);

public record BulkResultDto(int Requested, int Updated, int Skipped, IReadOnlyList<string> Messages);

// ---------------------------------------------------------------- Clear entire question bank

/// <summary>Counts over the WHOLE question bank (not a page or a filter), shown before clearing it.</summary>
public record QuestionBankSummaryDto(
    int Total,
    int Active,
    int Inactive,
    int UsedInAttempts,
    int Unused,
    int PublishedExams
);

/// <summary>
/// Mode "DeactivateAll": every active question is deactivated (nothing is deleted).
/// Mode "DeleteUnused": questions never used by an exam attempt are permanently deleted; questions used
/// by attempts are kept and deactivated. Confirm must be true (guards against accidental calls).
/// </summary>
public record ClearQuestionBankRequest(string Mode, bool Confirm);

public record ClearQuestionBankResultDto(
    string Mode,
    int TotalBefore,
    int Deleted,
    int Deactivated,
    int Skipped,
    int Remaining,
    IReadOnlyList<string> Messages
);

/// <summary>
/// Sets the difficulty of many questions at once: either the given question ids, or every question
/// of a subject whose category is in Categories ("(none)" = no category). Difficulty accepts the
/// stored names and the import aliases (Easy / Normal / Hard...).
/// </summary>
public record BulkDifficultyRequest(string Difficulty, List<int>? Ids = null, string? Subject = null, List<string>? Categories = null);

/// <summary>Result of DELETE api/exams/{id}. Mode: "Deleted" (row removed, no attempts) or "Archived" (attempts kept, exam hidden).</summary>
public record ExamDeleteResultDto(int ExamId, string Title, string Mode, int AttemptsKept);
