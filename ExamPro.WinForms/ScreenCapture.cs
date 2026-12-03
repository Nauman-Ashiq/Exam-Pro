using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Admin;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms;

/// <summary>
/// --screens &lt;dir&gt; [file]: loads each Data Management screen from the server in EXAMPRO_API_URL and
/// saves a PNG of it, so the layout can be reviewed with real data. With a file, also captures the
/// import wizard's preview and results stages for that file. Developer tool; not used by the app.
/// </summary>
public static class ScreenCapture
{
    public static int Run(string dir, string? importFile)
    {
        Directory.CreateDirectory(dir);
        ApplicationConfiguration.Initialize();
        Theme.Initialize();
        ApiClient.CurrentAdmin = "screens";

        var host = new Form { Size = new Size(1120, 700), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0), ShowInTaskbar = false, Text = "capture" };
        host.Shown += async (_, _) =>
        {
            try
            {
                foreach (var page in new AdminPage[] { new DataManagementPage(), new ImportCenterPage(), new ExportCenterPage(), new ImportHistoryPage(), new CatalogPage(), new StudentsPage(), new QuestionsPage(), new ExamsPage() })
                {
                    host.Controls.Clear();
                    page.Dock = DockStyle.Fill;
                    page.Padding = new Padding(24);
                    host.Controls.Add(page);
                    await page.ReloadAsync();
                    await Task.Delay(300);
                    Save(host, Path.Combine(dir, $"page-{Safe(page.Title)}.png"));
                }

                var summary = await ApiClient.Get<QuestionBankSummary>("api/questions/bank-summary");
                if (summary != null)
                {
                    var clear = new ClearQuestionBankDialog(summary) { StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0) };
                    clear.Show();
                    Save(clear, Path.Combine(dir, "dialog-clear-question-bank.png"));
                    clear.Close();
                }

                if (importFile != null)
                {
                    var wizard = new ImportWizardForm(Path.GetFileName(importFile).Contains("student", StringComparison.OrdinalIgnoreCase) ? Files.ImportClient.Students : Files.ImportClient.Questions)
                    { StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0) };
                    wizard.Show();
                    Save(wizard, Path.Combine(dir, "wizard-1-select.png"));
                    await wizard.OpenFileForTestAsync(importFile);
                    await Task.Delay(300);
                    Save(wizard, Path.Combine(dir, "wizard-4-preview.png"));
                    wizard.Close();
                }
                Console.WriteLine($"Screens saved to {dir}");
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex);
                Environment.ExitCode = 1;
            }
            finally
            {
                host.Close();
            }
        };
        Application.Run(host);
        return Environment.ExitCode;
    }

    /// <summary>--exam-screen &lt;png&gt; [questions] [width] [height]: renders the exam window offline (sample questions, no server).</summary>
    public static int RunExamScreen(string path, int questions = 50, int width = 1920, int height = 1080)
    {
        ApplicationConfiguration.Initialize();
        Theme.Initialize();
        var start = new ExamStartResponse(1, DateTime.UtcNow.AddMinutes(60),
            Enumerable.Range(1, questions).Select(i => new ExamQuestionItem(i, $"Sample question {i}: what do arrows in a flowchart show?",
                "Flow of control", "Loops only", "Input only", "Decisions only", i)).ToList(),
            "OOP C++ Examination", "Sample Student", false, new List<SavedAnswerItem> { new(3, "A"), new(4, "B") }, DateTime.UtcNow, "26000000-001");
        using var form = new ExamForm(start, "OOP C++ Examination", "Sample Student")
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-4000, 0), WindowState = FormWindowState.Normal, Size = new Size(width, height)
        };
        form.Shown += async (_, _) =>
        {
            // The exam window maximises itself when it loads; size it explicitly for the capture.
            form.WindowState = FormWindowState.Normal;
            form.Bounds = new Rectangle(-4000, 0, width, height);
            await Task.Delay(1200); // let entrance animations and relayout finish
            Save(form, path);
            Console.WriteLine($"Saved {path}");
            // The exam window refuses to close before submission (by design), so end this capture process.
            Environment.Exit(0);
        };
        Application.Run(form);
        return 0;
    }

    /// <summary>--exam-editor-screen &lt;folder&gt;: renders the New exam and Edit exam dialogs offline.</summary>
    public static int RunExamEditorScreens(string dir)
    {
        Directory.CreateDirectory(dir);
        ApplicationConfiguration.Initialize();
        Theme.Initialize();
        var subjects = new[] { "OOP C++", "C# Programming", "Computer Networks" };
        var dialogs = new (string File, Form Dialog)[]
        {
            ("exam-editor-new.png", new ExamEditorDialog(null, subjects)),
            ("exam-editor-oop.png", new ExamEditorDialog(new ExamRow(9, "C++ (OOP) Examination", 50, 60, 1, true, "OOP C++", 50, "ABC123", 0, DateTime.UtcNow, "Intermediate"), subjects)),
            ("exam-editor-other.png", new ExamEditorDialog(new ExamRow(3, "OOP C++ Examination", 50, 60, 1, true, "OOP C++", 50, "VZ3SQJ", 0, DateTime.UtcNow, ""), subjects)),
            ("delete-draft.png", new ExamDeleteDialog(new ExamRow(5, "C++ (DS) Examination", 50, 60, 1, false, "OOP C++", 50, "", 0, DateTime.UtcNow, "Advanced"))),
            ("delete-published.png", new ExamDeleteDialog(new ExamRow(3, "OOP C++ Examination", 50, 60, 1, true, "OOP C++", 50, "VZ3SQJ", 4, DateTime.UtcNow, ""))),
        };
        foreach (var (file, dialog) in dialogs)
        {
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = new Point(-3000, 0);
            dialog.Show();
            Application.DoEvents();
            Save(dialog, Path.Combine(dir, file));
            dialog.Close();
        }
        Console.WriteLine($"Saved to {dir}");
        return 0;
    }

    private static void Save(Control c, string path)
    {
        c.PerformLayout();
        Application.DoEvents();
        using var bmp = new Bitmap(c.Width, c.Height);
        c.DrawToBitmap(bmp, new Rectangle(Point.Empty, c.Size));
        bmp.Save(path, ImageFormat.Png);
    }

    private static string Safe(string s) => string.Concat(s.ToLowerInvariant().Split(' '));
}
