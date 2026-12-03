using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ExamPro.WinForms.Files;

/// <summary>Sends rows read from a file to the server for validation (preview) and saving (commit).</summary>
public static class ImportClient
{
    public const string Students = "Students";
    public const string Questions = "Questions";

    public static object BuildRequest(string entity, TabularData data, ISet<int>? excludedRows = null) => new
    {
        entityType = entity,
        fileName = data.FileName,
        fileType = data.FileType,
        fileHash = data.FileHash,
        rows = data.Rows
            .Where(r => excludedRows == null || !excludedRows.Contains(r.RowNumber))
            .Select(r => new
            {
                rowNumber = r.RowNumber,
                values = data.Headers
                    .Select((h, i) => (h, v: i < r.Cells.Length ? r.Cells[i] : ""))
                    .GroupBy(x => x.h, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => (string?)g.First().v)
            })
            .ToList()
    };

    public static async Task<ImportPreview> PreviewAsync(string entity, TabularData data, ISet<int>? excludedRows = null) =>
        await ApiClient.PostLong<ImportPreview>("api/import/preview", BuildRequest(entity, data, excludedRows))
        ?? throw new ApiException("The server returned no preview.");

    public static async Task<ImportResult> CommitAsync(string entity, TabularData data, ISet<int>? excludedRows = null) =>
        await ApiClient.PostLong<ImportResult>("api/import/commit", BuildRequest(entity, data, excludedRows))
        ?? throw new ApiException("The server returned no import result.");

    /// <summary>Error report: one line per row that was not imported, with its original values.</summary>
    public static DataFile.Table ErrorReport(string title, IEnumerable<ImportRowResultItem> rows, TabularData? data = null)
    {
        var problems = rows.Where(r => r.Status != "Valid").OrderBy(r => r.RowNumber).ToList();
        var headers = new List<string> { "Row", "Status", "Problems" };
        if (data != null) headers.AddRange(data.Headers);
        else headers.Add("Record");

        var lookup = data?.Rows.ToDictionary(r => r.RowNumber, r => r.Cells);
        var table = problems.Select(p =>
        {
            var row = new List<object?> { p.RowNumber, p.Status, string.Join(" ", p.Messages) };
            if (data != null)
            {
                var cells = lookup!.TryGetValue(p.RowNumber, out var c) ? c : Array.Empty<string>();
                for (int i = 0; i < data.Headers.Count; i++) row.Add(i < cells.Length ? cells[i] : "");
            }
            else row.Add(p.Summary);
            return row.ToArray();
        }).ToList();
        return new DataFile.Table(title, headers, table,
            new[] { $"{problems.Count:N0} row(s) were not imported. Fix them and import the file again; rows already imported are detected as duplicates." });
    }
}

/// <summary>Import templates (empty and populated) for students and questions.</summary>
public static class Templates
{
    public static readonly string[] QuestionHeaders =
        { "QuestionText", "OptionA", "OptionB", "OptionC", "OptionD", "CorrectAnswer", "Subject", "Category", "Difficulty", "Explanation" };

    public static readonly string[] StudentHeaders =
        { "RollNumber", "FullName", "Email", "Class", "Department", "Status" };

    private static readonly object?[][] QuestionInstructions =
    {
        new object?[] { "QuestionText", "Yes", "The question statement.", "Which keyword declares a constant in C#?" },
        new object?[] { "OptionA … OptionD", "Yes", "The four answer options. All four must be different.", "static / const / readonly / var" },
        new object?[] { "CorrectAnswer", "Yes", "A, B, C or D (1–4, or the exact text of the correct option, also work).", "B" },
        new object?[] { "Subject", "No", "Subject the question belongs to. Exams draw questions by subject.", "C# Programming" },
        new object?[] { "Category", "No", "Category / topic inside the subject.", "Basics" },
        new object?[] { "Difficulty", "No", "Basic, Intermediate or Advanced. Easy, Normal and Hard are accepted. Empty = Basic.", "Basic" },
        new object?[] { "Explanation", "No", "Why the answer is correct. Shown to administrators only, never to students.", "const values are fixed at compile time." },
        new object?[] { "(Marks)", "—", "Not a column: marks are set per exam (\"Marks per question\" on the exam).", "" },
        new object?[] { "", "", "", "" },
        new object?[] { "Rules", "", "One question per row. Keep the header row. Column order does not matter.", "" },
        new object?[] { "", "", "A question with the same text in the same subject as an existing question is reported as a duplicate and skipped.", "" },
        new object?[] { "", "", "Every row is validated and shown in a preview before anything is saved.", "" },
    };

    private static readonly object?[][] StudentInstructions =
    {
        new object?[] { "RollNumber", "Yes", "Unique roll number / student ID. Students type it to sign in. Letters, digits, - _ / .", "CS2026101" },
        new object?[] { "FullName", "Yes", "Student's full name.", "Ayesha Khan" },
        new object?[] { "Email", "No", "Optional. Must be a valid address and unique.", "ayesha.khan@example.edu" },
        new object?[] { "Class", "No", "Class, semester or section.", "4" },
        new object?[] { "Department", "No", "Department or programme.", "Computer Science" },
        new object?[] { "Status", "No", "Active or Inactive. Empty = Active.", "Active" },
        new object?[] { "", "", "", "" },
        new object?[] { "Rules", "", "One student per row. Keep the header row. Column order does not matter.", "" },
        new object?[] { "", "", "Roll numbers or emails already in the database are reported as duplicates and skipped.", "" },
    };

    public static object?[][] SampleQuestions() => new[]
    {
        Q("Which keyword declares a compile-time constant in C#?", "static", "const", "readonly", "var", "B", "C# Programming", "Basics", "Basic", "const values are fixed at compile time; readonly is set at run time."),
        Q("Which collection type guarantees unique elements?", "List<T>", "Queue<T>", "HashSet<T>", "Stack<T>", "C", "C# Programming", "Collections", "Intermediate", "HashSet<T> ignores duplicate additions."),
        Q("What does the 'await' keyword do?", "Blocks the thread", "Pauses the method until the task completes without blocking the thread", "Starts a new thread", "Cancels a task", "B", "C# Programming", "Async", "Intermediate", ""),
        Q("Which SQL clause filters groups after aggregation?", "WHERE", "ORDER BY", "HAVING", "GROUP BY", "C", "SQL and Advanced DBMS", "Queries", "Basic", "HAVING filters groups; WHERE filters rows before grouping."),
        Q("Which normal form removes transitive dependencies?", "1NF", "2NF", "3NF", "BCNF", "C", "Database Management Systems", "Normalization", "Intermediate", ""),
        Q("What does ACID stand for in databases?", "Atomicity, Consistency, Isolation, Durability", "Access, Control, Integrity, Data", "Availability, Consistency, Isolation, Distribution", "Atomicity, Concurrency, Integrity, Durability", "A", "Database Management Systems", "Transactions", "Basic", ""),
        Q("Which layer of the OSI model handles routing?", "Data link", "Network", "Transport", "Session", "B", "Computer Networks", "OSI model", "Basic", "Routers work at layer 3, the network layer."),
        Q("Which protocol resolves IP addresses to MAC addresses?", "DNS", "DHCP", "ARP", "ICMP", "C", "Computer Networks", "Protocols", "Intermediate", ""),
        Q("What is the default port for HTTPS?", "80", "21", "443", "8080", "C", "Computer Networks", "Protocols", "Basic", ""),
        Q("Which scheduling algorithm can cause starvation?", "Round robin", "First come first served", "Shortest job first", "None of these", "C", "Operating Systems", "Scheduling", "Intermediate", "Long jobs may wait forever if short jobs keep arriving."),
        Q("What is thrashing?", "Excessive paging that slows the system", "A disk failure", "A CPU overheating condition", "A deadlock", "A", "Operating Systems", "Memory", "Advanced", ""),
        Q("Which HTML element is used for the largest heading?", "<head>", "<h6>", "<h1>", "<header>", "C", "Web Development", "HTML", "Basic", ""),
        Q("Which HTTP status code means 'Not Found'?", "200", "301", "404", "500", "C", "Web Development", "HTTP", "Basic", ""),
        Q("Which CSS property changes the text colour?", "font-color", "color", "text-color", "foreground", "B", "Web Development", "CSS", "Basic", ""),
        Q("What does phishing try to obtain?", "Hardware", "Sensitive information such as passwords", "Network bandwidth", "Disk space", "B", "Cybersecurity", "Social engineering", "Basic", ""),
        Q("Which of these is an asymmetric encryption algorithm?", "AES", "DES", "RSA", "RC4", "C", "Cybersecurity", "Cryptography", "Intermediate", ""),
        Q("Which SDLC model is iterative and incremental?", "Waterfall", "Agile", "V-model", "Big bang", "B", "Software Engineering", "Process models", "Basic", ""),
        Q("What does a unit test check?", "The whole system", "A single unit of code in isolation", "User interface design", "Network speed", "B", "Software Engineering", "Testing", "Basic", ""),
        Q("Which number system uses base 16?", "Binary", "Octal", "Decimal", "Hexadecimal", "D", "Computer Fundamentals", "Number systems", "Basic", ""),
        Q("Which loop always runs at least once?", "for", "while", "do-while", "foreach", "C", "Programming Fundamentals", "Loops", "Basic", "The condition of a do-while loop is checked after the body runs."),
    };

    public static object?[][] SampleStudents() => new[]
    {
        S("CS2026101", "Ayesha Khan", "ayesha.khan@example.edu", "4", "Computer Science", "Active"),
        S("CS2026102", "Bilal Ahmed", "bilal.ahmed@example.edu", "4", "Computer Science", "Active"),
        S("SE2026103", "Fatima Noor", "fatima.noor@example.edu", "2", "Software Engineering", "Active"),
        S("SE2026104", "Hamza Ali", "", "2", "Software Engineering", "Active"),
        S("IT2026105", "Zainab Hussain", "zainab.hussain@example.edu", "6", "Information Technology", "Active"),
        S("IT2026106", "Usman Tariq", "usman.tariq@example.edu", "6", "Information Technology", "Inactive"),
        S("CS2026107", "Maryam Iqbal", "maryam.iqbal@example.edu", "4", "Computer Science", "Active"),
        S("CS2026108", "Ahmed Raza", "ahmed.raza@example.edu", "4", "Computer Science", "Active"),
        S("SE2026109", "Hira Saleem", "hira.saleem@example.edu", "2", "Software Engineering", "Active"),
        S("IT2026110", "Omar Farooq", "omar.farooq@example.edu", "6", "Information Technology", "Active"),
    };

    private static object?[] Q(params string[] v) => v.Cast<object?>().ToArray();
    private static object?[] S(params string[] v) => v.Cast<object?>().ToArray();

    /// <summary>Writes a template. populated = include sample rows; otherwise only one example row.</summary>
    public static void Write(string path, string entity, FileFormat format, bool populated)
    {
        bool questions = entity == ImportClient.Questions;
        var headers = questions ? QuestionHeaders : StudentHeaders;
        var sample = questions ? SampleQuestions() : SampleStudents();
        var rows = populated ? sample : sample.Take(1).ToArray();

        var main = new DataFile.Table(questions ? "Questions" : "Students", headers, rows);
        if (format == FileFormat.Excel)
        {
            var help = new DataFile.Table("Instructions", new[] { "Column", "Required", "Description", "Example" },
                questions ? QuestionInstructions : StudentInstructions);
            DataFile.Write(path, format, main, help);
        }
        else DataFile.Write(path, format, main);
    }

    public static string DefaultName(string entity, FileFormat format, bool populated) =>
        $"examcore-{entity.ToLowerInvariant()}-{(populated ? "sample" : "template")}{DataFile.Extension(format)}";
}

/// <summary>Datasets offered by the Export Center, built from the API with the chosen filters.</summary>
public static class ExportClient
{
    public sealed class Filters
    {
        public string? Search { get; set; }
        public string? Subject { get; set; }
        public string? Category { get; set; }
        public string? Difficulty { get; set; }
        public string? Department { get; set; }
        public string? Status { get; set; }       // "Active" / "Inactive" / null
        public int? ExamId { get; set; }
        public string? RollNumber { get; set; }
        public DateTime? FromLocal { get; set; }  // inclusive, local date
        public DateTime? ToLocal { get; set; }    // inclusive, local date
        public bool IncludeVoided { get; set; }
        public IReadOnlyCollection<int>? SelectedIds { get; set; }
    }

    public const string Students = "All students";
    public const string Questions = "Question bank";
    public const string Exams = "Examinations";
    public const string Results = "Examination results";
    public const string StudentResults = "Individual student results";
    public const string ExamReport = "Overall examination report";
    public const string ImportHistory = "Import history";
    public const string Catalog = "Subjects & categories";
    public const string Administrators = "Administrators";
    public const string Audit = "Audit log";

    public static readonly string[] Datasets = { Students, Questions, Exams, Results, StudentResults, ExamReport, ImportHistory, Catalog, Administrators, Audit };

    private static string Q(string? v) => Uri.EscapeDataString(v ?? "");
    private static string Utc(DateTime local) => local.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
    private static string DateRange(Filters f, string from = "fromUtc", string to = "toUtc")
    {
        var s = "";
        if (f.FromLocal.HasValue) s += $"&{from}={Q(Utc(f.FromLocal.Value.Date))}";
        if (f.ToLocal.HasValue) s += $"&{to}={Q(Utc(f.ToLocal.Value.Date.AddDays(1)))}";
        return s;
    }
    private static bool InRange(Filters f, DateTime utc) =>
        (!f.FromLocal.HasValue || utc.ToLocalTime() >= f.FromLocal.Value.Date) &&
        (!f.ToLocal.HasValue || utc.ToLocalTime() < f.ToLocal.Value.Date.AddDays(1));
    private static string Local(DateTime? utc) => utc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "";

    public static async Task<DataFile.Table> BuildAsync(string dataset, Filters f)
    {
        var notes = new List<string> { $"Exported {DateTime.Now:dd MMM yyyy HH:mm} from {ApiClient.BaseUrl}" };
        switch (dataset)
        {
            case Students:
            {
                var url = "api/students?x=1";
                if (!string.IsNullOrWhiteSpace(f.Search)) url += $"&search={Q(f.Search)}";
                if (!string.IsNullOrWhiteSpace(f.Department)) url += $"&department={Q(f.Department)}";
                if (f.Status is "Active" or "Inactive") url += $"&active={(f.Status == "Active" ? "true" : "false")}";
                url += DateRange(f, "createdFromUtc", "createdToUtc");
                var rows = await ApiClient.Get<List<StudentRow>>(url) ?? new();
                if (f.SelectedIds is { Count: > 0 }) rows = rows.Where(s => f.SelectedIds.Contains(s.Id)).ToList();
                // Same column names as the import template, so an export can be edited and re-imported.
                return new DataFile.Table("Students", new[] { "RollNumber", "FullName", "Email", "Class", "Department", "Status", "Created" },
                    rows.OrderBy(s => s.RollNumber).Select(s => new object?[] { s.RollNumber, s.FullName, s.Email, s.Semester, s.Department, s.IsActive ? "Active" : "Inactive", Local(s.CreatedAtUtc) }).ToList(),
                    Note(notes, f));
            }
            case Questions:
            {
                var url = $"api/questions?includeInactive={(f.Status == "Active" ? "false" : "true")}";
                if (!string.IsNullOrWhiteSpace(f.Subject)) url += $"&subject={Q(f.Subject)}";
                if (!string.IsNullOrWhiteSpace(f.Category)) url += $"&category={Q(f.Category)}";
                if (!string.IsNullOrWhiteSpace(f.Difficulty)) url += $"&difficulty={Q(f.Difficulty)}";
                if (!string.IsNullOrWhiteSpace(f.Search)) url += $"&search={Q(f.Search)}";
                url += DateRange(f, "createdFromUtc", "createdToUtc");
                var rows = await ApiClient.Get<List<QuestionRow>>(url) ?? new();
                if (f.Status == "Inactive") rows = rows.Where(q => !q.IsActive).ToList();
                if (f.SelectedIds is { Count: > 0 }) rows = rows.Where(q => f.SelectedIds.Contains(q.Id)).ToList();
                return new DataFile.Table("Question bank",
                    new[] { "QuestionText", "OptionA", "OptionB", "OptionC", "OptionD", "CorrectAnswer", "Subject", "Category", "Difficulty", "Explanation", "Status", "Id" },
                    rows.OrderBy(q => q.Id).Select(q => new object?[] { q.Text, q.OptionA, q.OptionB, q.OptionC, q.OptionD, q.CorrectOption, q.Subject, q.Topic, q.Difficulty, q.Explanation, q.IsActive ? "Active" : "Inactive", q.Id }).ToList(),
                    Note(notes, f));
            }
            case Exams:
            {
                var rows = (await ApiClient.Get<List<ExamRow>>("api/exams") ?? new())
                    .Where(e => !f.FromLocal.HasValue && !f.ToLocal.HasValue || InRange(f, e.CreatedAtUtc))
                    .Where(e => string.IsNullOrWhiteSpace(f.Search) || e.Title.Contains(f.Search, StringComparison.OrdinalIgnoreCase))
                    .Where(e => string.IsNullOrWhiteSpace(f.Subject) || e.Subject == f.Subject)
                    .ToList();
                // Access codes are left out on purpose: they are announced in the lab, not distributed in files.
                return new DataFile.Table("Examinations",
                    new[] { "Id", "Title", "Subject", "Difficulty", "Questions", "Duration (min)", "Marks per question", "Pass mark %", "Status", "Opens", "Closes", "Attempts", "Created" },
                    rows.Select(e => new object?[] { e.Id, e.Title, e.Subject.Length == 0 ? "All subjects" : e.Subject, e.Difficulty.Length == 0 ? "Any" : e.Difficulty,
                        e.QuestionCount, e.DurationMinutes, e.MarksPerQuestion, e.PassingPercentage, e.IsPublished ? "Published" : "Draft",
                        Local(e.AvailableFromUtc), Local(e.AvailableUntilUtc), e.Attempts, Local(e.CreatedAtUtc) }).ToList(),
                    Note(notes, f));
            }
            case Results:
            case StudentResults:
            {
                if (dataset == StudentResults && string.IsNullOrWhiteSpace(f.RollNumber))
                    throw new ApiException("Enter the student's roll number.");
                var rows = await ResultsAsync(f, dataset == StudentResults ? f.RollNumber : null);
                var title = dataset == StudentResults
                    ? $"Results for {(rows.FirstOrDefault()?.StudentName ?? f.RollNumber)} ({f.RollNumber})"
                    : "Examination results";
                return new DataFile.Table(title,
                    new[] { "Student", "Roll number", "Exam", "Status", "Started", "Submitted", "Correct", "Total", "Score", "Max score", "Percentage", "Result" },
                    rows.Select(r => new object?[] { r.StudentName, r.RollNumber, r.ExamTitle, StatusText(r.Status), Local(r.StartedAtUtc), Local(r.SubmittedAtUtc),
                        r.CorrectAnswers, r.TotalQuestions, r.Score, r.MaxScore, r.Percentage, r.Passed switch { true => "Pass", false => "Fail", _ => "" } }).ToList(),
                    Note(notes, f));
            }
            case ExamReport:
            {
                var rows = await ResultsAsync(f, null);
                var report = rows.GroupBy(r => (r.ExamId, r.ExamTitle)).OrderBy(g => g.Key.ExamTitle).Select(g =>
                {
                    var graded = g.Where(r => r.Passed.HasValue).ToList();
                    return new object?[]
                    {
                        g.Key.ExamTitle, g.Count(), graded.Count, g.Count(r => r.Status == "InProgress"),
                        graded.Count == 0 ? null : Math.Round(graded.Average(r => r.Percentage), 2),
                        graded.Count == 0 ? null : graded.Max(r => r.Percentage),
                        graded.Count == 0 ? null : graded.Min(r => r.Percentage),
                        graded.Count(r => r.Passed == true), graded.Count(r => r.Passed == false),
                        graded.Count == 0 ? null : Math.Round(graded.Count(r => r.Passed == true) * 100m / graded.Count, 1)
                    };
                }).ToList();
                return new DataFile.Table("Overall examination report",
                    new[] { "Exam", "Attempts", "Completed", "In progress", "Average %", "Highest %", "Lowest %", "Passed", "Failed", "Pass rate %" },
                    report, Note(notes, f));
            }
            case ImportHistory:
            {
                var rows = await ApiClient.Get<List<ImportBatchRow>>("api/import/history?take=5000" + DateRange(f)) ?? new();
                return new DataFile.Table("Import history",
                    new[] { "Import ID", "Date", "Administrator", "Entity", "File", "Type", "Total rows", "Inserted", "Invalid", "Duplicates", "Skipped", "Status", "Message" },
                    rows.Select(b => new object?[] { b.Id, Local(b.AtUtc), b.Actor, b.EntityType, b.FileName, b.FileType, b.TotalRows, b.InsertedRows, b.FailedRows, b.DuplicateRows, b.SkippedRows, b.Status, b.Message }).ToList(),
                    Note(notes, f));
            }
            case Catalog:
            {
                var c = await ApiClient.Get<CatalogData>("api/data/catalog") ?? throw new ApiException("No catalog returned.");
                var rows = new List<object?[]>();
                rows.AddRange(c.Subjects.Select(x => new object?[] { "Subject", x.Name, "", x.Total, x.Active, x.UsedByExams }));
                rows.AddRange(c.Categories.Select(x => new object?[] { "Category", x.Name, x.Parent, x.Total, x.Active, null }));
                rows.AddRange(c.Difficulties.Select(x => new object?[] { "Difficulty", x.Name, "", x.Total, x.Active, x.UsedByExams }));
                rows.AddRange(c.Departments.Select(x => new object?[] { "Department", x.Name, "", x.Total, x.Active, null }));
                rows.AddRange(c.Classes.Select(x => new object?[] { "Class", x.Name, "", x.Total, x.Active, null }));
                return new DataFile.Table("Subjects and categories", new[] { "Kind", "Name", "Subject", "Records", "Active", "Exams" }, rows, notes);
            }
            case Administrators:
            {
                // Only non-sensitive fields: passwords and hashes never leave the server.
                var rows = await ApiClient.Get<List<AdminRow>>("api/admin/admins") ?? new();
                return new DataFile.Table("Administrators", new[] { "Username", "Status", "Created", "Last sign-in" },
                    rows.Select(a => new object?[] { a.Username, a.IsActive ? "Active" : "Disabled", Local(a.CreatedAtUtc), Local(a.LastLoginAtUtc) }).ToList(), notes);
            }
            case Audit:
            {
                var rows = (await ApiClient.Get<List<AuditRow>>("api/admin/audit?take=2000") ?? new())
                    .Where(a => InRange(f, a.AtUtc))
                    .Where(a => string.IsNullOrWhiteSpace(f.Search) || a.Action.Contains(f.Search, StringComparison.OrdinalIgnoreCase) ||
                                a.Actor.Contains(f.Search, StringComparison.OrdinalIgnoreCase) || a.Details.Contains(f.Search, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return new DataFile.Table("Audit log", new[] { "Time", "Actor", "Action", "Details", "IP address" },
                    rows.Select(a => new object?[] { Local(a.AtUtc), a.Actor, a.Action, a.Details, a.IpAddress }).ToList(), Note(notes, f));
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(dataset));
        }
    }

    private static async Task<List<ResultRow>> ResultsAsync(Filters f, string? rollNumber)
    {
        var url = $"api/results?includeVoided={(f.IncludeVoided ? "true" : "false")}";
        if (f.ExamId.HasValue) url += $"&examId={f.ExamId.Value}";
        if (!string.IsNullOrWhiteSpace(rollNumber)) url += $"&rollNumber={Q(rollNumber)}";
        if (!string.IsNullOrWhiteSpace(f.Search)) url += $"&search={Q(f.Search)}";
        url += DateRange(f);
        return await ApiClient.Get<List<ResultRow>>(url) ?? new();
    }

    private static IReadOnlyList<string> Note(List<string> notes, Filters f)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(f.Search)) parts.Add($"search \"{f.Search}\"");
        if (!string.IsNullOrWhiteSpace(f.Subject)) parts.Add($"subject {f.Subject}");
        if (!string.IsNullOrWhiteSpace(f.Category)) parts.Add($"category {f.Category}");
        if (!string.IsNullOrWhiteSpace(f.Difficulty)) parts.Add($"difficulty {f.Difficulty}");
        if (!string.IsNullOrWhiteSpace(f.Department)) parts.Add($"department {f.Department}");
        if (!string.IsNullOrWhiteSpace(f.Status)) parts.Add(f.Status.ToLowerInvariant() + " only");
        if (f.FromLocal.HasValue) parts.Add($"from {f.FromLocal:dd MMM yyyy}");
        if (f.ToLocal.HasValue) parts.Add($"to {f.ToLocal:dd MMM yyyy}");
        if (f.SelectedIds is { Count: > 0 }) parts.Add($"{f.SelectedIds.Count} selected record(s)");
        var list = new List<string>(notes);
        if (parts.Count > 0) list.Add("Filters: " + string.Join(", ", parts));
        return list;
    }

    public static string StatusText(string status) => status switch
    {
        "InProgress" => "In progress",
        "AutoSubmitted" => "Time expired",
        _ => status
    };
}
