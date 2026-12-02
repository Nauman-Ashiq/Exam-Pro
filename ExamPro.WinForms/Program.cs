using System;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Admin;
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

            // Test 8: Responsiveness (Horizontal vs 5x4 Grid layout)
            tracker.Width = 1200;
            int heightHorizontal = tracker.GetPreferredHeight();
            Assert("Horizontal layout preferred height is ~138px", heightHorizontal < 200, $"Height: {heightHorizontal}");

            tracker.Width = 650;
            int heightGrid = tracker.GetPreferredHeight();
            Assert("Responsive compact 5x4 grid layout activated for narrow width", heightGrid > 200, $"Height: {heightGrid}");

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
            var (imported, importErrors) = QuestionCsv.Read("Text,OptionA,OptionB,OptionC,OptionD,CorrectOption\nQ1,a,b,c,d,b\n,a,b,c,d,A\nQ3,a,b,c,d,E\n");
            Assert("Question CSV import accepts valid rows and reports bad ones",
                imported.Count == 1 && imported[0].CorrectOption == "B" && importErrors.Count == 2, string.Join("; ", importErrors));
            Assert("CSV export neutralises spreadsheet formulas", Csv.Escape("=HYPERLINK(1)") == "'=HYPERLINK(1)");

            // Test 13: Every screen builds and renders offline (no server calls in constructors)
            Assert("Student portal builds and renders", RendersCleanly(new DashboardForm()));
            Assert("Admin sign-in builds and renders", RendersCleanly(new FormLogin()));
            Assert("Admin console builds and renders", RendersCleanly(new AdminShellForm(new AdminLoginResult("t", "admin", DateTime.UtcNow.AddHours(1)))));
            foreach (var page in new AdminPage[] { new DashboardPage(), new StudentsPage(), new QuestionsPage(), new ExamsPage(), new ResultsPage(), new AuditPage(), new AdminsPage() })
                Assert($"Admin page '{page.Title}' builds and renders", RendersCleanly(page));
            Assert("Student editor builds", RendersCleanly(new StudentEditorDialog(null)));
            Assert("Question editor builds", RendersCleanly(new QuestionEditorDialog(null, new[] { "C++" })));
            Assert("Exam editor builds", RendersCleanly(new ExamEditorDialog(null, new[] { "C++" })));

            var sample = new ExamStartResponse(1, DateTime.UtcNow.AddMinutes(30),
                Enumerable.Range(1, 20).Select(i => new ExamQuestionItem(i, $"Question {i}?", "A", "B", "C", "D", i)).ToList(),
                "token", "Sample exam", "Sample student", true,
                new() { new SavedAnswerItem(2, "C") }, DateTime.UtcNow);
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
                                new { sessionId = startResp.SessionId, questionId = q1.QuestionId, selectedOption = "B" },
                                startResp.AccessToken);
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
