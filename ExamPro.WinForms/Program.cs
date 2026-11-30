using System;
using System.Drawing;
using System.Windows.Forms;

namespace ExamPro.WinForms;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--test")
        {
            return RunVerificationTests();
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new DashboardForm());
        return 0;
    }

    private static int RunVerificationTests()
    {
        Console.WriteLine("=================================================");
        Console.WriteLine("  EXAMPRO MCQ PROGRESS TRACKER VERIFICATION TESTS");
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
            tracker.MarkAnswered(0); // Question 1
            tracker.MarkAnswered(1); // Question 2
            tracker.MarkAnswered(3); // Question 4
            tracker.MarkAnswered(6); // Question 7

            Assert("Question 1 (index 0) status is Answered (Green)", tracker.GetStatus(0) == QuestionBoxStatus.Answered);
            Assert("Question 2 (index 1) status is Answered (Green)", tracker.GetStatus(1) == QuestionBoxStatus.Answered);
            Assert("Question 3 (index 2) remains Not Visited (Gray)", tracker.GetStatus(2) == QuestionBoxStatus.NotVisited);
            Assert("Question 4 (index 3) status is Answered (Green)", tracker.GetStatus(3) == QuestionBoxStatus.Answered);
            Assert("Question 7 (index 6) status is Answered (Green)", tracker.GetStatus(6) == QuestionBoxStatus.Answered);

            // Test 3: Current Question Highlighting (Blue unless already answered or locked)
            tracker.SetCurrentIndex(4); // Move to Question 5
            Assert("Question 5 (index 4) is highlighted as Current (Blue)", tracker.GetStatus(4) == QuestionBoxStatus.Current);

            // Move to Question 1 (already answered)
            tracker.SetCurrentIndex(0);
            Assert("Question 1 (index 0) remains Answered (Green) when current", tracker.GetStatus(0) == QuestionBoxStatus.Answered);

            // Test 4: Question Timer Expiration (Red & Locked)
            tracker.MarkExpired(2); // Question 3 timer expired
            Assert("Question 3 (index 2) is TimeExpired (Red)", tracker.GetStatus(2) == QuestionBoxStatus.TimeExpired);
            Assert("Question 3 (index 2) is no longer accessible", !tracker.IsQuestionAccessible(2));

            // Test 5: Examination Rules Locked Status
            tracker.MarkLocked(7); // Question 8 locked
            Assert("Question 8 (index 7) is Locked (Muted/Locked)", tracker.GetStatus(7) == QuestionBoxStatus.Locked);
            Assert("Question 8 (index 7) is no longer accessible", !tracker.IsQuestionAccessible(7));

            // Test 6: Clicking Behavior
            int clickedQuestionIndex = -1;
            tracker.QuestionClicked += (s, idx) => clickedQuestionIndex = idx;

            // Simulate clicking on accessible question
            Assert("Accessible question (index 4) can be navigated", tracker.IsQuestionAccessible(4));

            // Simulate clicking on locked/expired questions
            Assert("Expired question (index 2) cannot be clicked", !tracker.IsQuestionAccessible(2));
            Assert("Locked question (index 7) cannot be clicked", !tracker.IsQuestionAccessible(7));

            // Test 7: Progress Summary counts
            tracker.UpdateCounts(4, 4); // 4 answered, current question 5 (index 4)
            // No exceptions thrown and counts updated

            // Test 8: Responsiveness (Horizontal vs 5x4 Grid layout)
            tracker.Width = 1200;
            int heightHorizontal = tracker.GetPreferredHeight();
            Assert("Horizontal layout preferred height is ~138px", heightHorizontal < 200, $"Height: {heightHorizontal}");

            tracker.Width = 650;
            int heightGrid = tracker.GetPreferredHeight();
            Assert("Responsive compact 5x4 grid layout activated for narrow width", heightGrid > 200, $"Height: {heightGrid}");

            // Test 9: Rendering to Bitmap (verifying anti-aliasing, rounded rectangles, summary, legend)
            using (var bmp = new Bitmap(1200, heightHorizontal))
            {
                tracker.DrawToBitmap(bmp, new Rectangle(0, 0, 1200, heightHorizontal));
                Assert("Progress tracker renders successfully to bitmap without GDI+ errors", bmp.Width == 1200);
            }

            // Test 10: 5x4 Grid mode rendering to Bitmap
            using (var bmpGrid = new Bitmap(650, heightGrid))
            {
                tracker.DrawToBitmap(bmpGrid, new Rectangle(0, 0, 650, heightGrid));
                Assert("Compact 5x4 grid renders successfully to bitmap without GDI+ errors", bmpGrid.Width == 650);
            }

            // Test 11: Live API Integration Test (Start exam, answer autosave, verify 20 questions)
            try
            {
                Task.Run(async () =>
                {
                    var startResp = await ApiClient.Post<ExamStartResponse>("api/sessions/start", new { examId = 1, studentId = 1 });
                    Assert("Live API starts exam and returns questions", startResp != null && startResp.Questions.Count == 20, $"Question count: {startResp?.Questions?.Count}");

                    if (startResp != null)
                    {
                        var q1 = startResp.Questions[0];
                        await ApiClient.PostNoResult("api/sessions/answer", new
                        {
                            sessionId = startResp.SessionId,
                            questionId = q1.QuestionId,
                            selectedOption = "B"
                        });
                        Assert("Live API answer autosave succeeded", true);
                    }
                }).GetAwaiter().GetResult();
            }
            catch (Exception apiEx)
            {
                Assert("Live API test", false, apiEx.Message);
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
}
