using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ExamPro.WinForms.Files;

/// <summary>
/// --import-questions [--dry-run] [--subject NAME] [--report FILE] FILE
/// Imports an MCQ file (Excel / CSV / JSON) through the normal server import: every row validated,
/// duplicates (in the file and in the bank) skipped, valid rows saved in one transaction, recorded
/// in Import History. --subject sets the subject for rows whose file has no Subject column (or an
/// empty subject), so exams can draw these questions by subject.
/// </summary>
public static class QuestionFileImport
{
    private static readonly string[] SubjectHeaders = { "subject", "course" };

    public static async Task<int> RunAsync(string[] args)
    {
        bool dryRun = args.Contains("--dry-run");
        string? subject = null, reportPath = null, file = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dry-run") continue;
            if (args[i] == "--subject" && i + 1 < args.Length) { subject = args[++i].Trim(); continue; }
            if (args[i] == "--report" && i + 1 < args.Length) { reportPath = args[++i]; continue; }
            file = args[i];
        }
        if (file == null) { Console.WriteLine("No file given."); return 2; }
        ApiClient.CurrentAdmin ??= "question-import";

        var data = await Task.Run(() => DataFile.Read(file));
        int subjectCol = data.Headers.FindIndex(h => SubjectHeaders.Contains(new string(h.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant()));
        int filled = 0;
        if (!string.IsNullOrEmpty(subject))
        {
            if (subjectCol < 0)
            {
                data.Headers.Add("Subject");
                subjectCol = data.Headers.Count - 1;
            }
            for (int r = 0; r < data.Rows.Count; r++)
            {
                var (number, cells) = data.Rows[r];
                if (cells.Length <= subjectCol) Array.Resize(ref cells, data.Headers.Count);
                for (int c = 0; c < cells.Length; c++) cells[c] ??= "";
                if (cells[subjectCol].Trim().Length == 0) { cells[subjectCol] = subject; filled++; }
                data.Rows[r] = (number, cells);
            }
        }

        var before = await ApiClient.Get<QuestionBankSummary>("api/questions/bank-summary");
        var preview = await ImportClient.PreviewAsync(ImportClient.Questions, data);
        ImportResult? result = null;
        if (!dryRun && preview.ToInsert > 0)
            result = await ImportClient.CommitAsync(ImportClient.Questions, data);
        var after = await ApiClient.Get<QuestionBankSummary>("api/questions/bank-summary");

        var sb = new StringBuilder();
        sb.AppendLine("QUESTION IMPORT SUMMARY");
        sb.AppendLine(new string('=', 60));
        sb.AppendLine($"File ................................ {data.FileName} ({data.Rows.Count:N0} data rows)");
        sb.AppendLine($"Server: {ApiClient.BaseUrl}");
        sb.AppendLine($"Columns used: {string.Join(", ", preview.MappedColumns)}");
        if (preview.IgnoredColumns.Count > 0) sb.AppendLine($"Not stored (no matching field): {string.Join("; ", preview.IgnoredColumns)}");
        if (preview.MissingColumns.Count > 0) sb.AppendLine($"MISSING REQUIRED COLUMNS: {string.Join(", ", preview.MissingColumns)}");
        if (filled > 0) sb.AppendLine($"Subject \"{subject}\" set on {filled:N0} row(s) that had none.");
        sb.AppendLine();
        sb.AppendLine($"Rows in file ........................ {preview.TotalRows,6:N0}");
        sb.AppendLine($"Valid ............................... {preview.ValidRows,6:N0}");
        sb.AppendLine($"Invalid (skipped) ................... {preview.InvalidRows,6:N0}");
        sb.AppendLine($"Duplicates (skipped) ................ {preview.DuplicateRows,6:N0}");
        sb.AppendLine($"Imported ............................ {(result?.InsertedRows ?? 0),6:N0}{(result == null ? (dryRun ? "   (dry run: nothing saved)" : "   (nothing to import)") : "")}");
        if (before != null && after != null)
            sb.AppendLine($"Question bank ....................... {before.Total:N0} -> {after.Total:N0} question(s), {after.Active:N0} active");
        if (result != null) sb.AppendLine($"Import History entry ................ #{result.ImportId} ({result.Status})");
        if (preview.PreviouslyImportedAtUtc.HasValue)
            sb.AppendLine($"Note: this exact file was already imported on {preview.PreviouslyImportedAtUtc.Value.ToLocalTime():dd MMM yyyy HH:mm}.");

        var problems = (result?.Rows ?? preview.Rows).Where(r => r.Status != "Valid").OrderBy(r => r.RowNumber).ToList();
        if (problems.Count > 0)
        {
            sb.AppendLine().AppendLine("ROWS NOT IMPORTED:");
            foreach (var p in problems) sb.AppendLine($"  Row {p.RowNumber} [{p.Status}] {p.Summary} :: {string.Join(" ", p.Messages)}");
        }

        var report = sb.ToString();
        Console.WriteLine(report);
        if (reportPath != null) File.WriteAllText(reportPath, report, new UTF8Encoding(true));
        return preview.MissingColumns.Count > 0 ? 1 : 0;
    }
}
