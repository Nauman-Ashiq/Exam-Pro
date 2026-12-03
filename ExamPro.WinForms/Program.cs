using System;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Admin;
using ExamPro.WinForms.Files;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms;

internal static class Program
{
    /// <summary>
    /// ExamPro.WinForms.exe              student portal (default)
    /// ExamPro.WinForms.exe --admin      administration console
    /// ExamPro.WinForms.exe --test       offline self-tests (no server needed, no data written)
    /// ExamPro.WinForms.exe --test --live ROLL EXAMID [CODE]
    ///                                   also starts/resumes a real exam attempt for ROLL on the server
    /// </summary>
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--test")
        {
            return RunVerificationTests(args.Skip(1).ToArray());
        }

        if (args.Length > 0 && args[0] == "--data-test")
        {
            return RunDataTests();
        }

        if (args.Length > 1 && args[0] == "--import-questions")
        {
            try { return Task.Run(() => QuestionFileImport.RunAsync(args.Skip(1).ToArray())).GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.WriteLine("Import failed: " + ex.Message); return 1; }
        }

        if (args.Length > 1 && args[0] == "--import-students")
        {
            try { return Task.Run(() => StudentBatchImport.RunAsync(args.Skip(1).ToArray())).GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.WriteLine("Import failed: " + ex.Message); return 1; }
        }

        if (args.Length > 0 && args[0] == "--clear-bank-test")
        {
            return RunDataTests(clearBank: true);
        }

        if (args.Length > 1 && args[0] == "--exam-editor-screen")
        {
            return ScreenCapture.RunExamEditorScreens(args[1]);
        }

        if (args.Length > 1 && args[0] == "--exam-screen")
        {
            int Arg(int i, int fallback) => args.Length > i && int.TryParse(args[i], out var v) ? v : fallback;
            return ScreenCapture.RunExamScreen(args[1], Arg(2, 50), Arg(3, 1920), Arg(4, 1080));
        }

        if (args.Length > 1 && args[0] == "--screens")
        {
            return ScreenCapture.Run(args[1], args.Length > 2 ? args[2] : null);
        }

        if (args.Length > 1 && args[0] == "--write-templates")
        {
            DataModuleTests.WriteTemplates(args[1]);
            Console.WriteLine($"Templates written to {Path.GetFullPath(args[1])}");
            return 0;
        }

        if (args.Length > 0 && args[0] == "--ui-test")
        {
            return UiAnimationTest.Run(args.Skip(1).ToArray());
        }

        ApplicationConfiguration.Initialize();
        Theme.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            Dialogs.Error(null, "An unexpected error occurred:\n\n" + e.Exception.Message, Brand.AppName);

        if (args.Contains("--admin", StringComparer.OrdinalIgnoreCase))
        {
            AdminLauncher.Run(null);
            return 0;
        }

        Application.Run(new DashboardForm());
        return 0;
    }

    private static int RunVerificationTests(string[] options)
    {
        Console.WriteLine("=================================================");
        Console.WriteLine("  EXAMPRO CLIENT VERIFICATION TESTS");
        Console.WriteLine("=================================================");

        int passed = 0;
        int failed = 0;

        void Assert(string testName, bool condition, string detail = "")
        {
            if (condition)
            {
                Console.ForegroundColor = ConsoleColor.Green;
                Console.Write(" [PASS] ");
                Console.ResetColor();
                Console.WriteLine(testName);
                passed++;
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.Write(" [FAIL] ");
                Console.ResetColor();
                Console.WriteLine($"{testName} - {detail}");
                failed++;
            }
        }

        try
        {
            Theme.Initialize();

            // Test 1: Numbered Layout (Questions 1 to 20)
            var tracker = new McqProgressTracker
            {
                Width = 1200,
                Height = 150
            };
            tracker.SetQuestionCount(20);

            Assert("Tracker initializes with 20 questions", tracker.GetStatus(19) == QuestionBoxStatus.NotVisited);
            Assert("Initial question 1 (index 0) is Current (Blue)", tracker.GetStatus(0) == QuestionBoxStatus.Current);
            Assert("Initial question 2 (index 1) is Not Visited (Gray)", tracker.GetStatus(1) == QuestionBoxStatus.NotVisited);

            // Test 2: Dynamic Answer Autosave & Green Status (Questions 1, 2, 4, 7)
            tracker.MarkAnswered(0);
            tracker.MarkAnswered(1);
            tracker.MarkAnswered(3);
            tracker.MarkAnswered(6);

            Assert("Question 1 (index 0) status is Answered (Green)", tracker.GetStatus(0) == QuestionBoxStatus.Answered);
            Assert("Question 2 (index 1) status is Answered (Green)", tracker.GetStatus(1) == QuestionBoxStatus.Answered);
            Assert("Question 3 (index 2) remains Not Visited (Gray)", tracker.GetStatus(2) == QuestionBoxStatus.NotVisited);
            Assert("Question 4 (index 3) status is Answered (Green)", tracker.GetStatus(3) == QuestionBoxStatus.Answered);
            Assert("Question 7 (index 6) status is Answered (Green)", tracker.GetStatus(6) == QuestionBoxStatus.Answered);

            // Test 3: Current Question Highlighting (Blue unless already answered or locked)
            tracker.SetCurrentIndex(4);
            Assert("Question 5 (index 4) is highlighted as Current (Blue)", tracker.GetStatus(4) == QuestionBoxStatus.Current);
            tracker.SetCurrentIndex(0);
            Assert("Question 1 (index 0) remains Answered (Green) when current", tracker.GetStatus(0) == QuestionBoxStatus.Answered);

            // Test 4: Question Timer Expiration (Red & Locked)
            tracker.MarkExpired(2);
            Assert("Question 3 (index 2) is TimeExpired (Red)", tracker.GetStatus(2) == QuestionBoxStatus.TimeExpired);
            Assert("Question 3 (index 2) is no longer accessible", !tracker.IsQuestionAccessible(2));

            // Test 5: Examination Rules Locked Status
            tracker.MarkLocked(7);
            Assert("Question 8 (index 7) is Locked (Muted/Locked)", tracker.GetStatus(7) == QuestionBoxStatus.Locked);
            Assert("Question 8 (index 7) is no longer accessible", !tracker.IsQuestionAccessible(7));

            // Test 6: Clicking Behavior
            Assert("Accessible question (index 4) can be navigated", tracker.IsQuestionAccessible(4));
            Assert("Expired question (index 2) cannot be clicked", !tracker.IsQuestionAccessible(2));
            Assert("Locked question (index 7) cannot be clicked", !tracker.IsQuestionAccessible(7));

            // Test 7: Progress Summary counts
            tracker.UpdateCounts(4, 4);

            // Test 8: Responsiveness (question numbers in horizontal rows across the full width)
            tracker.Width = 1200;
            int heightHorizontal = tracker.GetPreferredHeight();
            Assert("20 questions at 1200px fit in one horizontal row", tracker.RowCount == 1 && heightHorizontal < 200, $"rows {tracker.RowCount}, height {heightHorizontal}");

            tracker.Width = 650;
            int heightGrid = tracker.GetPreferredHeight();
            Assert("Narrow width wraps into more horizontal rows (taller), not a 5-column box",
                tracker.RowCount == 2 && heightGrid > heightHorizontal, $"rows {tracker.RowCount}, height {heightGrid}");

            using (var wide = new McqProgressTracker { Width = 1850, Height = 300 })
            {
                wide.SetQuestionCount(50);
                Assert("50 questions on a wide screen: 2 horizontal rows of 25", wide.RowCount == 2, $"rows {wide.RowCount}");
                Assert("50 questions: whole tracker fits in its preferred height (nothing cut off)", wide.GetPreferredHeight() < 230, $"height {wide.GetPreferredHeight()}");
                wide.Width = 1100;
                Assert("50 questions at 1100px: still horizontal rows (25 per row max 3 rows)", wide.RowCount is 2 or 3, $"rows {wide.RowCount}");
            }

            // Test 9/10: Rendering to Bitmap
            using (var bmp = new Bitmap(1200, heightHorizontal))
            {
                tracker.Width = 1200;
                tracker.DrawToBitmap(bmp, new Rectangle(0, 0, 1200, heightHorizontal));
                Assert("Progress tracker renders successfully to bitmap without GDI+ errors", bmp.Width == 1200);
            }

            tracker.Width = 650;
            using (var bmpGrid = new Bitmap(650, heightGrid))
            {
                tracker.DrawToBitmap(bmpGrid, new Rectangle(0, 0, 650, heightGrid));
                Assert("Compact 5x4 grid renders successfully to bitmap without GDI+ errors", bmpGrid.Width == 650);
            }

            // Test 11: Server error messages are readable
            Assert("ProblemDetails title is shown to the user",
                ApiClient.ExtractErrorMessage("{\"title\":\"Exam time has expired.\",\"status\":400}", HttpStatusCode.BadRequest) == "Exam time has expired.");
            Assert("Validation errors are joined",
                ApiClient.ExtractErrorMessage("{\"title\":\"One or more validation errors occurred.\",\"errors\":{\"FullName\":[\"The FullName field is required.\"]}}", HttpStatusCode.BadRequest) == "The FullName field is required.");
            Assert("Plain-text error body is shown", ApiClient.ExtractErrorMessage("Not enough active questions.", HttpStatusCode.BadRequest) == "Not enough active questions.");
            Assert("Empty body falls back to a friendly message", ApiClient.ExtractErrorMessage("", HttpStatusCode.TooManyRequests).StartsWith("Too many attempts"));

            // Test 12: CSV import parsing
            var csv = Csv.Parse("﻿Text,OptionA,OptionB,OptionC,OptionD,CorrectOption,Subject\n\"Pick, \"\"one\"\"\",1,2,3,4,b,Math\r\n\n,1,2,3,4,A,Math\n");
            Assert("CSV parser handles BOM, quotes, commas and blank lines", csv.Count == 3 && csv[1][0] == "Pick, \"one\"", $"rows={csv.Count}");

            // Test 12b: Data Management file formats (Excel, CSV, JSON, PDF, templates)
            DataModuleTests.RunOffline((name, ok, detail) => Assert(name, ok, detail),
                Path.Combine(Path.GetTempPath(), "examcore-tests-" + Environment.ProcessId));

            // Test 13: Every screen builds and renders offline (no server calls in constructors)
            Assert("Student portal builds and renders", RendersCleanly(new DashboardForm()));
            Assert("Admin sign-in builds and renders", RendersCleanly(new FormLogin()));
            Assert("Admin console builds and renders", RendersCleanly(new AdminShellForm(new AdminLoginResult(1, "admin"))));
            foreach (var page in new AdminPage[] { new DashboardPage(), new StudentsPage(), new QuestionsPage(), new ExamsPage(), new ResultsPage(), new AuditPage(), new AdminsPage(),
                         new DataManagementPage(), new ImportCenterPage(), new ExportCenterPage(), new ImportHistoryPage(), new CatalogPage() })
                Assert($"Admin page '{page.Title}' builds and renders", RendersCleanly(page));
            Assert("Student editor builds", RendersCleanly(new StudentEditorDialog(null)));
            Assert("Question editor builds", RendersCleanly(new QuestionEditorDialog(null, new[] { "C++" })));
            Assert("Exam editor builds", RendersCleanly(new ExamEditorDialog(null, new[] { "C++" })));
            Assert("Exam editor offers C++ (Fundamentals), C++ (OOP) and C++ (DS)",
                QuestionSets.All.Select(x => x.Name).SequenceEqual(new[] { "C++ (Fundamentals)", "C++ (OOP)", "C++ (DS)" }) &&
                QuestionSets.Match("OOP C++", "Basic")?.Name == "C++ (Fundamentals)" &&
                QuestionSets.Match("OOP C++", "Intermediate")?.Name == "C++ (OOP)" &&
                QuestionSets.Match("OOP C++", "Advanced")?.Name == "C++ (DS)" &&
                QuestionSets.Describe("OOP C++", "") == "C++ (all chapters)" && QuestionSets.Describe("", "") == "All subjects");
            var draftExam = new ExamRow(7, "Draft exam", 10, 20, 1, false, "OOP C++", 50, "", 0, DateTime.UtcNow, "");
            var publishedExam = draftExam with { Title = "Published exam", IsPublished = true, AccessCode = "ABC123" };
            var attemptedExam = draftExam with { Title = "Attempted exam", Attempts = 3 };
            using (var d = new ExamDeleteDialog(draftExam))
                Assert("Delete exam dialog: a draft with no attempts can be deleted straight away", !d.RequiresAcknowledgement && d.DeleteEnabled && d.Text == "Delete exam?");
            using (var d = new ExamDeleteDialog(publishedExam))
            {
                bool before = d.DeleteEnabled;
                d.Acknowledge();
                Assert("Delete exam dialog: a published exam needs the extra warning acknowledged first", d.RequiresAcknowledgement && !before && d.DeleteEnabled);
            }
            using (var d = new ExamDeleteDialog(attemptedExam))
                Assert("Delete exam dialog: an exam with attempts also needs acknowledgement", d.RequiresAcknowledgement && !d.DeleteEnabled);
            Assert("Delete exam dialog renders", RendersCleanly(new ExamDeleteDialog(publishedExam with { Attempts = 2 })));
            Assert("Exam editor opens an existing C++ (OOP) exam",
                RendersCleanly(new ExamEditorDialog(new ExamRow(9, "C++ (OOP) Examination", 50, 60, 1, false, "OOP C++", 50, "", 0, DateTime.UtcNow, "Intermediate"), new[] { "OOP C++" })));
            Assert("Import wizard builds and renders (students)", RendersCleanly(new ImportWizardForm(ImportClient.Students)));
            Assert("Import wizard builds and renders (questions)", RendersCleanly(new ImportWizardForm(ImportClient.Questions)));
            Assert("Clear question bank dialog builds", RendersCleanly(new ClearQuestionBankDialog(new QuestionBankSummary(1000, 990, 10, 25, 975, 2))));
            Assert("Set difficulty dialog builds", RendersCleanly(new DifficultyDialog(3, 300, "Ch 13, Ch 14, Ch 15")));
            Assert("Catalog rename dialog builds", RendersCleanly(new CatalogRenameDialog("Subject", new CatalogItem("C++", 10, 9, 1), new[] { "C#" })));

            var sample = new ExamStartResponse(1, DateTime.UtcNow.AddMinutes(30),
                Enumerable.Range(1, 20).Select(i => new ExamQuestionItem(i, $"Question {i}?", "A", "B", "C", "D", i)).ToList(),
                "Sample exam", "Sample student", true,
                new() { new SavedAnswerItem(2, "C") }, DateTime.UtcNow, "TEST-001");
            using (var exam = new ExamForm(sample, "Sample exam", "Sample student"))
            {
                Assert("Exam window builds and renders", RendersCleanly(exam, dispose: false));
            }

            // Test 14 (optional): live server round trip
            if (options.Length >= 3 && options[0] == "--live")
            {
                try
                {
                    Task.Run(async () =>
                    {
                        var startResp = await ApiClient.Post<ExamStartResponse>("api/sessions/start",
                            new { examId = int.Parse(options[2]), rollNumber = options[1], accessCode = options.Length > 3 ? options[3] : "" });
                        Assert("Live API starts or resumes the exam and returns questions", startResp != null && startResp.Questions.Count > 0,
                            $"Question count: {startResp?.Questions?.Count}");

                        if (startResp != null)
                        {
                            var q1 = startResp.Questions[0];
                            await ApiClient.PostNoResult("api/sessions/answer",
                                new { sessionId = startResp.SessionId, rollNumber = startResp.RollNumber, questionId = q1.QuestionId, selectedOption = "B" });
                            Assert("Live API answer autosave succeeded", true);
                        }
                    }).GetAwaiter().GetResult();
                }
                catch (Exception apiEx)
                {
                    Assert("Live API test", false, apiEx.Message);
                }
            }
        }
        catch (Exception ex)
        {
            Assert("Exception occurred during test execution", false, ex.ToString());
        }

        Console.WriteLine("=================================================");
        Console.WriteLine($"RESULTS: {passed} PASSED, {failed} FAILED");
        Console.WriteLine("=================================================");

        Environment.Exit(failed == 0 ? 0 : 1);
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Live Data Management workflow against EXAMPRO_API_URL (use a test database: it adds records).</summary>
    private static int RunDataTests(bool clearBank = false)
    {
        Console.WriteLine("=================================================");
        Console.WriteLine($"  DATA MANAGEMENT LIVE TESTS against {ApiClient.BaseUrl}");
        Console.WriteLine("=================================================");
        int passed = 0, failed = 0;
        void Assert(string name, bool ok, string detail = "")
        {
            Console.WriteLine(ok ? $" [PASS] {name}" : $" [FAIL] {name} - {detail}");
            if (ok) passed++; else failed++;
        }
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "examcore-live-" + Environment.ProcessId);
            Task.Run(() => clearBank
                ? DataModuleTests.RunClearBankAsync((n, ok, d) => Assert(n, ok, d), dir)
                : DataModuleTests.RunLiveAsync((n, ok, d) => Assert(n, ok, d), dir)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Assert("Live data test ran without exceptions", false, ex.ToString());
        }
        Console.WriteLine($"RESULTS: {passed} PASSED, {failed} FAILED");
        return failed == 0 ? 0 : 1;
    }

    private static bool RendersCleanly(Control control, bool dispose = true)
    {
        try
        {
            if (control is Form form && form.WindowState == FormWindowState.Maximized)
                form.WindowState = FormWindowState.Normal;
            control.Size = new Size(Math.Max(control.Width, 1280), Math.Max(control.Height, 800));
            control.PerformLayout();
            using var bmp = new Bitmap(control.Width, control.Height);
            control.DrawToBitmap(bmp, new Rectangle(Point.Empty, control.Size));
            return true;
        }
        finally
        {
            if (dispose) control.Dispose();
        }
    }
}
