using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ExamPro.WinForms.Files;

namespace ExamPro.WinForms;

/// <summary>
/// Tests for the Data Management module.
/// Offline: file formats (run by --test). Live: the full import/export workflow against a running
/// API (run by --data-test; use a test copy of the database, because it adds records).
/// </summary>
public static class DataModuleTests
{
    public delegate void AssertFn(string name, bool condition, string detail = "");

    // ================================================================== offline

    public static void RunOffline(AssertFn assert, string tempDir)
    {
        Directory.CreateDirectory(tempDir);

        // CSV with line numbers (a quoted field spanning two lines, a blank line).
        var csv = Csv.ParseWithLines("﻿QuestionText,OptionA\n\"Line one\nline two\",x\n\nQ3,\"a, \"\"b\"\"\"\n");
        assert("CSV keeps the real line number of every record",
            csv.Count == 3 && csv[1].Line == 2 && csv[2].Line == 5 && csv[1].Cells[0] == "Line one\nline two" && csv[2].Cells[1] == "a, \"b\"",
            string.Join(" | ", csv.Select(r => $"{r.Line}:{string.Join(",", r.Cells)}")));
        assert("CSV export neutralises spreadsheet formulas", Csv.Escape("=HYPERLINK(1)") == "'=HYPERLINK(1)");

        // XLSX round trip: 1000 rows with commas, quotes, line breaks, unicode and numbers.
        var path = Path.Combine(tempDir, "roundtrip.xlsx");
        var rows = Enumerable.Range(1, 1000).Select(i => new object?[] { $"Question {i}, \"quoted\" <tag> & ünïcødé اردو", i, i * 0.5m, i % 7 == 0 ? "line1\nline2" : "" }).ToList();
        DataFile.Write(path, FileFormat.Excel, new DataFile.Table("Questions", new[] { "QuestionText", "Number", "Half", "Note" }, rows));
        var back = DataFile.Read(path);
        assert("Excel writer + reader round-trip 1000 rows", back.Rows.Count == 1000 && back.Headers.SequenceEqual(new[] { "QuestionText", "Number", "Half", "Note" }), $"rows={back.Rows.Count}");
        assert("Excel keeps text exactly (commas, quotes, <, &, unicode, line breaks)",
            back.Rows[0].Cells[0] == "Question 1, \"quoted\" <tag> & ünïcødé اردو" && back.Rows[6].Cells[3] == "line1\nline2", back.Rows[0].Cells[0]);
        assert("Excel numbers read as typed (7, 3.5)", back.Rows[6].Cells[1] == "7" && back.Rows[6].Cells[2] == "3.5", $"{back.Rows[6].Cells[1]} {back.Rows[6].Cells[2]}");
        assert("Excel row numbers match the sheet (data starts on row 2)", back.Rows[0].RowNumber == 2 && back.Rows[^1].RowNumber == 1001);
        assert("Excel file hash is computed (duplicate-file detection)", back.FileHash.Length == 64);

        // Files saved by Excel use shared strings (with rich text and an empty entry) and sparse cells.
        var excelStyle = Path.Combine(tempDir, "excel-style.xlsx");
        WriteExcelStyleWorkbook(excelStyle);
        var es = DataFile.Read(excelStyle);
        assert("Excel shared strings, rich text and skipped cells are read correctly",
            es.Headers.SequenceEqual(new[] { "QuestionText", "OptionA", "CorrectAnswer" }) && es.Rows.Count == 2 &&
            es.Rows[0].Cells[0] == "Bold and plain" && es.Rows[0].Cells[1] == "" && es.Rows[0].Cells[2] == "B" &&
            es.Rows[1].RowNumber == 4 && es.Rows[1].Cells[2] == "2",
            string.Join(" | ", es.Rows.Select(r => $"{r.RowNumber}:{string.Join(",", r.Cells)}")));

        // Legacy .xls and JSON.
        var xls = Path.Combine(tempDir, "old.xls");
        File.WriteAllBytes(xls, new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0 });
        assert("Old .xls workbooks get a clear 'save as .xlsx' message", Throws<InvalidDataException>(() => DataFile.Read(xls), "Save As"));

        var json = Path.Combine(tempDir, "questions.json");
        File.WriteAllText(json, "{ \"questions\": [ { \"QuestionText\": \"Q1\", \"OptionA\": 1, \"Correct\": true }, { \"QuestionText\": \"Q2\", \"Extra\": null } ] }");
        var j = DataFile.Read(json);
        assert("JSON import reads arrays inside an object, numbers, booleans and nulls",
            j.Rows.Count == 2 && j.Get(0, "OptionA") == "1" && j.Get(0, "Correct") == "true" && j.Get(1, "Extra") == "" && j.Rows[1].RowNumber == 2,
            string.Join(",", j.Headers));
        assert("Broken JSON gives a readable error", Throws<InvalidDataException>(() => { File.WriteAllText(json, "[ { \"a\": "); DataFile.Read(json); }, "not valid"));

        // Exports in every format.
        var table = new DataFile.Table("Results", new[] { "Student", "Roll number", "Score", "Submitted" },
            Enumerable.Range(1, 120).Select(i => new object?[] { $"Student {i} (Ünïcode) \\ test", $"R{i:000}", i * 1.25m, DateTime.Now }).ToList(),
            new[] { "Filters: none" });
        foreach (FileFormat format in Enum.GetValues(typeof(FileFormat)))
        {
            var file = Path.Combine(tempDir, "export" + DataFile.Extension(format));
            DataFile.Write(file, format, table);
            assert($"Export to {format} writes a file", File.Exists(file) && new FileInfo(file).Length > 100);
        }
        var pdf = File.ReadAllBytes(Path.Combine(tempDir, "export.pdf"));
        var pdfText = Encoding.Latin1.GetString(pdf);
        int startxref = int.Parse(pdfText[(pdfText.LastIndexOf("startxref", StringComparison.Ordinal) + 10)..].Split('\n')[0]);
        assert("PDF report is well-formed (header, xref offset, EOF, several pages)",
            pdfText.StartsWith("%PDF-1.4") && pdfText.TrimEnd().EndsWith("%%EOF") && pdfText.Substring(startxref, 4) == "xref" && System.Text.RegularExpressions.Regex.IsMatch(pdfText, @"/Count [2-9]"),
            $"startxref={startxref}");
        var exportedJson = File.ReadAllText(Path.Combine(tempDir, "export.json"));
        assert("JSON export uses re-importable property names", exportedJson.Contains("\"RollNumber\"") && exportedJson.Contains("\"Score\": 1.25"));
        var exportedCsv = DataFile.Read(Path.Combine(tempDir, "export.csv"));
        assert("CSV export can be read back", exportedCsv.Rows.Count == 120 && exportedCsv.Get(0, "Roll number") == "R001");

        // Templates.
        foreach (var entity in new[] { ImportClient.Questions, ImportClient.Students })
        foreach (var format in new[] { FileFormat.Excel, FileFormat.Csv, FileFormat.Json })
        {
            var file = Path.Combine(tempDir, Templates.DefaultName(entity, format, populated: true));
            Templates.Write(file, entity, format, populated: true);
            var t = DataFile.Read(file);
            var expected = entity == ImportClient.Questions ? Templates.QuestionHeaders : Templates.StudentHeaders;
            assert($"{entity} sample template ({format}) has the template columns and sample rows",
                expected.All(h => t.Headers.Contains(h)) && t.Rows.Count == (entity == ImportClient.Questions ? 20 : 10), string.Join(",", t.Headers));
        }
    }

    private static bool Throws<T>(Action action, string messagePart) where T : Exception
    {
        try { action(); return false; }
        catch (T ex) { return ex.Message.Contains(messagePart, StringComparison.OrdinalIgnoreCase); }
    }

    /// <summary>A workbook shaped like one saved by Excel: shared strings, rich text, an empty string, a skipped cell and a skipped row.</summary>
    private static void WriteExcelStyleWorkbook(string path)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        void Entry(string name, string xml)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(xml);
        }
        const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        Entry("[Content_Types].xml", "<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
        Entry("xl/workbook.xml", $"<workbook xmlns=\"{ns}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Data\" sheetId=\"1\" r:id=\"rId7\"/></sheets></workbook>");
        Entry("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId7\" Type=\"worksheet\" Target=\"worksheets/data.xml\"/></Relationships>");
        Entry("xl/sharedStrings.xml", $"<sst xmlns=\"{ns}\"><si><t>QuestionText</t></si><si><t>OptionA</t></si><si><t>CorrectAnswer</t></si>" +
            "<si><r><rPr><b/></rPr><t>Bold</t></r><r><t xml:space=\"preserve\"> and plain</t></r><rPh><t>ignored</t></rPh></si><si/><si><t>B</t></si></sst>");
        Entry("xl/worksheets/data.xml", $"<worksheet xmlns=\"{ns}\"><sheetData>" +
            "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c><c r=\"C1\" t=\"s\"><v>2</v></c></row>" +
            "<row r=\"2\"><c r=\"A2\" t=\"s\"><v>3</v></c><c r=\"C2\" t=\"s\"><v>5</v></c></row>" +
            "<row r=\"3\"><c r=\"B3\" t=\"s\"><v>4</v></c></row>" +
            "<row r=\"4\"><c r=\"A4\" t=\"str\"><f>A2</f><v>formula</v></c><c r=\"C4\"><v>2.0</v></c></row>" +
            "</sheetData></worksheet>");
    }

    // ================================================================== live

    /// <summary>Runs the end-to-end workflow against the API in EXAMPRO_API_URL. Adds test records.</summary>
    public static async Task RunLiveAsync(AssertFn assert, string tempDir)
    {
        Directory.CreateDirectory(tempDir);
        ApiClient.CurrentAdmin = "data-test";
        var stamp = DateTime.Now.ToString("HHmmss");
        var subject = $"ZZ Import Test {stamp}";

        async Task<int> Count(string url) => (await ApiClient.Get<List<object>>(url) ?? new()).Count;
        int studentsBefore = await Count("api/students");
        int questionsBefore = await Count("api/questions?includeInactive=true");

        // 1. Add one student through the same endpoint the Add student form uses.
        var one = await ApiClient.Post<StudentRow>("api/students", new { fullName = "Manual Student", rollNumber = $"MAN{stamp}", department = "Test Dept", semester = "1", email = $"manual{stamp}@example.edu" });
        assert("1. Add one student (form endpoint)", one != null && one.Email == $"manual{stamp}@example.edu");
        bool dupBlocked = false;
        try { await ApiClient.Post<StudentRow>("api/students", new { fullName = "Copy", rollNumber = $"MAN{stamp}" }); }
        catch (ApiException ex) { dupBlocked = ex.StatusCode == System.Net.HttpStatusCode.Conflict; }
        assert("1b. Adding a duplicate roll number is refused", dupBlocked);

        // 2. Import 100 students from Excel.
        var studentsXlsx = Path.Combine(tempDir, "students-100.xlsx");
        DataFile.Write(studentsXlsx, FileFormat.Excel, new DataFile.Table("Students", Templates.StudentHeaders,
            Enumerable.Range(1, 100).Select(i => new object?[] { $"XL{stamp}{i:000}", $"Excel Student {i}", $"xl{stamp}.{i}@example.edu", (i % 8 + 1).ToString(), i % 2 == 0 ? "Computer Science" : "Software Engineering", "Active" }).ToList()));
        var sx = DataFile.Read(studentsXlsx);
        var sp = await ImportClient.PreviewAsync(ImportClient.Students, sx);
        assert("2a. Preview of 100 Excel students: 100 valid", sp.TotalRows == 100 && sp.ValidRows == 100 && sp.ToInsert == 100, $"{sp.ValidRows}/{sp.TotalRows}");
        assert("9. Preview does not save anything", await Count("api/students") == studentsBefore + 1);
        var sr = await ImportClient.CommitAsync(ImportClient.Students, sx);
        assert("2b. Import 100 students from Excel", sr.InsertedRows == 100 && sr.Status == "Completed", $"{sr.InsertedRows} {sr.Status}");
        assert("2c. Students are in the database", await Count("api/students") == studentsBefore + 101);

        // 3 + 8. CSV students with invalid rows.
        var studentsCsv = Path.Combine(tempDir, "students.csv");
        File.WriteAllText(studentsCsv,
            "Roll Number,Name,E-mail,Semester,Dept,Status\n" +
            $"CSV{stamp}01,Csv One,csv1.{stamp}@example.edu,2,IT,Active\n" +
            $"CSV{stamp}02,Csv Two,,2,IT,inactive\n" +
            $"CSV{stamp}03,,csv3@example.edu,2,IT,Active\n" +               // missing name
            $"CSV{stamp}04,Csv Four,not-an-email,2,IT,Active\n" +            // invalid email
            $"CSV{stamp}01,Csv One Again,,2,IT,Active\n" +                   // duplicate roll in file
            $"XL{stamp}001,Already There,,2,IT,Active\n" +                   // exists in database
            $"CSV{stamp}07,Csv Seven,xl{stamp}.5@example.edu,2,IT,Active\n" + // email exists in database
            $"CSV {stamp} 08,Bad Roll,,2,IT,Active\n" +                       // spaces in roll number
            $"CSV{stamp}09,Csv Nine,,2,IT,Maybe\n",                           // invalid status
            new UTF8Encoding(true));
        var sc = DataFile.Read(studentsCsv);
        var scp = await ImportClient.PreviewAsync(ImportClient.Students, sc);
        string Msg(ImportPreview p, int row) => string.Join(" ", p.Rows.First(r => r.RowNumber == row).Messages);
        string St(ImportPreview p, int row) => p.Rows.First(r => r.RowNumber == row).Status;
        assert("3a. CSV headers with other spellings are mapped (Roll Number, Name, E-mail, Semester, Dept)", scp.MissingColumns.Count == 0 && scp.MappedColumns.Count == 6, string.Join(", ", scp.MappedColumns));
        assert("8a. Missing full name is invalid (row 4)", St(scp, 4) == "Invalid" && Msg(scp, 4).Contains("Full name"), Msg(scp, 4));
        assert("8b. Invalid email is invalid (row 5)", St(scp, 5) == "Invalid" && Msg(scp, 5).Contains("valid email"), Msg(scp, 5));
        assert("8c. Duplicate roll number inside the file (row 6)", St(scp, 6) == "Duplicate" && Msg(scp, 6).Contains("row 2"), Msg(scp, 6));
        assert("8d. Roll number already in the database (row 7)", St(scp, 7) == "Duplicate" && Msg(scp, 7).Contains("already exists"), Msg(scp, 7));
        assert("8e. Email already in the database (row 8)", St(scp, 8) == "Duplicate" && Msg(scp, 8).Contains("already used"), Msg(scp, 8));
        assert("8f. Invalid roll-number format (row 9) and status (row 10)", St(scp, 9) == "Invalid" && St(scp, 10) == "Invalid", Msg(scp, 9) + " / " + Msg(scp, 10));
        assert("3b. Preview totals: 9 rows, 2 valid, 4 invalid, 3 duplicates", scp.TotalRows == 9 && scp.ValidRows == 2 && scp.InvalidRows == 4 && scp.DuplicateRows == 3,
            $"{scp.TotalRows}/{scp.ValidRows}/{scp.InvalidRows}/{scp.DuplicateRows}");
        var scr = await ImportClient.CommitAsync(ImportClient.Students, sc);
        assert("3c/10. Import from CSV inserts only the valid rows and skips the rest", scr.InsertedRows == 2 && scr.SkippedRows == 7 && scr.Status == "CompletedWithErrors", $"{scr.InsertedRows}/{scr.SkippedRows}");
        var inactive = (await ApiClient.Get<List<StudentRow>>($"api/students?search=CSV{stamp}02"))!.Single();
        assert("3d. Status column is applied (row 3 imported as inactive)", !inactive.IsActive);

        // 4. Add one MCQ manually.
        var added = await ApiClient.Post<Dictionary<string, int>>("api/questions", new
        {
            text = $"Manual question {stamp}: what is 2 + 2?", optionA = "3", optionB = "4", optionC = "5", optionD = "22",
            correctOption = "B", subject, topic = "Manual", difficulty = "Basic", explanation = "Simple addition."
        });
        assert("4. Add one MCQ manually", added != null && added.ContainsKey("id"));

        // 5. Import 1000 MCQs from Excel.
        var levels = new[] { "Easy", "Normal", "Hard", "Basic", "Intermediate", "Advanced" };
        var qx = Path.Combine(tempDir, "questions-1000.xlsx");
        DataFile.Write(qx, FileFormat.Excel, new DataFile.Table("Questions", Templates.QuestionHeaders.Append("Marks").ToArray(),
            Enumerable.Range(1, 1000).Select(i => new object?[]
            {
                $"Bulk question {i} ({stamp}): which option is number {i % 4 + 1}?", $"Option one {i}", $"Option two {i}", $"Option three {i}", $"Option four {i}",
                "ABCD"[i % 4].ToString(), subject, $"Category {i % 10}", levels[i % levels.Length], i % 3 == 0 ? $"Explanation {i}" : "", 2
            }).ToList()));
        var sw = Stopwatch.StartNew();
        var qd = await Task.Run(() => DataFile.Read(qx));
        var readMs = sw.ElapsedMilliseconds;
        var qp = await ImportClient.PreviewAsync(ImportClient.Questions, qd);
        var previewMs = sw.ElapsedMilliseconds - readMs;
        assert("5a. Preview of 1000 Excel MCQs: all valid; Marks column reported as ignored",
            qp.ValidRows == 1000 && qp.IgnoredColumns.Any(c => c.StartsWith("Marks")), $"{qp.ValidRows} ignored={string.Join(";", qp.IgnoredColumns)}");
        var qr = await ImportClient.CommitAsync(ImportClient.Questions, qd);
        assert($"5b. Import 1000 MCQs from Excel (read {readMs} ms, validate {previewMs} ms, save {sw.ElapsedMilliseconds - readMs - previewMs} ms)",
            qr.InsertedRows == 1000 && qr.Status == "Completed", $"{qr.InsertedRows} {qr.Status} {qr.Message}");
        var bank = await ApiClient.Get<List<QuestionRow>>($"api/questions?subject={Uri.EscapeDataString(subject)}") ?? new();
        assert("5c. Difficulty aliases stored as Basic/Intermediate/Advanced", bank.Count == 1001 && bank.All(q => q.Difficulty is "Basic" or "Intermediate" or "Advanced") &&
            bank.Count(q => q.Difficulty == "Advanced") == 333, $"count={bank.Count} adv={bank.Count(q => q.Difficulty == "Advanced")}");
        var q10 = bank.First(q => q.Text.StartsWith($"Bulk question 10 ("));
        assert("5d. Correct answer, category and explanation imported", q10.CorrectOption == "C" && q10.Topic == "Category 0" && q10.Explanation == "", $"{q10.CorrectOption} {q10.Topic}");

        // 7. Duplicate detection: the same file again, and duplicates inside one file.
        var again = await ImportClient.PreviewAsync(ImportClient.Questions, qd);
        assert("7a. Re-importing the same file: every row is a duplicate and the file is recognised",
            again.DuplicateRows == 1000 && again.ToInsert == 0 && again.PreviouslyImportedAtUtc != null, $"{again.DuplicateRows} prev={again.PreviouslyImportedAtUtc}");

        // 6. JSON MCQs, with duplicates and invalid rows mixed in.
        var qj = Path.Combine(tempDir, "questions.json");
        var jsonRows = new List<object?[]>();
        for (int i = 1; i <= 20; i++)
            jsonRows.Add(new object?[] { $"JSON question {i} {stamp}?", "w", "x", "y", "z", "D", subject, "JSON", "Hard", "" });
        jsonRows.Add(new object?[] { $"JSON question 1 {stamp}", "w", "x", "y", "z", "A", subject, "JSON", "Hard", "" });          // same as item 1 (ignores '?')
        jsonRows.Add(new object?[] { $"Manual question {stamp}: what is 2 + 2?", "3", "4", "5", "22", "B", subject, "", "", "" });  // already in bank
        jsonRows.Add(new object?[] { $"Bad answer {stamp}", "a", "b", "c", "d", "E", subject, "", "", "" });                     // invalid answer
        jsonRows.Add(new object?[] { $"Missing option {stamp}", "a", "", "c", "d", "A", subject, "", "", "" });                   // missing option
        jsonRows.Add(new object?[] { $"Same options {stamp}", "a", "a", "c", "d", "A", subject, "", "Expert", "" });              // duplicate options
        jsonRows.Add(new object?[] { $"Bad level {stamp}", "a", "b", "c", "d", "b", subject, "", "Impossible", "" });             // invalid difficulty
        jsonRows.Add(new object?[] { $"Answer as text {stamp}", "Red", "Green", "Blue", "Black", "Blue", subject, "", "", "" });  // text answer -> C
        DataFile.Write(qj, FileFormat.Json, new DataFile.Table("Questions", Templates.QuestionHeaders, jsonRows));
        var jd = DataFile.Read(qj);
        var jp = await ImportClient.PreviewAsync(ImportClient.Questions, jd);
        string QMsg(int row) => string.Join(" ", jp.Rows.First(r => r.RowNumber == row).Messages);
        assert("6a/7b. JSON preview: 21 valid, 2 duplicates (in file + in bank), 4 invalid",
            jp.ValidRows == 21 && jp.DuplicateRows == 2 && jp.InvalidRows == 4, $"{jp.ValidRows}/{jp.DuplicateRows}/{jp.InvalidRows}");
        assert("7c. Duplicate inside the file names the first row", QMsg(21).Contains("row 1"), QMsg(21));
        assert("7d. Duplicate of a question already in the bank", QMsg(22).Contains("already in the question bank"), QMsg(22));
        assert("8g. Invalid correct answer, missing option, repeated options and invalid difficulty are reported",
            QMsg(23).Contains("Correct answer") && QMsg(24).Contains("Option B is required") && QMsg(25).Contains("must all be different") && QMsg(26).Contains("Difficulty"),
            $"{QMsg(23)} | {QMsg(24)} | {QMsg(25)} | {QMsg(26)}");

        // 10. Skip rows chosen by the administrator (rows 1–5) as well as invalid ones.
        //     Row 21 copied row 1; with row 1 skipped it is no longer a duplicate, so 15 + 1 + 1 = 17 are inserted.
        var jr = await ImportClient.CommitAsync(ImportClient.Questions, jd, new HashSet<int> { 1, 2, 3, 4, 5 });
        assert("6b/10. Import MCQs from JSON, skipping invalid rows and rows the user removed", jr.InsertedRows == 17 && jr.TotalRows == 22, $"{jr.InsertedRows} of {jr.TotalRows}");
        var textAnswer = (await ApiClient.Get<List<QuestionRow>>($"api/questions?search={Uri.EscapeDataString($"Answer as text {stamp}")}"))!.Single();
        assert("6c. A correct answer given as the option text is stored as its letter", textAnswer.CorrectOption == "C");

        // Missing required columns.
        var badCsv = Path.Combine(tempDir, "wrong-columns.csv");
        File.WriteAllText(badCsv, "Question,A,B,C\nQ,1,2,3\n");
        var bp = await ImportClient.PreviewAsync(ImportClient.Questions, DataFile.Read(badCsv));
        assert("8h. A file without the required columns is rejected with the missing column names",
            bp.ValidRows == 0 && bp.MissingColumns.Contains("OptionD") && bp.MissingColumns.Contains("CorrectAnswer"), string.Join(",", bp.MissingColumns));

        // 11. Export the question bank to Excel and read it back.
        var qExport = await ExportClient.BuildAsync(ExportClient.Questions, new ExportClient.Filters { Subject = subject, Difficulty = "Advanced" });
        var qExportPath = Path.Combine(tempDir, "question-bank-advanced.xlsx");
        DataFile.Write(qExportPath, FileFormat.Excel, qExport);
        var qBack = DataFile.Read(qExportPath);
        assert("11a. Export question bank (filtered by subject + difficulty) to Excel", qBack.Rows.Count == qExport.Rows.Count && qBack.Rows.Count >= 333 && qBack.Headers[0] == "QuestionText", $"{qBack.Rows.Count}");
        var reimport = await ImportClient.PreviewAsync(ImportClient.Questions, qBack);
        assert("11b. An exported question bank can be re-imported (all detected as duplicates)", reimport.DuplicateRows == qBack.Rows.Count && reimport.InvalidRows == 0, $"{reimport.DuplicateRows}/{reimport.InvalidRows}");

        // Exam with schedule + difficulty, one attempt, then 12: export results to CSV.
        var examReq = new { title = $"ZZ Data Test {stamp}", questionCount = 5, durationMinutes = 10, marksPerQuestion = 2, subject, passingPercentage = 50, difficulty = "Advanced",
            availableFromUtc = DateTime.UtcNow.AddDays(1), availableUntilUtc = DateTime.UtcNow.AddDays(2) };
        var exam = await ApiClient.Post<ExamRow>("api/exams", examReq);
        await ApiClient.Post<ExamRow>($"api/exams/{exam!.Id}/publish", null);
        exam = (await ApiClient.Get<List<ExamRow>>("api/exams"))!.First(e => e.Id == exam.Id);
        bool notYet = false;
        try { await ApiClient.Post<ExamStartResponse>("api/sessions/start", new { examId = exam.Id, rollNumber = $"XL{stamp}002", accessCode = exam.AccessCode }); }
        catch (ApiException ex) { notYet = ex.StatusCode == System.Net.HttpStatusCode.Forbidden && ex.Message.Contains("opens"); }
        var available = await ApiClient.Get<List<AvailableExam>>("api/exams/available") ?? new();
        assert("Exam schedule: a future exam is hidden from students and cannot be started yet", notYet && available.All(a => a.Id != exam.Id));

        await ApiClient.Put<ExamRow>($"api/exams/{exam.Id}", examReq with { availableFromUtc = DateTime.UtcNow.AddMinutes(-1) });
        var start = await ApiClient.Post<ExamStartResponse>("api/sessions/start", new { examId = exam.Id, rollNumber = $"XL{stamp}002", accessCode = exam.AccessCode });
        var drawn = start!.Questions.Select(q => q.QuestionId).ToList();
        // Re-read the subject: the JSON import above added more questions to it.
        bank = await ApiClient.Get<List<QuestionRow>>($"api/questions?subject={Uri.EscapeDataString(subject)}") ?? new();
        var advancedIds = bank.Where(q => q.Difficulty == "Advanced").Select(q => q.Id).ToHashSet();
        assert("Exam question selection draws only the chosen difficulty", drawn.Count == 5 && drawn.All(advancedIds.Contains));
        foreach (var qid in drawn.Take(3))
            await ApiClient.PostNoResult("api/sessions/answer", new { sessionId = start.SessionId, rollNumber = start.RollNumber, questionId = qid, selectedOption = bank.First(q => q.Id == qid).CorrectOption });
        await ApiClient.Post<ExamSubmitResponse>("api/sessions/submit", new { sessionId = start.SessionId, rollNumber = start.RollNumber });

        var results = await ExportClient.BuildAsync(ExportClient.Results, new ExportClient.Filters { ExamId = exam.Id, FromLocal = DateTime.Today, ToLocal = DateTime.Today });
        var resultsCsv = Path.Combine(tempDir, "results.csv");
        DataFile.Write(resultsCsv, FileFormat.Csv, results);
        var rBack = DataFile.Read(resultsCsv);
        assert("12. Export examination results to CSV (graded: 3 of 5, 60%, Pass)",
            rBack.Rows.Count == 1 && rBack.Get(0, "Correct") == "3" && rBack.Get(0, "Percentage") == "60" && rBack.Get(0, "Result") == "Pass",
            string.Join(",", rBack.Rows.FirstOrDefault().Cells ?? Array.Empty<string>()));
        var report = await ExportClient.BuildAsync(ExportClient.ExamReport, new ExportClient.Filters { ExamId = exam.Id });
        DataFile.Write(Path.Combine(tempDir, "exam-report.pdf"), FileFormat.Pdf, report);
        var personal = await ExportClient.BuildAsync(ExportClient.StudentResults, new ExportClient.Filters { RollNumber = $"XL{stamp}002" });
        assert("12b. Overall exam report and individual student results", report.Rows.Count == 1 && personal.Rows.Count == 1);

        // 13. Edit and delete.
        var target = (await ApiClient.Get<List<StudentRow>>($"api/students?search=XL{stamp}010"))!.Single();
        await ApiClient.Put<StudentRow>($"api/students/{target.Id}", new { fullName = "Edited Name", rollNumber = target.RollNumber, department = "Edited Dept", semester = "8", email = target.Email });
        var edited = (await ApiClient.Get<List<StudentRow>>($"api/students?search=XL{stamp}010"))!.Single();
        assert("13a. Edit a student", edited.FullName == "Edited Name" && edited.Department == "Edited Dept");

        var deletable = (await ApiClient.Get<List<StudentRow>>($"api/students?search=XL{stamp}09"))!.Select(s => s.Id).ToList();
        var withAttempt = (await ApiClient.Get<List<StudentRow>>($"api/students?search=XL{stamp}002"))!.Single().Id;
        var del = await ApiClient.Post<BulkResult>("api/students/bulk/delete", new { ids = deletable.Append(withAttempt).ToList() });
        assert("13b. Bulk delete students; a student with an exam attempt is kept", del!.Updated == deletable.Count && del.Skipped == 1, $"{del.Updated}/{del.Skipped}");

        var usedQuestion = drawn[0];
        bool refused = false;
        try { await ApiClient.Delete($"api/questions/{usedQuestion}/permanent"); }
        catch (ApiException ex) { refused = ex.StatusCode == System.Net.HttpStatusCode.Conflict; }
        var unused = bank.First(q => !drawn.Contains(q.Id)).Id;
        await ApiClient.Delete($"api/questions/{unused}/permanent");
        var afterDelete = await ApiClient.Get<List<QuestionRow>>($"api/questions?includeInactive=true&subject={Uri.EscapeDataString(subject)}") ?? new();
        assert("13c. Delete an unused question; a question used in an attempt is refused", refused && afterDelete.All(q => q.Id != unused));

        var deact = await ApiClient.Post<BulkResult>("api/questions/bulk/deactivate", new { ids = afterDelete.Where(q => q.IsActive).Take(10).Select(q => q.Id).ToList() });
        assert("13d. Bulk deactivate questions", deact!.Updated == 10);

        var catalogRename = await ApiClient.Post<CatalogRenameResult>("api/data/catalog/rename", new { kind = "Category", from = "Category 1", to = "Renamed Category", subject });
        assert("Catalog: rename a category on all its questions", catalogRename!.RecordsUpdated == 100, $"{catalogRename.RecordsUpdated}");

        // Import history and summary.
        var history = await ApiClient.Get<List<ImportBatchRow>>("api/import/history?take=10") ?? new();
        var latest = history.First();
        var detail = await ApiClient.Get<ImportBatchDetail>($"api/import/history/{latest.Id}");
        assert("Import history records each import with counts and row errors",
            history.Count >= 4 && latest.FileType == "JSON" && latest.InsertedRows == 17 && detail!.Errors.Count == 5, $"{latest.FileType} {latest.InsertedRows} errors={detail?.Errors.Count}");
        var summary = await ApiClient.Get<DataSummary>("api/data/summary");
        assert("Data management summary counts imports", summary!.ImportedRecords >= 1119 && summary.FailedImportRows >= 8 && summary.Entities.Any(e => e.Entity == "Students" && e.AddedLast7Days >= 103));

        int studentsAfter = await Count("api/students");
        int questionsAfter = await Count("api/questions?includeInactive=true");
        Console.WriteLine($"      students {studentsBefore} -> {studentsAfter}, questions {questionsBefore} -> {questionsAfter}, exam #{exam.Id}, subject \"{subject}\"");
    }

    // ================================================================== clear entire question bank

    /// <summary>
    /// Clears the whole question bank twice (deactivate all, then delete unused) against the API in
    /// EXAMPRO_API_URL and checks that used questions, results, answers and students are preserved.
    /// DESTRUCTIVE: run only against a test copy of the database.
    /// </summary>
    public static async Task RunClearBankAsync(AssertFn assert, string tempDir)
    {
        Directory.CreateDirectory(tempDir);
        ApiClient.CurrentAdmin = "clear-test";
        var stamp = DateTime.Now.ToString("HHmmss");
        var subject = $"ZZ Clear Test {stamp}";

        // Setup: 10 fresh questions and a student; an exam attempt then uses 3 of the questions.
        var file = Path.Combine(tempDir, "clear-questions.csv");
        DataFile.Write(file, FileFormat.Csv, new DataFile.Table("Questions", Templates.QuestionHeaders,
            Enumerable.Range(1, 10).Select(i => new object?[] { $"Clear test question {i} {stamp}?", "w", "x", "y", "z", "A", subject, "Clear", "Basic", "" }).ToList()));
        var imported = await ImportClient.CommitAsync(ImportClient.Questions, DataFile.Read(file));
        var roll = $"CLR{stamp}";
        await ApiClient.Post<StudentRow>("api/students", new { fullName = "Clear Test Student", rollNumber = roll });
        var exam = await ApiClient.Post<ExamRow>("api/exams", new { title = $"ZZ Clear Test {stamp}", questionCount = 3, durationMinutes = 10, marksPerQuestion = 1, subject, passingPercentage = 50 });
        exam = await ApiClient.Post<ExamRow>($"api/exams/{exam!.Id}/publish", null);
        var start = await ApiClient.Post<ExamStartResponse>("api/sessions/start", new { examId = exam!.Id, rollNumber = roll, accessCode = exam.AccessCode });
        var usedByOurExam = start!.Questions.Select(q => q.QuestionId).ToList();
        foreach (var q in usedByOurExam.Take(2))
            await ApiClient.PostNoResult("api/sessions/answer", new { sessionId = start.SessionId, rollNumber = roll, questionId = q, selectedOption = "A" });
        await ApiClient.Post<ExamSubmitResponse>("api/sessions/submit", new { sessionId = start.SessionId, rollNumber = roll });
        assert("Setup: 10 questions imported and an exam attempt used 3 of them", imported.InsertedRows == 10 && usedByOurExam.Count == 3);

        // Baseline of everything that must be preserved.
        var resultsBefore = await ApiClient.Get<List<ResultRow>>("api/results?includeVoided=true") ?? new();
        var studentsBefore = (await ApiClient.Get<List<StudentRow>>("api/students") ?? new()).Count;
        var all = await ApiClient.Get<List<QuestionRow>>("api/questions?includeInactive=true") ?? new();
        var summary = await ApiClient.Get<QuestionBankSummary>("api/questions/bank-summary");
        assert("Summary counts the WHOLE bank (total, active/inactive, used/unused add up)",
            summary!.Total == all.Count && summary.Active == all.Count(q => q.IsActive) && summary.Active + summary.Inactive == summary.Total &&
            summary.UsedInAttempts + summary.Unused == summary.Total && summary.UsedInAttempts >= 3,
            $"total {summary.Total} active {summary.Active} used {summary.UsedInAttempts} unused {summary.Unused} (list {all.Count})");

        // Guards.
        async Task<System.Net.HttpStatusCode?> Status(object body)
        {
            try { await ApiClient.Post<ClearQuestionBankResult>("api/questions/clear", body); return System.Net.HttpStatusCode.OK; }
            catch (ApiException ex) { return ex.StatusCode; }
        }
        assert("Clearing without confirm = true is refused (400) and changes nothing",
            await Status(new { mode = "DeactivateAll", confirm = false }) == System.Net.HttpStatusCode.BadRequest &&
            (await ApiClient.Get<QuestionBankSummary>("api/questions/bank-summary"))!.Active == summary.Active);
        assert("An unknown mode is refused (400)", await Status(new { mode = "DropEverything", confirm = true }) == System.Net.HttpStatusCode.BadRequest);

        // Option 1: deactivate everything.
        var d = await ApiClient.Post<ClearQuestionBankResult>("api/questions/clear", new { mode = "DeactivateAll", confirm = true });
        var afterDeactivate = await ApiClient.Get<QuestionBankSummary>("api/questions/bank-summary");
        assert("Deactivate all: every active question deactivated, nothing deleted, already-inactive ones skipped",
            d!.Deactivated == summary.Active && d.Deleted == 0 && d.Skipped == summary.Inactive && d.Remaining == summary.Total &&
            afterDeactivate!.Active == 0 && afterDeactivate.Total == summary.Total,
            $"deactivated {d.Deactivated} skipped {d.Skipped} deleted {d.Deleted} active after {afterDeactivate?.Active}");
        var stats = await ApiClient.Get<DashboardStats>("api/admin/stats");
        assert("Dashboard statistics reflect the change (0 active questions)", stats!.ActiveQuestions == 0);

        // Re-activate the 3 used questions and 2 unused ones, so option 2 has used AND unused active questions.
        var unusedOfOurs = all.Where(q => q.Subject == subject && !usedByOurExam.Contains(q.Id)).Select(q => q.Id).ToList();
        await ApiClient.Post<BulkResult>("api/questions/bulk/activate", new { ids = usedByOurExam.Concat(unusedOfOurs.Take(2)).ToList() });

        // Option 2: permanently delete unused questions.
        var before2 = await ApiClient.Get<QuestionBankSummary>("api/questions/bank-summary");
        var x = await ApiClient.Post<ClearQuestionBankResult>("api/questions/clear", new { mode = "DeleteUnused", confirm = true });
        var remaining = await ApiClient.Get<List<QuestionRow>>("api/questions?includeInactive=true") ?? new();
        var after2 = await ApiClient.Get<QuestionBankSummary>("api/questions/bank-summary");
        assert("Delete unused: exactly the never-used questions are deleted",
            x!.Deleted == before2!.Unused && after2!.Unused == 0 && after2.Total == before2.UsedInAttempts && remaining.Count == before2.UsedInAttempts,
            $"deleted {x.Deleted} unused-before {before2.Unused} total-after {after2?.Total} used-before {before2.UsedInAttempts}");
        assert("Delete unused: questions used in exams are never deleted, only deactivated (3 were active)",
            usedByOurExam.All(id => remaining.Any(q => q.Id == id && !q.IsActive)) && x.Deactivated == 3 && x.Skipped == before2.UsedInAttempts - 3,
            $"deactivated {x.Deactivated} skipped {x.Skipped}");
        assert("Delete unused: the never-used questions of the test subject are gone", unusedOfOurs.All(id => remaining.All(q => q.Id != id)));

        // Everything else is preserved.
        var resultsAfter = await ApiClient.Get<List<ResultRow>>("api/results?includeVoided=true") ?? new();
        var ours = resultsAfter.FirstOrDefault(r => r.SessionId == start.SessionId);
        assert("Exam results are unchanged (same attempts, same scores)",
            resultsAfter.Count == resultsBefore.Count &&
            resultsBefore.All(b => resultsAfter.Any(a => a.SessionId == b.SessionId && a.Score == b.Score && a.CorrectAnswers == b.CorrectAnswers && a.Status == b.Status)) &&
            ours != null && ours.TotalQuestions == 3,
            $"{resultsBefore.Count} -> {resultsAfter.Count}");
        assert("Student records are unchanged", (await ApiClient.Get<List<StudentRow>>("api/students") ?? new()).Count == studentsBefore);

        var audit = await ApiClient.Get<List<AuditRow>>("api/admin/audit?take=50") ?? new();
        assert("Both operations are in the audit log with their counts",
            audit.Count(a => a.Action == "Question.ClearBank" && a.Actor == "clear-test") >= 2 &&
            audit.Any(a => a.Action == "Question.ClearBank" && a.Details.StartsWith("DeleteUnused") && a.Details.Contains($"{x.Deleted} deleted")));
        Console.WriteLine($"      bank {summary.Total} -> {after2!.Total} question(s); {x.Deleted} deleted; used questions kept: {after2.Total}; exam #{exam.Id}, session #{start.SessionId}");
    }

    /// <summary>Writes the empty and sample templates for both entities into a folder.</summary>
    public static void WriteTemplates(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var entity in new[] { ImportClient.Questions, ImportClient.Students })
        {
            Templates.Write(Path.Combine(dir, Templates.DefaultName(entity, FileFormat.Excel, false)), entity, FileFormat.Excel, false);
            Templates.Write(Path.Combine(dir, Templates.DefaultName(entity, FileFormat.Csv, false)), entity, FileFormat.Csv, false);
            Templates.Write(Path.Combine(dir, Templates.DefaultName(entity, FileFormat.Excel, true)), entity, FileFormat.Excel, true);
            Templates.Write(Path.Combine(dir, Templates.DefaultName(entity, FileFormat.Csv, true)), entity, FileFormat.Csv, true);
            Templates.Write(Path.Combine(dir, Templates.DefaultName(entity, FileFormat.Json, true)), entity, FileFormat.Json, true);
        }
    }
}
