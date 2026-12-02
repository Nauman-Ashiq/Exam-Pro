using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Admin;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms;

/// <summary>
/// Student portal: sign in with a roll number, pick a published exam, enter the
/// invigilator's access code (when the exam has one) and start or resume the exam.
/// </summary>
public class DashboardForm : Form
{
    private const int CardWidth = 460;

    // Sign-in step
    private readonly ThemedTextBox txtRollNumber;
    private readonly ThemedButton btnLogin;
    private readonly StatusBanner lblStatus;
    private readonly TableLayoutPanel signInPage;

    // Exam step
    private readonly TableLayoutPanel examPage;
    private readonly Avatar avatar;
    private readonly Label lblWelcome;
    private readonly Label lblStudentInfo;
    private readonly Label lblExam;
    private readonly ThemedComboBox cmbExams;
    private readonly Label lblExamFacts;
    private readonly Label lblAccessCode;
    private readonly ThemedTextBox txtAccessCode;
    private readonly StatusBanner examStatus;
    private readonly ThemedButton btnStartExam;

    private readonly Label lblServer;
    private StudentRow? currentStudent;
    private readonly ContentTransition stepTransition;
    private readonly CardPanel card;

    public DashboardForm()
    {
        Theme.ApplyWindowDefaults(this);
        Text = $"{Brand.AppName} - Student Portal";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = Theme.S(new Size(980, 640));
        Size = Theme.S(new Size(1120, 720));
        KeyPreview = true;
        DoubleBuffered = true;
        WindowFader.FadeInOnShow(this, 220);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        lblServer = UiFactory.Label($"Server: {ApiClient.BaseUrl}", Theme.Small, Theme.SidebarMuted);
        root.Controls.Add(BuildBrandPanel(), 0, 0);

        // ---------------- Right side: a centred card that hosts the two steps
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, BackColor = Theme.Background, Margin = new Padding(0) };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        card = new CardPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = Theme.S(36, 32, 36, 32),
            Margin = Theme.S(24, 24, 24, 24)
        };
        int inner = Theme.S(CardWidth);

        // Step 1: sign in
        signInPage = UiFactory.Stack(inner);
        signInPage.AddRow(UiFactory.Label("Student sign in", Theme.H1, Theme.Text));
        signInPage.AddRow(UiFactory.Paragraph("Enter the roll number issued by your department to see the examinations available to you.",
            Theme.Body, Theme.TextMuted, inner)).Margin = new Padding(0, 0, 0, Theme.S(24));
        signInPage.AddRow(UiFactory.FieldLabel("Roll number"));
        txtRollNumber = signInPage.AddRow(new ThemedTextBox { PlaceholderText = "e.g. SE-001", MaxLength = 50 });
        txtRollNumber.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; btnLogin!.PerformClick(); } };
        lblStatus = signInPage.AddRow(new StatusBanner());
        btnLogin = signInPage.AddRow(new ThemedButton("Continue") { IconGlyph = Icons.Forward });
        btnLogin.Margin = new Padding(0, Theme.S(4), 0, Theme.S(20));
        btnLogin.Click += async (s, e) => await LoginStudent();
        // Students and administrators use the same entry field. If the value is not
        // a valid student roll number, the administrator sign-in is offered automatically.

        // Step 2: choose exam
        examPage = UiFactory.Stack(inner);
        examPage.Visible = false;

        var who = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, Theme.S(20)), BackColor = Color.Transparent };
        who.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        who.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        who.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        avatar = new Avatar(48) { Margin = new Padding(0, 0, Theme.S(14), 0) };
        var whoText = UiFactory.Stack();
        lblWelcome = whoText.AddRow(UiFactory.Label("", Theme.H2, Theme.Text));
        lblStudentInfo = whoText.AddRow(UiFactory.Label("", Theme.Small, Theme.TextMuted));
        who.Controls.Add(avatar, 0, 0);
        who.Controls.Add(whoText, 1, 0);
        var signOut = UiFactory.Link("Not you?", SignOutStudent);
        signOut.Anchor = AnchorStyles.Right;
        who.Controls.Add(signOut, 2, 0);
        examPage.AddRow(who);

        lblExam = examPage.AddRow(UiFactory.FieldLabel("Available examination"));
        cmbExams = examPage.AddRow(new ThemedComboBox());
        cmbExams.SelectedIndexChanged += (_, _) => UpdateExamDetails();

        lblExamFacts = examPage.AddRow(UiFactory.Paragraph("", Theme.Small, Theme.TextSecondary, inner));
        lblExamFacts.Margin = new Padding(0, 0, 0, Theme.S(16));

        lblAccessCode = examPage.AddRow(UiFactory.FieldLabel("Access code (announced by your invigilator)"));
        txtAccessCode = examPage.AddRow(new ThemedTextBox { PlaceholderText = "6-character code", MaxLength = 12, CharacterCasing = CharacterCasing.Upper });
        txtAccessCode.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; btnStartExam!.PerformClick(); } };

        examPage.AddRow(UiFactory.Paragraph(
            "Once started, the exam opens full screen and the timer keeps running. Answers are saved automatically " +
            "after every selection. If this computer restarts, sign in again to continue where you left off.",
            Theme.Small, Theme.TextMuted, inner)).Margin = new Padding(0, Theme.S(2), 0, Theme.S(16));

        examStatus = examPage.AddRow(new StatusBanner());
        btnStartExam = examPage.AddRow(new ThemedButton("Start examination", ButtonVariant.Success) { IconGlyph = Icons.Exam });
        btnStartExam.Click += async (s, e) => await StartExam();

        var pages = UiFactory.Stack(inner);
        pages.AddRow(signInPage);
        pages.AddRow(examPage);
        card.Controls.Add(pages);

        content.Controls.Add(card, 1, 1);
        root.Controls.Add(content, 1, 0);
        // Sign-in step <-> exam step: the card slides and fades instead of jumping.
        stepTransition = new ContentTransition(content);
        Controls.Add(root);

        AcceptButton = null; // Enter is handled per field so it never starts an exam by accident.
        Shown += (_, _) => txtRollNumber.Focus();
    }

    private Control BuildBrandPanel()
    {
        var brand = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Sidebar, Margin = new Padding(0), Padding = Theme.S(48, 48, 48, 32) };
        brand.Paint += (_, e) =>
        {
            // Subtle decorative rings in the corner; purely visual.
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Color.FromArgb(22, 255, 255, 255), Theme.S(2f));
            for (int i = 0; i < 4; i++)
            {
                int r = Theme.S(180 + i * 90);
                g.DrawEllipse(pen, brand.Width - r / 2, brand.Height - r / 2, r, r);
            }
        };

        var stack = UiFactory.Stack();
        stack.Dock = DockStyle.Top;

        // App logo: built by the UORMSSN community.
        var logo = UiFactory.Row();
        logo.Controls.Add(new LogoMark(60) { Margin = new Padding(0, 0, Theme.S(14), 0) });
        var logoText = UiFactory.Stack();
        logoText.Margin = new Padding(0, Theme.S(6), 0, 0);
        logoText.AddRow(new Label { Text = Brand.AppName, Font = Theme.H1, ForeColor = Color.White, AutoSize = true, Margin = new Padding(0) }, stretch: false);
        logoText.AddRow(new Label { Text = $"by {Brand.CommunityName} · {Brand.CommunityFullName}", Font = Theme.Small, ForeColor = Theme.SidebarMuted, AutoSize = true, Margin = new Padding(0), UseMnemonic = false }, stretch: false);
        logo.Controls.Add(logoText);
        stack.AddRow(logo, stretch: false).Margin = new Padding(0, 0, 0, Theme.S(48));

        stack.AddRow(new Label { Text = "Computer-based\nexamination", Font = Theme.Display, ForeColor = Color.White, AutoSize = true, Margin = new Padding(0, 0, 0, Theme.S(14)) }, stretch: false);
        stack.AddRow(new Label
        {
            Text = "Sit your exam securely in the university computer lab. Your answers are saved to the central server as you go.",
            Font = Theme.Body, ForeColor = Theme.SidebarText, AutoSize = true, MaximumSize = new Size(Theme.S(360), 0), Margin = new Padding(0, 0, 0, Theme.S(36))
        }, stretch: false);

        foreach (var (glyph, line) in new[]
        {
            (Icons.Accept, "Answers autosave after every selection"),
            (Icons.Clock, "Live exam and per-question timers"),
            (Icons.Shield, "Results graded on the server only")
        })
        {
            var row = UiFactory.Row();
            row.Margin = new Padding(0, 0, 0, Theme.S(12));
            row.Controls.Add(new Label { Text = glyph, Font = Icons.Font, ForeColor = Color.FromArgb(134, 239, 172), AutoSize = true, Margin = new Padding(0, Theme.S(2), Theme.S(10), 0) });
            row.Controls.Add(new Label { Text = line, Font = Theme.Body, ForeColor = Theme.SidebarText, AutoSize = true, Margin = new Padding(0) });
            stack.AddRow(row, stretch: false);
        }

        // Institution: the university that runs the examinations.
        var university = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 2, RowCount = 1, AutoSize = true, BackColor = Theme.Sidebar, Margin = new Padding(0), Padding = new Padding(0, 0, 0, Theme.S(18)) };
        university.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        university.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        university.Controls.Add(new UniversityMark(64) { Margin = new Padding(0, 0, Theme.S(14), 0) }, 0, 0);
        var universityText = UiFactory.Stack();
        universityText.Anchor = AnchorStyles.Left;
        universityText.AddRow(new Label { Text = Brand.UniversityName, Font = Theme.H3, ForeColor = Color.White, AutoSize = true, Margin = new Padding(0), UseMnemonic = false }, stretch: false);
        universityText.AddRow(new Label { Text = "Official examination portal", Font = Theme.Small, ForeColor = Theme.SidebarText, AutoSize = true, Margin = new Padding(0, Theme.S(2), 0, 0) }, stretch: false);
        university.Controls.Add(universityText, 1, 0);

        lblServer.Dock = DockStyle.Bottom;
        brand.Controls.Add(stack);
        brand.Controls.Add(university);
        brand.Controls.Add(lblServer); // docked last = bottom-most
        return brand;
    }

    private async Task LoginStudent()
    {
        string rollNumber = txtRollNumber.Text.Trim();

        if (string.IsNullOrWhiteSpace(rollNumber))
        {
            txtRollNumber.HasError = true;
            lblStatus.Show("Please enter your roll number.", BannerKind.Error);
            txtRollNumber.Focus();
            return;
        }

        try
        {
            btnLogin.Enabled = false;
            btnLogin.Busy = true;
            btnLogin.Text = "Checking…";
            lblStatus.Show("Checking student information…", BannerKind.Info);

            // The server looks the roll number up; the student list is never downloaded.
            currentStudent = await ApiClient.Post<StudentRow>("api/students/lookup", new { rollNumber });

            if (currentStudent == null || !currentStudent.IsActive)
            {
                lblStatus.Show("Student not found or inactive.", BannerKind.Error);
                return;
            }

            lblStatus.Clear();
            ShowExamStep();
            await LoadExams();
        }
        catch (ApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // A non-student identifier falls through to administrator authentication.
            // The admin dialog still verifies the password against the API; this is
            // not a role bypass and does not grant access based on the username alone.
            lblStatus.Show("Student not found. Opening administrator sign-in…", BannerKind.Info);
            OpenAdminConsole();
        }
        catch (Exception ex)
        {
            lblStatus.Show(ex.Message, BannerKind.Error);
        }
        finally
        {
            btnLogin.Busy = false;
            btnLogin.Enabled = true;
            btnLogin.Text = "Continue";
        }
    }

    private void ShowExamStep()
    {
        if (currentStudent == null) return;

        avatar.Text = currentStudent.FullName;
        lblWelcome.Text = $"Welcome, {currentStudent.FullName}";
        var details = new List<string> { currentStudent.RollNumber };
        if (!string.IsNullOrWhiteSpace(currentStudent.Department)) details.Add(currentStudent.Department);
        if (!string.IsNullOrWhiteSpace(currentStudent.Semester)) details.Add($"Semester {currentStudent.Semester}");
        lblStudentInfo.Text = string.Join("  ·  ", details);

        stepTransition.Run(() =>
        {
            signInPage.Visible = false;
            examPage.Visible = true;
            examStatus.Clear();
            txtAccessCode.Text = "";
        }, card, 1, TransitionAxis.Horizontal, 32, 260);
    }

    private void SignOutStudent()
    {
        currentStudent = null;
        stepTransition.Run(() =>
        {
            cmbExams.DataSource = null;
            examPage.Visible = false;
            signInPage.Visible = true;
            txtRollNumber.Text = "";
            lblStatus.Clear();
        }, card, -1, TransitionAxis.Horizontal, 32, 260);
        txtRollNumber.Focus();
    }

    private async Task LoadExams()
    {
        try
        {
            cmbExams.Enabled = false;
            btnStartExam.Enabled = false;
            examStatus.Show("Loading available examinations…", BannerKind.Info);

            var exams = await ApiClient.Get<List<AvailableExam>>("api/exams/available");

            cmbExams.DataSource = null;
            if (exams == null || exams.Count == 0)
            {
                examStatus.Show("No published examinations are available right now. Please wait for your invigilator.", BannerKind.Warning);
                lblExamFacts.Text = "";
                SetAccessCodeVisible(false);
                return;
            }

            cmbExams.DisplayMember = nameof(AvailableExam.Title);
            cmbExams.ValueMember = nameof(AvailableExam.Id);
            cmbExams.DataSource = exams;
            examStatus.Clear();
            UpdateExamDetails();
        }
        catch (Exception ex)
        {
            examStatus.Show(ex.Message, BannerKind.Error);
        }
        finally
        {
            cmbExams.Enabled = cmbExams.Items.Count > 0;
            btnStartExam.Enabled = cmbExams.Items.Count > 0;
        }
    }

    private void UpdateExamDetails()
    {
        if (cmbExams.SelectedItem is not AvailableExam exam)
        {
            lblExamFacts.Text = "";
            SetAccessCodeVisible(false);
            return;
        }

        var facts = new List<string>
        {
            $"{exam.QuestionCount} questions",
            $"{exam.DurationMinutes} minutes",
            $"{exam.MarksPerQuestion:0.##} mark{(exam.MarksPerQuestion == 1 ? "" : "s")} each"
        };
        if (!string.IsNullOrWhiteSpace(exam.Subject)) facts.Insert(0, exam.Subject);
        lblExamFacts.Text = string.Join("   •   ", facts);
        SetAccessCodeVisible(exam.RequiresAccessCode);
    }

    private void SetAccessCodeVisible(bool visible)
    {
        lblAccessCode.Visible = visible;
        txtAccessCode.Visible = visible;
    }

    private async Task StartExam()
    {
        if (currentStudent == null ||
            cmbExams.SelectedItem is not AvailableExam selectedExam)
        {
            examStatus.Show("Please select an examination.", BannerKind.Warning);
            return;
        }

        if (selectedExam.RequiresAccessCode && string.IsNullOrWhiteSpace(txtAccessCode.Text))
        {
            txtAccessCode.HasError = true;
            examStatus.Show("Enter the access code announced by your invigilator.", BannerKind.Warning);
            txtAccessCode.Focus();
            return;
        }

        try
        {
            btnStartExam.Enabled = false;
            btnStartExam.Busy = true;
            btnStartExam.Text = "Starting examination…";
            examStatus.Show("Preparing your question paper…", BannerKind.Info);

            // No silent retry on another endpoint: a retry could hide the real error
            // (e.g. "Not enough active questions").
            var result = await ApiClient.Post<ExamStartResponse>(
                "api/sessions/start",
                new
                {
                    examId = selectedExam.Id,
                    rollNumber = currentStudent.RollNumber,
                    accessCode = txtAccessCode.Text.Trim()
                });

            if (result == null)
                throw new ApiException("No exam response received.");

            if (result.Questions == null || result.Questions.Count == 0)
                throw new ApiException("The server returned an exam with no questions.");

            examStatus.Clear();
            txtAccessCode.Text = "";

            using ExamForm examForm = new ExamForm(result, selectedExam.Title, currentStudent.FullName);

            // The exam window fades in over the portal; the portal hides once it is fully covered.
            examForm.EntranceCompleted += (_, _) => Hide();
            btnStartExam.Busy = false;
            try
            {
                examForm.ShowDialog(this);
            }
            finally
            {
                // Reset for the next student while hidden, then fade the portal back in.
                if (!Visible) SignOutStudent();
                WindowFader.ShowFaded(this);
                Activate();
            }

            // The attempt is over: return to the sign-in screen for the next student.
            if (currentStudent != null) SignOutStudent();
        }
        catch (ApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            txtAccessCode.HasError = true;
            examStatus.Show(ex.Message, BannerKind.Error);
        }
        catch (Exception ex)
        {
            examStatus.Show(ex.Message, BannerKind.Error);
        }
        finally
        {
            btnStartExam.Busy = false;
            btnStartExam.Enabled = true;
            btnStartExam.Text = "Start examination";
        }
    }

    private void OpenAdminConsole()
    {
        Hide();
        try
        {
            AdminLauncher.Run(this);
        }
        finally
        {
            WindowFader.ShowFaded(this);
            Activate();
            txtRollNumber.Focus();
        }
    }
}

/// <summary>The app logo: the UORMSSN (Students Skills Networks Society) community logo, which built ExamCore.</summary>
public class LogoMark : BrandImage
{
    public LogoMark(int size = 40) : base(Brand.CommunityLogo, size, size) { }
}

/// <summary>The University of Rasul, Mandi Bahauddin crest (shield), sized by height.</summary>
public class UniversityMark : BrandImage
{
    public UniversityMark(int height)
        : base(Brand.UniversityShield,
               (int)Math.Round(height * Brand.UniversityShield.Width / (double)Brand.UniversityShield.Height), height)
    { }
}
