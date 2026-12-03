using System.Text.Json;
using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Services;

public sealed class ImportException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>
/// Server-side validation and saving for the Import Center. The admin console reads the file
/// (Excel, CSV or JSON) and sends the rows; everything that decides what is saved happens here.
/// </summary>
public sealed class ImportService(ExamDbContext db, AuditService audit)
{
    public const string Students = "Students";
    public const string Questions = "Questions";
    public const int MaxRows = 20_000;

    public static class RowStatus
    {
        public const string Valid = "Valid";
        public const string Invalid = "Invalid";
        public const string Duplicate = "Duplicate";
    }

    private sealed record Field(string Name, bool Required, params string[] Aliases);

    private static readonly Field[] StudentFields =
    {
        new("RollNumber", true, "rollnumber", "rollno", "roll", "studentid", "registrationnumber", "regno", "registrationno"),
        new("FullName", true, "fullname", "name", "studentname"),
        new("Email", false, "email", "emailaddress", "mail"),
        new("Class", false, "class", "semester", "section", "batch"),
        new("Department", false, "department", "dept", "program", "programme", "course", "degree"),
        new("Status", false, "status", "active", "isactive"),
    };

    private static readonly Field[] QuestionFields =
    {
        new("QuestionText", true, "questiontext", "question", "text", "statement", "questionstatement"),
        new("OptionA", true, "optiona", "a", "option1", "choicea"),
        new("OptionB", true, "optionb", "b", "option2", "choiceb"),
        new("OptionC", true, "optionc", "c", "option3", "choicec"),
        new("OptionD", true, "optiond", "d", "option4", "choiced"),
        new("CorrectAnswer", true, "correctanswer", "correctoption", "correct", "answer", "key", "answerkey"),
        new("Subject", false, "subject", "course"),
        new("Category", false, "category", "topic", "chapter", "unit"),
        new("Difficulty", false, "difficulty", "level", "difficultylevel"),
        new("Explanation", false, "explanation", "rationale", "reason", "solution"),
    };

    /// <summary>Columns that are recognised but not stored, with the reason shown in the preview.</summary>
    private static readonly Dictionary<string, string> KnownIgnored = new()
    {
        ["marks"] = "Marks (marks are set per exam: \"Marks per question\")",
        ["mark"] = "Marks (marks are set per exam: \"Marks per question\")",
        ["id"] = "Id (new records always get a new id)",
        ["questionid"] = "QuestionId (new records always get a new id)",
    };

    public static string NormalizeEntity(string? entity) =>
        string.Equals(entity, Students, StringComparison.OrdinalIgnoreCase) ? Students :
        string.Equals(entity, Questions, StringComparison.OrdinalIgnoreCase) ? Questions :
        throw new ImportException(400, "Entity type must be Students or Questions.");

    private sealed class RowWork
    {
        public required int RowNumber { get; init; }
        public string Status { get; set; } = RowStatus.Valid;
        public List<string> Messages { get; } = new();
        public string Summary { get; set; } = "";
        public Student? Student { get; set; }
        public Question? Question { get; set; }
        public ImportRowResult ToResult() => new(RowNumber, Status, Messages, Summary);
    }

    private sealed class Analysis
    {
        public required string Entity { get; init; }
        public List<RowWork> Rows { get; } = new();
        public List<string> Mapped { get; } = new();
        public List<string> Missing { get; } = new();
        public List<string> Ignored { get; } = new();
        public int Count(string status) => Rows.Count(r => r.Status == status);
    }

    // ------------------------------------------------------------------ public API

    public async Task<ImportPreviewDto> PreviewAsync(ImportRequest request, CancellationToken ct)
    {
        var analysis = await AnalyzeAsync(request, ct);
        DateTime? previous = null;
        if (!string.IsNullOrWhiteSpace(request.FileHash))
        {
            previous = await db.ImportBatches
                .Where(b => b.EntityType == analysis.Entity && b.FileHash == request.FileHash && b.InsertedRows > 0)
                .OrderByDescending(b => b.Id)
                .Select(b => (DateTime?)b.AtUtc)
                .FirstOrDefaultAsync(ct);
        }

        int valid = analysis.Count(RowStatus.Valid);
        return new ImportPreviewDto(analysis.Entity, analysis.Rows.Count, valid,
            analysis.Count(RowStatus.Invalid), analysis.Count(RowStatus.Duplicate),
            valid, analysis.Rows.Count - valid,
            analysis.Mapped, analysis.Missing, analysis.Ignored,
            analysis.Rows.Select(r => r.ToResult()).ToList(), previous);
    }

    /// <summary>
    /// Re-validates the rows and inserts every valid one in a single transaction. Invalid and
    /// duplicate rows are skipped and listed in the import's error report. Never partially saves.
    /// </summary>
    public async Task<ImportResultDto> CommitAsync(ImportRequest request, CancellationToken ct)
    {
        var entity = NormalizeEntity(request.EntityType);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // One import per entity at a time (across every admin PC), so two simultaneous imports
        // of the same file cannot both pass the duplicate check.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"EXEC sp_getapplock @Resource = {"import:" + entity}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 60000", ct);

        var analysis = await AnalyzeAsync(request, ct);
        var valid = analysis.Rows.Where(r => r.Status == RowStatus.Valid).ToList();
        var problems = analysis.Rows.Where(r => r.Status != RowStatus.Valid).ToList();
        var now = DateTime.UtcNow;

        var batch = new ImportBatch
        {
            AtUtc = now,
            Actor = Truncate(audit.CurrentActor() ?? "admin", 100),
            EntityType = entity,
            FileName = Truncate(Path.GetFileName(RecordRules.Clean(request.FileName)), 260),
            FileType = Truncate(RecordRules.Clean(request.FileType).TrimStart('.').ToUpperInvariant(), 10),
            FileHash = Truncate(RecordRules.Clean(request.FileHash), 64),
            TotalRows = analysis.Rows.Count,
            FailedRows = analysis.Count(RowStatus.Invalid),
            DuplicateRows = analysis.Count(RowStatus.Duplicate),
            SkippedRows = problems.Count,
            ErrorReport = JsonSerializer.Serialize(problems.Select(r => r.ToResult()))
        };

        try
        {
            if (entity == Students)
                foreach (var r in valid) { r.Student!.CreatedAtUtc = now; db.Students.Add(r.Student); }
            else
                foreach (var r in valid) { r.Question!.CreatedAtUtc = now; db.Questions.Add(r.Question); }

            batch.InsertedRows = valid.Count;
            batch.Status = valid.Count == 0 ? ImportStatus.Failed
                : problems.Count > 0 ? ImportStatus.CompletedWithErrors
                : ImportStatus.Completed;
            batch.Message = valid.Count == 0
                ? (analysis.Missing.Count > 0 ? $"Missing column(s): {string.Join(", ", analysis.Missing)}." : "No valid rows to import.")
                : $"{valid.Count:N0} {entity.ToLowerInvariant()} imported" + (problems.Count > 0 ? $", {problems.Count:N0} row(s) skipped." : ".");

            db.ImportBatches.Add(batch);
            audit.Record($"Import.{entity}",
                $"{batch.FileName} ({batch.FileType}): {batch.InsertedRows} inserted, {batch.FailedRows} invalid, {batch.DuplicateRows} duplicate");
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
        {
            await tx.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();

            // Nothing from the file was saved; record the failed attempt so it shows in Import History.
            batch.Id = 0;
            batch.InsertedRows = 0;
            batch.Status = ImportStatus.Failed;
            batch.Message = Truncate("The import was rolled back: " + (ex.InnerException?.Message ?? ex.Message), 500);
            db.ImportBatches.Add(batch);
            await db.SaveChangesAsync(CancellationToken.None);
            throw new ImportException(409, batch.Message + " No records were saved.");
        }

        return new ImportResultDto(batch.Id, batch.Status, batch.Message, batch.TotalRows, batch.InsertedRows,
            batch.FailedRows, batch.DuplicateRows, batch.SkippedRows, analysis.Rows.Select(r => r.ToResult()).ToList());
    }

    // ------------------------------------------------------------------ analysis

    private async Task<Analysis> AnalyzeAsync(ImportRequest request, CancellationToken ct)
    {
        var entity = NormalizeEntity(request.EntityType);
        if (request.Rows is null || request.Rows.Count == 0)
            throw new ImportException(400, "The file does not contain any data rows.");
        if (request.Rows.Count > MaxRows)
            throw new ImportException(400, $"A single import can contain at most {MaxRows:N0} rows. Split the file and import it in parts.");

        var analysis = new Analysis { Entity = entity };
        var fields = entity == Students ? StudentFields : QuestionFields;

        // Map the file's headers (any order, any spelling from the alias list) to fields.
        var headers = request.Rows.SelectMany(r => r.Values.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var map = new Dictionary<string, string>(); // field -> header
        foreach (var header in headers)
        {
            var key = HeaderKey(header);
            var field = fields.FirstOrDefault(f => f.Aliases.Contains(key));
            if (field != null && !map.ContainsKey(field.Name))
            {
                map[field.Name] = header;
                analysis.Mapped.Add(header == field.Name ? field.Name : $"{header} → {field.Name}");
            }
            else if (key.Length > 0)
            {
                analysis.Ignored.Add(KnownIgnored.TryGetValue(key, out var why) ? why : header);
            }
        }
        analysis.Missing.AddRange(fields.Where(f => f.Required && !map.ContainsKey(f.Name)).Select(f => f.Name));

        string? Get(ImportRowDto row, string field) =>
            map.TryGetValue(field, out var header) && row.Values.TryGetValue(header, out var v) ? v : null;

        foreach (var row in request.Rows.OrderBy(r => r.RowNumber))
        {
            var work = new RowWork { RowNumber = row.RowNumber };
            analysis.Rows.Add(work);

            if (analysis.Missing.Count > 0)
            {
                work.Status = RowStatus.Invalid;
                work.Messages.Add($"The file has no {string.Join(", ", analysis.Missing)} column. Use the template.");
                continue;
            }

            if (entity == Students)
            {
                var (student, errors) = RecordRules.BuildStudent(new RecordRules.StudentInput(
                    Get(row, "FullName"), Get(row, "RollNumber"), Get(row, "Department"),
                    Get(row, "Class"), Get(row, "Email"), Get(row, "Status")));
                work.Summary = $"{RecordRules.Clean(Get(row, "RollNumber"))} · {RecordRules.Clean(Get(row, "FullName"))}".Trim(' ', '·');
                work.Student = student;
                if (errors.Count > 0) { work.Status = RowStatus.Invalid; work.Messages.AddRange(errors); }
            }
            else
            {
                var (question, errors) = RecordRules.BuildQuestion(new RecordRules.QuestionInput(
                    Get(row, "QuestionText"), Get(row, "OptionA"), Get(row, "OptionB"), Get(row, "OptionC"), Get(row, "OptionD"),
                    Get(row, "CorrectAnswer"), Get(row, "Subject"), Get(row, "Category"), Get(row, "Difficulty"), Get(row, "Explanation")));
                var text = RecordRules.Clean(Get(row, "QuestionText"));
                work.Summary = text.Length <= 90 ? text : text[..90] + "…";
                work.Question = question;
                if (errors.Count > 0) { work.Status = RowStatus.Invalid; work.Messages.AddRange(errors); }
            }
        }

        if (entity == Students) await FindStudentDuplicatesAsync(analysis, ct);
        else await FindQuestionDuplicatesAsync(analysis, ct);

        return analysis;
    }

    private async Task FindStudentDuplicatesAsync(Analysis analysis, CancellationToken ct)
    {
        var candidates = analysis.Rows.Where(r => r.Student != null).ToList();

        // Within the file: the first row with a roll number / email wins.
        var rolls = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var emails = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in candidates)
        {
            if (rolls.TryGetValue(r.Student!.RollNumber, out var first))
                MarkDuplicate(r, $"Roll number {r.Student.RollNumber} already appears in row {first}.");
            else rolls[r.Student.RollNumber] = r.RowNumber;

            if (r.Student.Email.Length > 0)
            {
                if (emails.TryGetValue(r.Student.Email, out var firstEmail))
                    MarkDuplicate(r, $"Email {r.Student.Email} already appears in row {firstEmail}.");
                else emails[r.Student.Email] = r.RowNumber;
            }
        }

        // Against the database (chunked, parameterised IN lists).
        var rollList = rolls.Keys.ToList();
        var existingRolls = new Dictionary<string, (int Id, string Name)>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in rollList.Chunk(1000))
        {
            var found = await db.Students.Where(s => chunk.Contains(s.RollNumber))
                .Select(s => new { s.Id, s.RollNumber, s.FullName }).ToListAsync(ct);
            foreach (var f in found) existingRolls[f.RollNumber] = (f.Id, f.FullName);
        }

        var emailList = emails.Keys.ToList();
        var existingEmails = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in emailList.Chunk(1000))
        {
            var found = await db.Students.Where(s => s.Email != "" && chunk.Contains(s.Email))
                .Select(s => new { s.Email, s.RollNumber }).ToListAsync(ct);
            foreach (var f in found) existingEmails[f.Email] = f.RollNumber;
        }

        foreach (var r in candidates)
        {
            if (existingRolls.TryGetValue(r.Student!.RollNumber, out var existing))
                MarkDuplicate(r, $"Roll number {r.Student.RollNumber} already exists in the database (student #{existing.Id}, {existing.Name}).");
            if (r.Student.Email.Length > 0 && existingEmails.TryGetValue(r.Student.Email, out var owner))
                MarkDuplicate(r, $"Email {r.Student.Email} is already used by student {owner}.");
        }
    }

    private async Task FindQuestionDuplicatesAsync(Analysis analysis, CancellationToken ct)
    {
        var candidates = analysis.Rows.Where(r => r.Question != null).ToList();

        var keys = new Dictionary<string, int>();
        foreach (var r in candidates)
        {
            var key = RecordRules.QuestionKey(r.Question!.Subject, r.Question.Text);
            if (keys.TryGetValue(key, out var first))
                MarkDuplicate(r, $"Same question as row {first}.");
            else keys[key] = r.RowNumber;
        }

        // Compare with questions already in the bank for the same subjects (active or not).
        var subjects = candidates.Select(r => r.Question!.Subject).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var existing = new Dictionary<string, int>();
        foreach (var chunk in subjects.Chunk(200))
        {
            var rows = await db.Questions.AsNoTracking()
                .Where(q => chunk.Contains(q.Subject))
                .Select(q => new { q.Id, q.Subject, q.Text })
                .ToListAsync(ct);
            foreach (var q in rows) existing.TryAdd(RecordRules.QuestionKey(q.Subject, q.Text), q.Id);
        }

        foreach (var r in candidates)
        {
            if (existing.TryGetValue(RecordRules.QuestionKey(r.Question!.Subject, r.Question.Text), out var id))
                MarkDuplicate(r, $"This question is already in the question bank (question #{id}).");
        }
    }

    private static void MarkDuplicate(RowWork row, string message)
    {
        if (row.Status == RowStatus.Invalid) return;
        row.Status = RowStatus.Duplicate;
        row.Messages.Add(message);
    }

    private static string HeaderKey(string header) =>
        new string(header.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    // ------------------------------------------------------------------ history

    public static ImportBatchDto ToDto(ImportBatch b) => new(b.Id, b.AtUtc, b.Actor, b.EntityType, b.FileName, b.FileType,
        b.TotalRows, b.InsertedRows, b.FailedRows, b.DuplicateRows, b.SkippedRows, b.Status, b.Message);

    public static IReadOnlyList<ImportRowResult> ReadErrors(string json)
    {
        try { return JsonSerializer.Deserialize<List<ImportRowResult>>(json) ?? new(); }
        catch (JsonException) { return new List<ImportRowResult>(); }
    }
}
