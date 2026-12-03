using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ExamPro.WinForms.Files;

/// <summary>
/// Imports students from several files at once (Excel / CSV / JSON) as ONE import:
/// rows are merged, roll numbers normalised for comparison (display kept as written), listed roll
/// numbers excluded, the same student appearing in several files imported once, and a roll number
/// with two genuinely different names reported as a conflict and skipped instead of guessed.
/// The merged rows then go through the normal server import (validation, database duplicate check,
/// one transaction, Import History).
/// </summary>
public static class StudentBatchImport
{
    public sealed record SourceRow(string File, int Row, string Roll, string Name, string Department, string Class, string Email);

    public sealed class Plan
    {
        public List<string> Files { get; } = new();
        public List<string> FileNotes { get; } = new();
        public int TotalRows { get; set; }
        public List<SourceRow> ToImport { get; } = new();
        public List<(SourceRow Row, string Reason)> Invalid { get; } = new();
        public List<(SourceRow Row, SourceRow KeptFrom)> DuplicatesInFiles { get; } = new();
        public List<(SourceRow Row, string Existing)> AlreadyInDatabase { get; } = new();
        public List<SourceRow> Excluded { get; } = new();
        public List<(string Roll, List<SourceRow> Rows)> Conflicts { get; } = new();
        public List<(string Roll, List<string> Spellings, string Kept)> CaseOnlyDifferences { get; } = new();
        public string? RollPattern { get; set; }
    }

    private static readonly string[] RollHeaders = { "rollnumber", "rollno", "roll", "studentid", "registrationnumber", "regno" };
    private static readonly string[] NameHeaders = { "fullname", "name", "studentname" };
    private static readonly string[] DepartmentHeaders = { "department", "dept", "course", "program", "programme" };
    private static readonly string[] ClassHeaders = { "class", "semester", "section" };
    private static readonly string[] EmailHeaders = { "email", "emailaddress" };

    /// <summary>Comparison key: trimmed, no spaces, any dash → '-', upper case. Never shown to users.</summary>
    public static string RollKey(string roll)
    {
        var s = (roll ?? "").Trim();
        foreach (var dash in new[] { '‐', '‑', '‒', '–', '—', '−' }) s = s.Replace(dash, '-');
        return Regex.Replace(s, @"\s+", "").ToUpperInvariant();
    }

    private static string NameKey(string name) => Regex.Replace((name ?? "").Trim(), @"\s+", " ").ToUpperInvariant();
    private static string Key(string header) => new string(header.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    /// <summary>Reads and merges the files and compares them with the students already registered. Saves nothing.</summary>
    public static async Task<Plan> AnalyzeAsync(IEnumerable<string> paths, IEnumerable<string> excludedRolls, IEnumerable<StudentRow> existing)
    {
        var plan = new Plan();
        var exclude = new HashSet<string>(excludedRolls.Select(RollKey));
        var rows = new List<SourceRow>();

        foreach (var path in paths)
        {
            var data = await Task.Run(() => DataFile.Read(path));
            var name = Path.GetFileName(path);
            plan.Files.Add(name);
            int Col(string[] keys) => data.Headers.FindIndex(h => keys.Contains(Key(h)));
            int roll = Col(RollHeaders), full = Col(NameHeaders), dept = Col(DepartmentHeaders), cls = Col(ClassHeaders), mail = Col(EmailHeaders);
            if (roll < 0 || full < 0)
            {
                plan.FileNotes.Add($"{name}: no Roll Number / Name columns found ({string.Join(", ", data.Headers)}) - file skipped.");
                continue;
            }
            var ignored = data.Headers.Where((h, i) => i != roll && i != full && i != dept && i != cls && i != mail).ToList();
            plan.FileNotes.Add($"{name}: {data.Rows.Count} row(s); columns used: {data.Headers[roll]}, {data.Headers[full]}" +
                               (dept >= 0 ? $", {data.Headers[dept]} -> Department" : "") + (cls >= 0 ? $", {data.Headers[cls]} -> Class" : "") +
                               (ignored.Count > 0 ? $"; not stored (no matching field): {string.Join(", ", ignored)}" : ""));
            string Cell(string[] c, int i) => i >= 0 && i < c.Length ? c[i].Trim() : "";
            foreach (var (number, cells) in data.Rows)
                rows.Add(new SourceRow(name, number, Cell(cells, roll), Cell(cells, full), Cell(cells, dept), Cell(cells, cls), Cell(cells, mail)));
        }
        plan.TotalRows = rows.Count;

        // Roll-number format: learned from the source files (e.g. 8 digits, '-', 3 digits).
        var shapes = rows.Where(r => r.Roll.Length > 0).GroupBy(r => Regex.Replace(RollKey(r.Roll), @"\d", "9")).OrderByDescending(g => g.Count()).ToList();
        Regex? pattern = null;
        if (shapes.Count > 0 && shapes[0].Count() * 10 >= rows.Count * 9)
        {
            plan.RollPattern = shapes[0].Key;
            pattern = new Regex("^" + Regex.Escape(shapes[0].Key).Replace("9", @"\d") + "$");
        }

        var existingByKey = existing.GroupBy(s => RollKey(s.RollNumber)).ToDictionary(g => g.Key, g => g.First());
        var groups = new Dictionary<string, List<SourceRow>>();
        foreach (var r in rows)
        {
            var key = RollKey(r.Roll);
            if (key.Length == 0) { plan.Invalid.Add((r, "Roll number is empty.")); continue; }
            if (r.Name.Length == 0) { plan.Invalid.Add((r, "Student name is empty.")); continue; }
            if (pattern != null && !pattern.IsMatch(key)) { plan.Invalid.Add((r, $"Roll number \"{r.Roll}\" does not match the format of the other roll numbers ({plan.RollPattern}).")); continue; }
            if (exclude.Contains(key)) { plan.Excluded.Add(r); continue; }
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<SourceRow>();
            list.Add(r);
        }

        foreach (var (key, list) in groups)
        {
            var names = list.Select(r => NameKey(r.Name)).Distinct().ToList();
            if (names.Count > 1)
            {
                // Same roll number, different people/spellings: report, do not guess.
                plan.Conflicts.Add((list[0].Roll, list));
                continue;
            }
            var kept = list[0]; // first occurrence in the order the files were given
            if (list.Select(r => r.Name).Distinct().Count() > 1)
                plan.CaseOnlyDifferences.Add((kept.Roll, list.Select(r => r.Name).Distinct().ToList(), kept.Name));
            foreach (var dup in list.Skip(1)) plan.DuplicatesInFiles.Add((dup, kept));

            // Fill optional fields from later copies only when the first copy left them empty (never overwrite).
            string Pick(Func<SourceRow, string> f) => list.Select(f).FirstOrDefault(v => v.Length > 0) ?? "";
            kept = kept with { Department = Pick(r => r.Department), Class = Pick(r => r.Class), Email = Pick(r => r.Email) };

            if (existingByKey.TryGetValue(key, out var s))
                plan.AlreadyInDatabase.Add((kept, $"{s.RollNumber} · {s.FullName}"));
            else
                plan.ToImport.Add(kept);
        }
        plan.ToImport.Sort((a, b) => string.CompareOrdinal(a.Roll, b.Roll));
        return plan;
    }

    /// <summary>The rows to import as one table; the row number is the position in this merged list.</summary>
    public static TabularData ToTable(Plan plan, string label)
    {
        var all = string.Join("|", plan.ToImport.Select(r => $"{r.Roll}\u001f{r.Name}"));
        var data = new TabularData
        {
            FileName = label.Length <= 250 ? label : label[..250],
            FileType = "xlsx",
            FileHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(all))).ToLowerInvariant()
        };
        data.Headers.AddRange(new[] { "RollNumber", "FullName", "Department", "Class", "Email" });
        int n = 0;
        foreach (var r in plan.ToImport) data.Rows.Add((++n, new[] { r.Roll, r.Name, r.Department, r.Class, r.Email }));
        return data;
    }

    public static string Report(Plan plan, ImportResult? result, int? totalAfter, IEnumerable<string> excludedRolls)
    {
        var sb = new StringBuilder();
        sb.AppendLine("STUDENT IMPORT SUMMARY");
        sb.AppendLine(new string('=', 60));
        foreach (var note in plan.FileNotes) sb.AppendLine("  " + note);
        sb.AppendLine();
        sb.AppendLine($"Total records found in source files ........ {plan.TotalRows,6:N0}");
        sb.AppendLine($"Successfully imported students ............. {(result?.InsertedRows ?? 0),6:N0}{(result != null ? "" : plan.ToImport.Count == 0 ? "   (nothing new to import)" : "   (dry run: nothing saved)")}");
        sb.AppendLine($"Students already present in the database ... {plan.AlreadyInDatabase.Count,6:N0}");
        sb.AppendLine($"Duplicate records skipped (same student) ... {plan.DuplicatesInFiles.Count,6:N0}");
        sb.AppendLine($"Invalid or incomplete records skipped ...... {plan.Invalid.Count,6:N0}");
        sb.AppendLine($"Conflicting records skipped (reported) ..... {plan.Conflicts.Sum(c => c.Rows.Count),6:N0}  ({plan.Conflicts.Count} roll number(s))");
        sb.AppendLine($"Excluded ({string.Join(", ", excludedRolls)}) ........ {plan.Excluded.Count,6:N0}  occurrence(s), not imported");
        if (result != null && result.SkippedRows > 0) sb.AppendLine($"Rejected by server validation .............. {result.SkippedRows,6:N0}");
        if (totalAfter.HasValue) sb.AppendLine($"Total students now registered .............. {totalAfter,6:N0}");
        if (plan.RollPattern != null) sb.AppendLine($"Roll number format checked ................ {plan.RollPattern} (9 = digit)");
        if (result != null) sb.AppendLine($"Import History entry ...................... #{result.ImportId} ({result.Status})");

        if (plan.Conflicts.Count > 0)
        {
            sb.AppendLine().AppendLine("CONFLICTS (same roll number, different names - not imported; please decide):");
            foreach (var (roll, rows) in plan.Conflicts)
                sb.AppendLine($"  {roll}: " + string.Join("  vs  ", rows.Select(r => $"\"{r.Name}\" ({r.File} row {r.Row})")));
        }
        if (plan.Excluded.Count > 0)
        {
            sb.AppendLine().AppendLine("EXCLUDED:");
            foreach (var r in plan.Excluded) sb.AppendLine($"  {r.Roll} \"{r.Name}\" ({r.File} row {r.Row})");
        }
        if (plan.Invalid.Count > 0)
        {
            sb.AppendLine().AppendLine("INVALID / INCOMPLETE:");
            foreach (var (r, reason) in plan.Invalid) sb.AppendLine($"  {r.File} row {r.Row}: {reason}");
        }
        if (plan.AlreadyInDatabase.Count > 0)
        {
            sb.AppendLine().AppendLine("ALREADY IN THE DATABASE (left unchanged):");
            foreach (var (r, existing) in plan.AlreadyInDatabase) sb.AppendLine($"  {r.Roll} (registered as {existing})");
        }
        if (plan.CaseOnlyDifferences.Count > 0)
        {
            sb.AppendLine().AppendLine($"SAME STUDENT, NAME WRITTEN IN DIFFERENT LETTER CASE ({plan.CaseOnlyDifferences.Count}) - kept the first spelling in file order:");
            foreach (var (roll, spellings, kept) in plan.CaseOnlyDifferences)
                sb.AppendLine($"  {roll}: kept \"{kept}\" (also seen: {string.Join(", ", spellings.Where(s => s != kept).Select(s => $"\"{s}\""))})");
        }
        if (result != null)
        {
            var rejected = result.Rows.Where(r => r.Status != "Valid").ToList();
            if (rejected.Count > 0)
            {
                sb.AppendLine().AppendLine("REJECTED BY SERVER VALIDATION:");
                foreach (var r in rejected) sb.AppendLine($"  {r.Summary}: {string.Join(" ", r.Messages)}");
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// --import-students [--dry-run] [--exclude ROLL]... [--report FILE] FILE...
    /// Server from EXAMPRO_API_URL or appsettings.json. Prints the summary; --report also saves it to a file.
    /// </summary>
    public static async Task<int> RunAsync(string[] args)
    {
        bool dryRun = args.Contains("--dry-run");
        var exclusions = new List<string>();
        var files = new List<string>();
        string? reportPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dry-run") continue;
            if (args[i] == "--exclude" && i + 1 < args.Length) { exclusions.Add(args[++i]); continue; }
            if (args[i] == "--report" && i + 1 < args.Length) { reportPath = args[++i]; continue; }
            files.Add(args[i]);
        }
        if (files.Count == 0) { Console.WriteLine("No files given."); return 2; }
        ApiClient.CurrentAdmin ??= "student-import";

        Console.WriteLine($"Server: {ApiClient.BaseUrl}");
        var existing = await ApiClient.Get<List<StudentRow>>("api/students") ?? new();
        var plan = await AnalyzeAsync(files, exclusions, existing);

        ImportResult? result = null;
        int? totalAfter = existing.Count;
        if (plan.ToImport.Count > 0)
        {
            var label = $"Merged: {string.Join(" + ", plan.Files)}";
            var table = ToTable(plan, label);
            var preview = await ImportClient.PreviewAsync(ImportClient.Students, table);
            Console.WriteLine($"Server preview: {preview.ValidRows} valid, {preview.InvalidRows} invalid, {preview.DuplicateRows} duplicate.");
            if (!dryRun)
            {
                result = await ImportClient.CommitAsync(ImportClient.Students, table);
                totalAfter = (await ApiClient.Get<List<StudentRow>>("api/students") ?? new()).Count;
            }
        }

        var report = Report(plan, result, dryRun ? null : totalAfter, exclusions);
        Console.WriteLine(report);
        if (reportPath != null) File.WriteAllText(reportPath, report, new UTF8Encoding(true));
        return result == null && !dryRun && plan.ToImport.Count > 0 ? 1 : 0;
    }
}
