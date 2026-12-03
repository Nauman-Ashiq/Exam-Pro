using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms;

/// <summary>
/// ExamPro.WinForms.exe --ui-test [screenshotFolder]
///
/// Drives the real exam window (real controls, real message loop, real animations) against a
/// local fake server that answers saves after a random 80â€“350 ms delay, and checks that:
/// rapid Next/Previous, navigator jumps and answer changes never freeze the UI, never lose or
/// mix up answers, and never delay question loading. Writes nothing to the real server.
/// </summary>
internal static class UiAnimationTest
{
    private const int QuestionCount = 20;

    public static int Run(string[] args)
    {
        string? shots = args.Length > 0 ? args[0] : null;
        if (shots != null) Directory.CreateDirectory(shots);

        // Fake API on localhost; must be set before ApiClient is first touched.
        int port = FreePort();
        Environment.SetEnvironmentVariable("EXAMPRO_API_URL", $"http://localhost:{port}/");
        var server = new FakeServer(port);
        server.Start();

        ApplicationConfiguration.Initialize();
        Theme.Initialize();
        bool effects = Animator.Enabled;
        Animator.Enabled = true; // test the animated path even if Windows animations are off

        var start = new ExamStartResponse(1, DateTime.UtcNow.AddMinutes(30),
            Enumerable.Range(1, QuestionCount).Select(i => new ExamQuestionItem(100 + i,
                $"Question {i}: which statement about topic {i} is correct?" + (i % 4 == 0 ? " This one has a longer stem so that the card height changes between questions and the transition has to cope with different sizes." : ""),
                $"Option A for {i}", $"Option B for {i}", $"Option C for {i}" + (i % 3 == 0 ? " with a longer explanation that wraps onto a second line on most screens" : ""), $"Option D for {i}", i)).ToList(),
            "UI animation test", "Test student", false, new List<SavedAnswerItem>(), DateTime.UtcNow, "TEST-001");

        var form = new ExamForm(start, "UI animation test", "Test student");
        var t = new Driver(form, shots);
        var results = new List<(string Name, bool Pass, string Detail)>();

        form.Shown += async (_, _) =>
        {
            try { await t.Scenario(results, server); }
            catch (Exception ex) { results.Add(("Scenario ran without exceptions", false, ex.ToString())); }
            finally
            {
                if (!form.IsDisposed && form.Visible)
                {
                    t.Set("submitted", true); // a check failed before the submit: let the window close
                    form.Close();
                }
            }
        };

        Application.ThreadException += (_, e) => results.Add(("No unhandled UI exceptions", false, e.Exception.ToString()));
        Application.Run(form);

        results.Add(("Submit shows the confirmation dialog", t.SubmitDialogShown, t.SubmitDialogText));
        results.Add(("Confirmation shows no marks, percentage or pass/fail", t.SubmitDialogShown && t.SubmitShowsNoMarks, t.SubmitDialogText));
        results.Add(("Exactly one submit reached the server", server.Submits == 1, $"{server.Submits}"));
        results.Add(("Exam requests send no token and include the roll number", server.BadRequests == 0, $"{server.BadRequests} rejected"));
        var markFields = typeof(ExamSubmitResponse).GetProperties().Select(x => x.Name)
            .Where(n => n.Contains("Correct") || n.Contains("Score") || n.Contains("Percent") || n.Contains("Pass")).ToList();
        results.Add(("Submit receipt type carries no marks", markFields.Count == 0, string.Join(", ", markFields)));
        results.Add(("Exam window closed itself after submitting", form.IsDisposed, ""));

        // ---- Portal: sign-in step <-> exam step transition, window fade
        var portal = new DashboardForm();
        portal.Shown += async (_, _) =>
        {
            void Check(string name, bool pass, string detail = "") => results.Add((name, pass, detail));
            T F<T>(string f) => (T)typeof(DashboardForm).GetField(f, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(portal)!;
            void Invoke(string m) => typeof(DashboardForm).GetMethod(m, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(portal, null);
            try
            {
                await Task.Delay(500);
                Check("Portal faded in fully", Math.Abs(portal.Opacity - 1.0) < 0.001, $"opacity {portal.Opacity:0.00}");
                typeof(DashboardForm).GetField("currentStudent", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .SetValue(portal, new StudentRow(1, "Test Student", "SE-001", "Software Engineering", "5", true));
                var sw = Stopwatch.StartNew();
                Invoke("ShowExamStep");
                double cost = sw.Elapsed.TotalMilliseconds;
                var transition = F<ContentTransition>("stepTransition");
                Check("Portal exam step shows immediately and animates", F<TableLayoutPanel>("examPage").Visible && !F<TableLayoutPanel>("signInPage").Visible && transition.IsRunning, $"{cost:0.0} ms");
                if (shots != null)
                {
                    await Task.Delay(150);
                    var b = portal.Bounds;
                    using var bmp = new Bitmap(b.Width, b.Height);
                    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                    bmp.Save(Path.Combine(shots, "07-portal-step-transition.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                await Task.Delay(500);
                Check("Portal transition finished", !transition.IsRunning);
                Invoke("SignOutStudent");
                await Task.Delay(500);
                Check("Portal returns to sign-in step", F<TableLayoutPanel>("signInPage").Visible && !F<TableLayoutPanel>("examPage").Visible && !transition.IsRunning);
            }
            catch (Exception ex) { Check("Portal scenario ran without exceptions", false, ex.ToString()); }
            finally { portal.Close(); }
        };
        Application.Run(portal);
        server.Stop();

        // Admin branding for visual review (no sign-in needed). Windows are shown for real and
        // captured from the screen: DrawToBitmap does not render windows that were never shown.
        if (shots != null)
        {
            void Capture(Form f, string name)
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(80, 60);
                f.Show();
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 900) { Application.DoEvents(); Thread.Sleep(10); } // test harness only
                var b = f.Bounds;
                using var bmp = new Bitmap(b.Width, b.Height);
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                bmp.Save(Path.Combine(shots, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                f.Close();
                f.Dispose();
            }

            Capture(new FormLogin(), "08-admin-login"); // server is stopped: shows the connection banner, no dialog

            // The console itself would load pages from the server, so host just its sidebar.
            using var shell = new Admin.AdminShellForm(new AdminLoginResult(1, "admin"));
            var sidebar = (Control)typeof(Admin.AdminShellForm).GetMethod("BuildSidebar", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(shell, null)!;
            var host = new Form { FormBorderStyle = FormBorderStyle.None, ClientSize = Theme.S(new Size(244, 760)), ShowInTaskbar = false };
            sidebar.Dock = DockStyle.Fill;
            host.Controls.Add(sidebar);
            Capture(host, "09-admin-sidebar");
        }

        Console.WriteLine("=================================================");
        Console.WriteLine("  EXAMPRO UI / ANIMATION TESTS");
        Console.WriteLine($"  Windows animation effects: {(effects ? "on" : "off (forced on for this test)")}");
        Console.WriteLine("=================================================");
        foreach (var (name, pass, detail) in results)
        {
            Console.ForegroundColor = pass ? ConsoleColor.Green : ConsoleColor.Red;
            Console.Write(pass ? " [PASS] " : " [FAIL] ");
            Console.ResetColor();
            Console.WriteLine(string.IsNullOrEmpty(detail) ? name : $"{name} - {detail}");
        }
        int failed = results.Count(r => !r.Pass);
        Console.WriteLine("=================================================");
        Console.WriteLine($"RESULTS: {results.Count - failed} PASSED, {failed} FAILED");
        Console.WriteLine("=================================================");
        return failed == 0 ? 0 : 1;
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private sealed class Driver
    {
        private readonly ExamForm form;
        private readonly string? shots;
        private readonly Stopwatch heartbeatClock = Stopwatch.StartNew();
        private double lastBeat, maxGap;
        public string Phase = "start";
        public readonly List<string> Gaps = new();

        public Driver(ExamForm form, string? shots)
        {
            this.form = form;
            this.shots = shots;
            // UI-thread heartbeat: the largest gap between ticks is the longest the UI was unresponsive.
            var beat = new System.Windows.Forms.Timer { Interval = 10 };
            beat.Tick += (_, _) =>
            {
                double now = heartbeatClock.Elapsed.TotalMilliseconds;
                if (lastBeat > 0)
                {
                    maxGap = Math.Max(maxGap, now - lastBeat);
                    if (now - lastBeat > 40) Gaps.Add($"{Phase}:{now - lastBeat:0}");
                }
                lastBeat = now;
            };
            beat.Start();
            form.FormClosed += (_, _) => beat.Dispose();
        }

        public bool SubmitDialogShown, SubmitShowsNoMarks;
        public string SubmitDialogText = "";

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        private T Get<T>(string field) => (T)typeof(ExamForm).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
        public void Set(string field, object value) => typeof(ExamForm).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(form, value);
        private object? Call(string method, params object?[] args) => typeof(ExamForm).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(form, args);

        private int Current => Get<int>("currentQuestionIndex");
        private ContentTransition Transition => Get<ContentTransition>("questionTransition");
        private OptionCard Option(string letter) => Get<OptionCard>("option" + letter);

        private static Task Wait(int ms) => Task.Delay(ms); // async wait: the message loop keeps running

        private double Timed(Action action)
        {
            var sw = Stopwatch.StartNew();
            action();
            return sw.Elapsed.TotalMilliseconds;
        }

        private void Shot(string name)
        {
            if (shots == null) return;
            var b = form.Bounds;
            using var bmp = new Bitmap(b.Width, b.Height);
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
            bmp.Save(Path.Combine(shots, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }

        private string ShownQuestionNumber() => Get<Label>("lblQuestionNumber").Text;

        public async Task Scenario(List<(string, bool, string)> results, FakeServer server)
        {
            void Check(string name, bool pass, string detail = "") => results.Add((name, pass, pass ? detail : detail));
            await Wait(700); // window fade-in
            Check("Window faded in fully", Math.Abs(form.Opacity - 1.0) < 0.001, $"opacity {form.Opacity:0.00}");
            Shot("01-exam-open");

            Phase = "diag";
            // ---- 0. Cost breakdown of one question switch (diagnostic, always passes)
            {
                var card = Get<CardPanel>("questionCard");
                var renders = new List<double>(); var captures = new List<double>();
                for (int i = 0; i < 6; i++)
                {
                    Set("currentQuestionIndex", i % 2);
                    renders.Add(Timed(() => Call("RenderQuestion")));
                    captures.Add(Timed(() =>
                    {
                        using var bmp = new Bitmap(card.Width, card.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        card.DrawToBitmap(bmp, new Rectangle(Point.Empty, card.Size));
                    }));
                    await Wait(20);
                }
                Check("Diagnostic: RenderQuestion cost", true, $"median {renders.OrderBy(x => x).ElementAt(3):0.0} ms");
                Check("Diagnostic: card DrawToBitmap cost", true, $"median {captures.OrderBy(x => x).ElementAt(3):0.0} ms, card {card.Width}x{card.Height}, screen {form.Width}x{form.Height}, dpi scale {Theme.S(100)}%");
                Set("currentQuestionIndex", 0);
                Call("RenderQuestion");
                await Wait(300);
            }

            Phase = "next";
            // ---- 1. Rapid Next: far faster than one animation
            var nextCosts = new List<double>();
            for (int i = 0; i < QuestionCount - 1; i++)
            {
                nextCosts.Add(Timed(() => Call("NextQuestion")));
                Check($"Next #{i + 1} loads question {i + 2} immediately", Current == i + 1 && ShownQuestionNumber() == $"QUESTION {i + 2} OF {QuestionCount}", $"index {Current}, label '{ShownQuestionNumber()}'");
                if (i == 4) { await Wait(70); Shot("02-next-mid-transition"); } else await Wait(25);
            }
            Check("Next is ignored on the last question", Timed(() => Call("NextQuestion")) >= 0 && Current == QuestionCount - 1);
            await Wait(400);
            Check("Transition overlay is gone after rapid Next", !Transition.IsRunning);
            Check("Next/Previous call cost stays small (max)", nextCosts.Max() < 60, $"avg {nextCosts.Average():0.0} ms, max {nextCosts.Max():0.0} ms");
            Shot("03-last-question");

            Phase = "prev";
            // ---- 1b. A normal-paced Next animates; a click right after it skips straight to the result
            double single = Timed(() => Call("PreviousQuestion"));
            Check("Normal-paced Previous plays the transition", Transition.IsRunning, $"{single:0.0} ms");
            await Wait(40);
            double rapidCost = Timed(() => Call("PreviousQuestion"));
            Check("A click during the transition swaps instantly", !Transition.IsRunning && Current == QuestionCount - 3, $"{rapidCost:0.0} ms");
            await Wait(400);
            Call("NextQuestion"); await Wait(400);
            Call("NextQuestion"); await Wait(400);

            // ---- 2. Rapid Previous
            for (int i = 0; i < 10; i++) { Call("PreviousQuestion"); await Wait(30); }
            Check("Rapid Previous lands on question 10", Current == 9, $"index {Current}");
            await Wait(400);

            Phase = "jump";
            // ---- 3. Navigator jumps (including mid-transition)
            foreach (int target in new[] { 2, 15, 7, 0, 19, 11 })
            {
                Call("ProgressTracker_QuestionClicked", null, target);
                Check($"Navigator jump to question {target + 1} is immediate", Current == target && ShownQuestionNumber() == $"QUESTION {target + 1} OF {QuestionCount}");
                await Wait(target == 7 ? 300 : 60);
            }
            await Wait(400);

            Phase = "answer";
            // ---- 4. Answer every question while navigating; saves are still in flight when we move on
            var expected = new Dictionary<int, string>();
            string[] letters = { "A", "B", "C", "D" };
            Call("ProgressTracker_QuestionClicked", null, 0);
            await Wait(300);
            for (int q = 0; q < QuestionCount; q++)
            {
                if (Current != q) { Call("ProgressTracker_QuestionClicked", null, q); }
                // Click during the transition: answering must finish the animation and take effect at once.
                var first = Option(letters[q % 4]);
                double selectCost = Timed(() => Call("SelectOption", first));
                Check($"Q{q + 1}: selection is immediate during transition", first.Checked && !Transition.IsRunning, $"{selectCost:0.0} ms");
                string final = letters[q % 4];
                if (q % 5 == 0)
                {
                    // Change mind twice quickly: only the latest choice may survive.
                    await Wait(15);
                    Call("SelectOption", Option("D"));
                    await Wait(15);
                    Call("SelectOption", Option("B"));
                    final = "B";
                }
                expected[100 + q + 1] = final;
                if (q == 1) { await Wait(90); Shot("04-option-selected"); }
                if (q < QuestionCount - 1) { Call("NextQuestion"); await Wait(35); }
            }

            Phase = "revisit";
            // ---- 5. Revisit while saves are still running: each question shows its own answer
            var answersNow = Get<Dictionary<int, string>>("answers");
            Check("All 20 answers held in memory", expected.All(kv => answersNow.TryGetValue(kv.Key, out var v) && v == kv.Value),
                string.Join(", ", expected.Where(kv => !answersNow.TryGetValue(kv.Key, out var v) || v != kv.Value).Select(kv => $"Q{kv.Key - 100}")));
            for (int q = QuestionCount - 1; q >= 0; q -= 3)
            {
                Call("ProgressTracker_QuestionClicked", null, q);
                var shown = letters.FirstOrDefault(l => Option(l).Checked);
                Check($"Revisit Q{q + 1} shows its own answer", shown == expected[100 + q + 1], $"shown {shown}, expected {expected[100 + q + 1]}");
                await Wait(40);
            }

            Phase = "review";
            // ---- 6. Review markers
            Call("ProgressTracker_QuestionClicked", null, 4);
            await Wait(300);
            Call("ToggleReview");
            Call("ProgressTracker_QuestionClicked", null, 12);
            await Wait(300);
            Call("ToggleReview");
            var tracker = Get<McqProgressTracker>("progressTracker");
            Check("Review markers set on Q5 and Q13", tracker.IsMarkedForReview(4) && tracker.IsMarkedForReview(12) && !tracker.IsMarkedForReview(5));
            Check("Review marker keeps the answer", Get<Dictionary<int, string>>("answers")[113] == expected[113]);
            await Wait(250);
            Shot("05-review-marked");

            Phase = "wait-saves";
            // ---- 7. Wait for every save, then compare with the server
            var sw = Stopwatch.StartNew();
            while (Get<Dictionary<int, int>>("pendingSaves").Count > 0 && sw.ElapsedMilliseconds < 15000) await Wait(50);
            var confirmed = Get<Dictionary<int, string>>("confirmedAnswers");
            var saved = Get<HashSet<int>>("savedAnswers");
            Check("All saves finished", Get<Dictionary<int, int>>("pendingSaves").Count == 0, $"{sw.ElapsedMilliseconds} ms");
            Check("20 answers confirmed saved", saved.Count == QuestionCount, $"{saved.Count}");
            Check("Client's confirmed answers match the expected answers", expected.All(kv => confirmed.TryGetValue(kv.Key, out var v) && v == kv.Value));
            Check("Server ends with the latest answer for every question", expected.All(kv => server.Latest.TryGetValue(kv.Key, out var v) && v == kv.Value),
                string.Join(", ", expected.Where(kv => !server.Latest.TryGetValue(kv.Key, out var v) || v != kv.Value).Select(kv => $"Q{kv.Key - 100}={(server.Latest.TryGetValue(kv.Key, out var v) ? v : "none")}")));
            Check("Navigation made no API calls (only answer saves reached the server)", server.OtherRequests == 0, $"{server.OtherRequests} other request(s)");
            Check("Navigator shows all 20 answered", Enumerable.Range(0, QuestionCount).All(i => tracker.GetStatus(i) == QuestionBoxStatus.Answered));

            Phase = "soak";
            // ---- 8. Final soak: 3 full passes with Next/Previous at key-repeat speed
            for (int pass = 0; pass < 3; pass++)
            {
                for (int i = 0; i < QuestionCount - 1; i++) { Call("NextQuestion"); await Wait(16); }
                for (int i = 0; i < QuestionCount - 1; i++) { Call("PreviousQuestion"); await Wait(16); }
            }
            await Wait(400);
            Check("Soak ends on question 1 with no overlay left", Current == 0 && !Transition.IsRunning);
            Check("Answers unchanged after soak", expected.All(kv => Get<Dictionary<int, string>>("answers")[kv.Key] == kv.Value));
            Check("Overlay never left on top of the card", !Transition.IsRunning);
            Check("UI never froze (longest UI-thread gap < 100 ms)", maxGap < 100, $"longest gap {maxGap:0} ms; gaps > 40 ms: {(Gaps.Count == 0 ? "none" : string.Join(", ", Gaps))}");
            Shot("06-final");

            // ---- 9. The exam cannot be closed or minimized while in progress
            Phase = "close-lock";
            form.Close();
            await Wait(80);
            Check("Close() is refused during the exam", !form.IsDisposed && form.Visible);
            PostMessage(form.Handle, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
            await Wait(80);
            Check("WM_CLOSE is refused during the exam", !form.IsDisposed && form.Visible);
            SendMessage(form.Handle, 0x0112 /* WM_SYSCOMMAND */, (IntPtr)0xF060 /* SC_CLOSE */, IntPtr.Zero);
            await Wait(80);
            Check("Taskbar/system Close is refused during the exam", !form.IsDisposed && form.Visible);
            SendMessage(form.Handle, 0x0112, (IntPtr)0xF020 /* SC_MINIMIZE */, IntPtr.Zero);
            await Wait(80);
            Check("Minimize is refused during the exam", form.WindowState == FormWindowState.Maximized);
            form.WindowState = FormWindowState.Minimized; // like Win+M / Show desktop
            await Wait(150);
            Check("A forced minimize is undone at once", form.WindowState == FormWindowState.Maximized);
            var key = typeof(ExamForm).GetMethod("ProcessCmdKey", BindingFlags.NonPublic | BindingFlags.Instance)!;
            bool altF4 = (bool)key.Invoke(form, new object[] { new Message(), Keys.Alt | Keys.F4 })!;
            bool escape = (bool)key.Invoke(form, new object[] { new Message(), Keys.Escape })!;
            await Wait(80);
            Check("Alt+F4 and Escape are swallowed during the exam", altF4 && escape && !form.IsDisposed && form.Visible);

            // ---- 10. Submit: confirmation only, no marks; then the window closes itself
            Phase = "submit";
            var watcher = new System.Windows.Forms.Timer { Interval = 50 };
            watcher.Tick += (_, _) =>
            {
                var dialog = Application.OpenForms.OfType<ExamSubmittedDialog>().FirstOrDefault();
                if (dialog == null || !dialog.Visible) return;
                watcher.Stop();
                var texts = new List<string>();
                void Collect(Control c) { if (!string.IsNullOrWhiteSpace(c.Text)) texts.Add(c.Text); foreach (Control child in c.Controls) Collect(child); }
                Collect(dialog);
                string all = string.Join(" | ", texts);
                SubmitDialogText = all;
                SubmitDialogShown = true;
                SubmitShowsNoMarks = !(all.Contains("17") || all.Contains("85") || all.Contains('%') ||
                                      all.Contains("PASS", StringComparison.OrdinalIgnoreCase) || all.Contains("Score", StringComparison.OrdinalIgnoreCase) ||
                                      all.Contains("Correct", StringComparison.OrdinalIgnoreCase));
                Shot("10-submitted");
                dialog.Close();
            };
            watcher.Start();
            await (Task)Call("SubmitExam", false)!;
        }
    }

    internal sealed class FakeServer
    {
        private readonly HttpListener listener = new();
        private readonly Random random = new(42);
        public ConcurrentDictionary<int, string> Latest { get; } = new();
        public int OtherRequests;
        public int Submits;
        public int BadRequests;

        public FakeServer(int port) => listener.Prefixes.Add($"http://localhost:{port}/");

        public void Start()
        {
            listener.Start();
            Task.Run(async () =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync(); } catch { return; }
                    _ = Task.Run(async () =>
                    {
                        using var reader = new StreamReader(ctx.Request.InputStream);
                        var body = await reader.ReadToEndAsync();

                        // Token authentication was removed: exam calls must carry no token headers
                        // and must identify the attempt by sessionId + rollNumber.
                        bool examCall = ctx.Request.Url!.AbsolutePath.Contains("/api/sessions/");
                        if (examCall && (ctx.Request.Headers["Authorization"] != null
                                         || ctx.Request.Headers["X-Session-Token"] != null
                                         || !body.Contains("\"rollNumber\":\"TEST-001\"")))
                        {
                            Interlocked.Increment(ref BadRequests);
                            ctx.Response.StatusCode = 400;
                            ctx.Response.Close();
                            return;
                        }

                        if (ctx.Request.Url!.AbsolutePath.EndsWith("/api/sessions/answer"))
                        {
                            int delay; lock (random) delay = random.Next(80, 350);
                            await Task.Delay(delay); // network + database latency
                            using var doc = JsonDocument.Parse(body);
                            Latest[doc.RootElement.GetProperty("questionId").GetInt32()] = doc.RootElement.GetProperty("selectedOption").GetString()!;
                        }
                        else if (ctx.Request.Url!.AbsolutePath.EndsWith("/api/sessions/submit"))
                        {
                            Interlocked.Increment(ref Submits);
                            var json = System.Text.Encoding.UTF8.GetBytes("{\"sessionId\":1,\"status\":\"Submitted\",\"answeredQuestions\":20,\"totalQuestions\":20,\"submittedAtUtc\":\"2026-12-01T10:00:00Z\"}");
                            ctx.Response.ContentType = "application/json";
                            ctx.Response.StatusCode = 200;
                            await ctx.Response.OutputStream.WriteAsync(json);
                            ctx.Response.Close();
                            return;
                        }
                        else Interlocked.Increment(ref OtherRequests);
                        ctx.Response.StatusCode = 200;
                        ctx.Response.Close();
                    });
                }
            });
        }

        public void Stop() { try { listener.Stop(); } catch { } }
    }
}
