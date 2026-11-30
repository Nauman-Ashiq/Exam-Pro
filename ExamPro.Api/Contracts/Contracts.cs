
namespace ExamPro.Api.Contracts;

public record StudentDto(
    int Id,
    string FullName,
    string RollNumber,
    string Department,
    string Semester,
    bool IsActive
);

public record SaveStudentRequest(
    string FullName,
    string RollNumber,
    string Department,
    string Semester
);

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

public record SaveQuestionRequest(
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    string CorrectOption,
    string Subject,
    string Topic,
    string Difficulty = "Basic"
);

public record ExamDto(
    int Id,
    string Title,
    int QuestionCount,
    int DurationMinutes,
    decimal MarksPerQuestion,
    bool IsPublished
);

public record SaveExamRequest(
    string Title,
    int QuestionCount,
    int DurationMinutes,
    decimal MarksPerQuestion
);

public record StartExamRequest(int ExamId, int StudentId);

public record ExamQuestionDto(
    int QuestionId,
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    int DisplayNumber
);

public record StartExamResponse(
    int SessionId,
    DateTime EndsAtUtc,
    IReadOnlyList<ExamQuestionDto> Questions
);

public record SaveAnswerRequest(
    int SessionId,
    int QuestionId,
    string SelectedOption
);
public record BulkQuestionRequest(
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    string CorrectOption,
    string Subject,
    string Topic,
    string Difficulty = "Basic"
);

public record SubmitExamRequest(int SessionId);

