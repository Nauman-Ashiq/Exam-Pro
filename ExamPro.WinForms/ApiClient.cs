
using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;

namespace ExamPro.WinForms;

public static class ApiClient
{
    public static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri("http://localhost:5000/")
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<T?> Get<T>(string path)
    {
        using var response = await Http.GetAsync(path);

        string body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            throw new Exception(body);

        return JsonSerializer.Deserialize<T>(body, JsonOptions);
    }

    public static async Task<T?> Post<T>(string path, object data)
    {
        using var response = await Http.PostAsJsonAsync(path, data);

        string body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            throw new Exception(body);

        return JsonSerializer.Deserialize<T>(body, JsonOptions);
    }

    public static async Task PostNoResult(string path, object data)
    {
        using var response = await Http.PostAsJsonAsync(path, data);

        if (!response.IsSuccessStatusCode)
        {
            string error = await response.Content.ReadAsStringAsync();
            throw new Exception(error);
        }
    }
}

// Student information
public record StudentRow(
    int Id,
    string FullName,
    string RollNumber,
    string Department,
    string Semester,
    bool IsActive
);

// Question information
public record QuestionRow(
    int Id,
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    string Subject,
    string Topic
);

// Exam information
public record ExamRow(
    int Id,
    string Title,
    int QuestionCount,
    int DurationMinutes,
    decimal MarksPerQuestion,
    bool IsPublished
);

// Exam question response
public record ExamQuestionItem(
    int QuestionId,
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    int DisplayNumber
);

// Exam start response
public record ExamStartResponse(
    int SessionId,
    DateTime EndsAtUtc,
    System.Collections.Generic.List<ExamQuestionItem> Questions
);

// Exam submission response
public record ExamSubmitResponse(
    int SessionId,
    int CorrectAnswers,
    int TotalQuestions,
    decimal Score
);
