using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;

namespace ExamPro.WinForms;

/// <summary>Error returned by the ExamCore server, with a message that can be shown to the user as-is.</summary>
public sealed class ApiException : Exception
{
    public ApiException(string message, HttpStatusCode? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
    }

    public HttpStatusCode? StatusCode { get; }
    public bool IsConnectionFailure => StatusCode is null;
}

public static class ApiClient
{
    /// <summary>
    /// Informational header naming the administrator using the console, so the audit log shows who
    /// made a change. It is not authentication: the API needs no token or credentials header.
    /// </summary>
    public const string ActorHeader = "X-Actor";

    public static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri(AppConfig.Current.ApiBaseUrl),
        Timeout = TimeSpan.FromSeconds(AppConfig.Current.RequestTimeoutSeconds)
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Username of the administrator using the console (null in the student portal).</summary>
    public static string? CurrentAdmin { get; set; }

    /// <summary>Same server, but with a long timeout for large imports (thousands of rows in one transaction).</summary>
    private static readonly HttpClient LongHttp = new()
    {
        BaseAddress = new Uri(AppConfig.Current.ApiBaseUrl),
        Timeout = TimeSpan.FromMinutes(10)
    };

    public static string BaseUrl => Http.BaseAddress!.ToString();

    /// <summary>POST that may take minutes (imports). Uses a 10-minute timeout instead of the normal one.</summary>
    public static Task<T?> PostLong<T>(string path, object? data) =>
        SendAsync<T>(HttpMethod.Post, path, data, readBody: true, client: LongHttp);

    public static Task<T?> Get<T>(string path) =>
        SendAsync<T>(HttpMethod.Get, path, null, readBody: true);

    public static Task<T?> Post<T>(string path, object? data) =>
        SendAsync<T>(HttpMethod.Post, path, data, readBody: true);

    public static Task<T?> Put<T>(string path, object data) =>
        SendAsync<T>(HttpMethod.Put, path, data, readBody: true);

    public static async Task PostNoResult(string path, object? data) =>
        await SendAsync<object>(HttpMethod.Post, path, data, readBody: false).ConfigureAwait(false);

    public static Task<T?> Delete<T>(string path) =>
        SendAsync<T>(HttpMethod.Delete, path, null, readBody: true);

    public static async Task Delete(string path) =>
        await SendAsync<object>(HttpMethod.Delete, path, null, readBody: false).ConfigureAwait(false);

    private static async Task<T?> SendAsync<T>(HttpMethod method, string path, object? data, bool readBody, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (data != null) request.Content = JsonContent.Create(data, data.GetType());
        if (!string.IsNullOrEmpty(CurrentAdmin))
            request.Headers.TryAddWithoutValidation(ActorHeader, CurrentAdmin);

        HttpResponseMessage response;
        try
        {
            response = await (client ?? Http).SendAsync(request).ConfigureAwait(false);
        }
        catch (TaskCanceledException ex)
        {
            throw new ApiException("The ExamCore server did not respond in time. Please check the network connection and try again.", null, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ApiException($"Cannot connect to the ExamCore server at {BaseUrl}.\n\nCheck that the server is running and this computer is connected to the network.", null, ex);
        }

        using (response)
        {
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var message = ExtractErrorMessage(body, response.StatusCode);
                throw new ApiException(message, response.StatusCode);
            }

            if (!readBody || string.IsNullOrWhiteSpace(body)) return default;

            try
            {
                return JsonSerializer.Deserialize<T>(body, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new ApiException("The server sent a response this version of ExamCore could not read.", response.StatusCode, ex);
            }
        }
    }

    /// <summary>Turns a ProblemDetails / validation / plain-text error body into one readable sentence.</summary>
    public static string ExtractErrorMessage(string body, HttpStatusCode status)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                if (root.ValueKind == JsonValueKind.String)
                    return root.GetString() ?? Fallback(status);

                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
                    {
                        var messages = errors.EnumerateObject()
                            .SelectMany(p => p.Value.ValueKind == JsonValueKind.Array
                                ? p.Value.EnumerateArray().Select(v => v.GetString() ?? "")
                                : Enumerable.Empty<string>())
                            .Where(m => m.Length > 0)
                            .Distinct()
                            .ToList();
                        if (messages.Count > 0) return string.Join("\n", messages);
                    }

                    if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String && detail.GetString() is { Length: > 0 } d)
                        return d;
                    if (root.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String && title.GetString() is { Length: > 0 } t)
                        return t;
                }
            }
            catch (JsonException)
            {
                // Not JSON: plain text error.
                var text = body.Trim();
                if (text.Length is > 0 and < 400 && !text.StartsWith('<')) return text;
            }
        }

        return Fallback(status);
    }

    private static string Fallback(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Forbidden => "You are not allowed to do this.",
        HttpStatusCode.NotFound => "The requested item was not found on the server.",
        HttpStatusCode.TooManyRequests => "Too many attempts. Please wait a minute and try again.",
        _ => $"The server could not complete the request (HTTP {(int)status})."
    };
}

// ---------------------------------------------------------------- Student portal / exam

public record StudentRow(
    int Id,
    string FullName,
    string RollNumber,
    string Department,
    string Semester,
    bool IsActive,
    string Email = "",
    DateTime? CreatedAtUtc = null
);

public record AvailableExam(
    int Id,
    string Title,
    string Subject,
    int QuestionCount,
    int DurationMinutes,
    decimal MarksPerQuestion,
    bool RequiresAccessCode,
    DateTime? AvailableUntilUtc = null
);

public record ExamQuestionItem(
    int QuestionId,
    string Text,
    string OptionA,
    string OptionB,
    string OptionC,
    string OptionD,
    int DisplayNumber
);

public record SavedAnswerItem(int QuestionId, string SelectedOption);

public record ExamStartResponse(
    int SessionId,
    DateTime EndsAtUtc,
    List<ExamQuestionItem> Questions,
    string ExamTitle = "",
    string StudentName = "",
    bool Resumed = false,
    List<SavedAnswerItem>? SavedAnswers = null,
    DateTime ServerTimeUtc = default,
    string RollNumber = ""
);

/// <summary>Submission receipt. The server sends no marks to the student's PC; results are admin-only.</summary>
public record ExamSubmitResponse(
    int SessionId,
    string Status = "",
    int AnsweredQuestions = 0,
    int TotalQuestions = 0,
    DateTime? SubmittedAtUtc = null
);

// ---------------------------------------------------------------- Administration

public record QuestionRow(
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

public record ExamRow(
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

/// <summary>Successful administrator sign-in (username/password check; no token).</summary>
public record AdminLoginResult(int AdminId, string Username);

public record SetupStatus(bool SetupRequired);

public record AdminRow(int Id, string Username, bool IsActive, DateTime CreatedAtUtc, DateTime? LastLoginAtUtc);

public record ResultRow(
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

public record DashboardStats(
    int ActiveStudents,
    int ActiveQuestions,
    int TotalExams,
    int PublishedExams,
    int SessionsInProgress,
    int SessionsCompleted,
    decimal AveragePercentage,
    decimal PassRate,
    List<ResultRow> RecentResults
);

public record AuditRow(long Id, DateTime AtUtc, string Actor, string Action, string Details, string IpAddress);

// ---------------------------------------------------------------- Data management

public record ImportRowResultItem(int RowNumber, string Status, List<string> Messages, string Summary);

public record ImportPreview(
    string EntityType,
    int TotalRows,
    int ValidRows,
    int InvalidRows,
    int DuplicateRows,
    int ToInsert,
    int ToSkip,
    List<string> MappedColumns,
    List<string> MissingColumns,
    List<string> IgnoredColumns,
    List<ImportRowResultItem> Rows,
    DateTime? PreviouslyImportedAtUtc
);

public record ImportResult(
    int ImportId,
    string Status,
    string Message,
    int TotalRows,
    int InsertedRows,
    int FailedRows,
    int DuplicateRows,
    int SkippedRows,
    List<ImportRowResultItem> Rows
);

public record ImportBatchRow(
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

public record ImportBatchDetail(ImportBatchRow Batch, List<ImportRowResultItem> Errors);

public record CatalogItem(string Name, int Total, int Active, int UsedByExams = 0, string Parent = "");

public record CatalogData(
    List<CatalogItem> Subjects,
    List<CatalogItem> Categories,
    List<CatalogItem> Difficulties,
    List<CatalogItem> Departments,
    List<CatalogItem> Classes
);

public record CatalogRenameResult(int RecordsUpdated, int ExamsUpdated);

public record EntityCount(string Entity, int Total, int Active, int AddedLast7Days);

public record DataSummary(
    List<EntityCount> Entities,
    int ImportsTotal,
    int ImportedRecords,
    int FailedImportRows,
    int DuplicateImportRows,
    int ImportsLast7Days,
    List<ImportBatchRow> RecentImports
);

public record BulkResult(int Requested, int Updated, int Skipped, List<string> Messages);

public record QuestionBankSummary(int Total, int Active, int Inactive, int UsedInAttempts, int Unused, int PublishedExams);

public record ClearQuestionBankResult(string Mode, int TotalBefore, int Deleted, int Deactivated, int Skipped, int Remaining, List<string> Messages);

/// <summary>Result of deleting an exam. Mode "Deleted" (removed) or "Archived" (hidden; its attempts and results are kept).</summary>
public record ExamDeleteResult(int ExamId, string Title, string Mode, int AttemptsKept);
