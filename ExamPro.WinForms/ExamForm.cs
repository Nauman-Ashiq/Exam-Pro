using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms;

public partial class ExamForm : Form
{
    private readonly int sessionId;
    private readonly DateTime endsAtUtc;
    private readonly List<ExamQuestionItem> questions;
    private readonly string accessToken;
    private readonly string examTitle;
    private readonly string studentName;

    // Server clock minus this PC's clock, so a wrong lab PC clock cannot change the exam time.
    private readonly TimeSpan clockOffset;

    private int currentQuestionIndex = 0;
    private bool loadingQuestion = false;
    private bool submitting = false;

    // UI controls
    private Label lblTitle = null!;
    private Pill lblTimer = null!;
    private Pill lblQuestionTimer = null!;

    private TableLayoutPanel root = null!;
    private CardPanel pnlTrackerCard = null!;
    private McqProgressTracker progressTracker = null!;

    private Panel body = null!;
    private CardPanel questionCard = null!;
    private Label lblQuestionNumber = null!;
    private Label lblQuestion = null!;
    private Label lblStatus = null!;

    private TableLayoutPanel optionsGroup = null!;

    private OptionCard optionA = null!;
    private OptionCard optionB = null!;
    private OptionCard optionC = null!;
    private OptionCard optionD = null!;

    private ThemedButton btnPrevious = null!;
    private ThemedButton btnNext = null!;
    private ThemedButton btnSubmit = null!;

    private System.Windows.Forms.Timer examTimer = null!;

    // Tracking states
    private readonly Dictionary<int, string> answers = new();
    private readonly HashSet<int> savedAnswers = new();       // Server-validated saved answers
    private readonly HashSet<int> visitedQuestions = new();   // Visited question IDs
    private readonly HashSet<int> expiredQuestions = new();   // Expired question IDs
    private readonly HashSet<int> lockedQuestions = new();    // Examination rule locked question IDs
    private int[] questionTimeRemaining = Array.Empty<int>(); // Seconds remaining per question
    private readonly Dictionary<int, string> confirmedAnswers = new(); // What the server actually has
    private readonly SemaphoreSlim saveGate = new(1, 1);      // Answer saves run one at a time, in click order
    private bool submitted = false;

    private OptionCard[] Options => new[] { optionA, optionB, optionC, optionD };

    public ExamForm(ExamStartResponse start, string examTitle, string studentName)
    {
        InitializeComponent();
        Theme.ApplyWindowDefaults(this);

        sessionId = start.SessionId;
        endsAtUtc = start.EndsAtUtc;
        questions = start.Questions;
        accessToken = start.AccessToken;
        this.examTitle = string.IsNullOrWhiteSpace(start.ExamTitle) ? examTitle : start.ExamTitle;
        this.studentName = string.IsNullOrWhiteSpace(start.StudentName) ? studentName : start.StudentName;
        clockOffset = start.ServerTimeUtc == default ? TimeSpan.Zero : start.ServerTimeUtc - DateTime.UtcNow;

        if (questions.Count == 0)
            throw new ArgumentException("The exam contains no questions.", nameof(start));

        // Full-screen examination settings
        Text = "ExamPro - Secure Examination";
        WindowState = FormWindowState.Maximized;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;

        ControlBox = false;
        MaximizeBox = false;
        MinimizeBox = false;

        KeyPreview = true;
        ShowInTaskbar = true;

        // Resumed attempt: restore what the server already holds.
        foreach (var saved in start.SavedAnswers ?? new List<SavedAnswerItem>())
        {
            answers[saved.QuestionId] = saved.SelectedOption;
            confirmedAnswers[saved.QuestionId] = saved.SelectedOption;
            savedAnswers.Add(saved.QuestionId);
            visitedQuestions.Add(saved.QuestionId);
        }

        // Initialize per-question timer budgets
        // e.g. Total exam time divided by question count (e.g. 90s for a 30m / 20q exam), minimum 30s
        int totalSeconds = Math.Max(60, (int)(endsAtUtc - ServerNow).TotalSeconds);
        int secondsPerQ = Math.Max(30, totalSeconds / Math.Max(1, questions.Count));
        questionTimeRemaining = new int[questions.Count];
        for (int i = 0; i < questions.Count; i++)
        {
            questionTimeRemaining[i] = secondsPerQ;
        }

        // Build interface
        BuildInterface();

        // Adjust layout when the screen size changes
        Resize += (s, e) => AdjustLayout();
        Shown += (s, e) =>
        {
            AdjustLayout();
            if (start.Resumed)
            {
                lblStatus.ForeColor = Theme.Primary;
                lblStatus.Text = $"Exam resumed. {savedAnswers.Count} saved answer(s) restored.";
            }
        };

        // Start on the first question that is not answered yet (matters for resumed attempts).
        int firstOpen = questions.FindIndex(q => !savedAnswers.Contains(q.QuestionId));
        currentQuestionIndex = firstOpen < 0 ? 0 : firstOpen;

        RenderQuestion();

        // Initialize examination timer
        examTimer = new System.Windows.Forms.Timer
        {
            Interval = 1000
        };

        examTimer.Tick += ExamTimer_Tick;
        examTimer.Start();

        UpdateTimer();
        UpdateQuestionTimerDisplay();
    }

    private DateTime ServerNow => DateTime.UtcNow + clockOffset;

    private void ExamForm_Load(object? sender, EventArgs e)
    {
        // Handled by constructor
    }

    private void BuildInterface()
    {
        SuspendLayout();

        root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = new Padding(0),
            BackColor = Theme.Background
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(76)));   // header
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(170)));  // progress tracker (resized in AdjustLayout)
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));            // question
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(80)));   // footer

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildTracker(), 0, 1);
        root.Controls.Add(BuildQuestionArea(), 0, 2);
        root.Controls.Add(BuildFooter(), 0, 3);

        Controls.Add(root);
        ResumeLayout(true);
    }

    private Control BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(0), Padding = Theme.S(28, 0, 28, 0) };
        header.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Theme.Surface, Margin = new Padding(0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var logo = new LogoMark(38) { Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, Theme.S(14), 0) };
        layout.Controls.Add(logo, 0, 0);

        // Titles shrink with an ellipsis instead of wrapping when the timers need the space.
        var titles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0), BackColor = Theme.Surface };
        titles.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        titles.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        lblTitle = new Label { Text = examTitle, Font = Theme.H2, ForeColor = Theme.Text, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.BottomLeft, UseMnemonic = false, Margin = new Padding(0) };
        var subtitle = new Label { Text = $"{studentName}  ·  {questions.Count} questions  ·  Answers save automatically", Font = Theme.Small, ForeColor = Theme.TextMuted, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.TopLeft, UseMnemonic = false, Margin = new Padding(0) };
        titles.Controls.Add(lblTitle, 0, 0);
        titles.Controls.Add(subtitle, 0, 1);
        layout.Controls.Add(titles, 1, 0);

        var timers = UiFactory.Row();
        timers.Anchor = AnchorStyles.Right;
        // 1. Question Countdown Timer
        lblQuestionTimer = new Pill { Text = "Question 01:30", Glyph = Icons.Clock, Font = Theme.BodyStrong };
        // 2. Overall Exam Timer
        lblTimer = new Pill { Text = "Time left 30:00", Glyph = Icons.Clock };
        lblTimer.Size = lblTimer.GetPreferredSize(Size.Empty);
        lblQuestionTimer.Size = lblQuestionTimer.GetPreferredSize(Size.Empty);
        timers.Controls.Add(lblQuestionTimer);
        timers.Controls.Add(lblTimer);
        layout.Controls.Add(timers, 2, 0);

        header.Controls.Add(layout);
        return header;
    }

    private Control BuildTracker()
    {
        var host = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = Theme.S(28, 18, 28, 0), BackColor = Theme.Background };

        // Progress Tracker Container Card
        pnlTrackerCard = new CardPanel { Dock = DockStyle.Fill, Padding = Theme.S(8, 4, 8, 4) };

        progressTracker = new McqProgressTracker
        {
            Dock = DockStyle.Fill
        };
        progressTracker.SetQuestionCount(questions.Count);
        progressTracker.QuestionClicked += ProgressTracker_QuestionClicked;
        progressTracker.PreferredHeightChanged += (s, e) => AdjustLayout();

        pnlTrackerCard.Controls.Add(progressTracker);
        host.Controls.Add(pnlTrackerCard);
        return host;
    }

    private Control BuildQuestionArea()
    {
        body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(0), Padding = Theme.S(28, 18, 28, 18), BackColor = Theme.Background };

        questionCard = new CardPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = Theme.S(32, 26, 32, 18)
        };

        var stack = UiFactory.Stack();
        stack.Dock = DockStyle.Top;

        // Question Number Header
        lblQuestionNumber = stack.AddRow(UiFactory.Label("QUESTION 1", Theme.Caption, Theme.Primary));
        lblQuestionNumber.Margin = new Padding(0, 0, 0, Theme.S(8));

        // Question Text (wraps; the card grows with long questions)
        lblQuestion = stack.AddRow(UiFactory.Label("", Theme.QuestionText, Theme.Text));
        lblQuestion.Margin = new Padding(0, 0, 0, Theme.S(6));

        var hint = stack.AddRow(UiFactory.Label("Select one answer. Your choice is saved immediately.", Theme.Small, Theme.TextMuted));
        hint.Margin = new Padding(0, 0, 0, Theme.S(18));

        // Answer Options
        optionsGroup = UiFactory.Stack();
        optionA = CreateOption("A");
        optionB = CreateOption("B");
        optionC = CreateOption("C");
        optionD = CreateOption("D");

        foreach (var option in Options)
        {
            optionsGroup.AddRow(option);
            option.CheckedChanged += Option_CheckedChanged;
        }

        stack.AddRow(optionsGroup);
        questionCard.Controls.Add(stack);
        body.Controls.Add(questionCard);
        body.Resize += (_, _) => AdjustLayout();
        return body;
    }

    private Control BuildFooter()
    {
        var footer = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(0), Padding = Theme.S(28, 0, 28, 0) };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Theme.Surface, Margin = new Padding(0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Navigation & Submission Buttons
        btnPrevious = CreateButton("Previous", ButtonVariant.Secondary, Icons.Back);
        btnNext = CreateButton("Next", ButtonVariant.Primary, Icons.Forward);
        btnSubmit = CreateButton("Submit exam", ButtonVariant.Success, Icons.Send);

        btnPrevious.Click += (s, e) => PreviousQuestion();
        btnNext.Click += (s, e) => NextQuestion();
        btnSubmit.Click += async (s, e) => await SubmitExam(askConfirmation: true);

        // Status Message Label
        lblStatus = new Label
        {
            Text = "",
            Font = Theme.Body,
            ForeColor = Theme.Success,
            AutoSize = false,
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = Theme.S(16, 0, 16, 0),
            UseMnemonic = false
        };

        layout.Controls.Add(btnPrevious, 0, 0);
        layout.Controls.Add(btnNext, 1, 0);
        layout.Controls.Add(lblStatus, 2, 0);
        layout.Controls.Add(btnSubmit, 3, 0);

        footer.Controls.Add(layout);
        return footer;
    }

    private static OptionCard CreateOption(string letter) => new(letter);

    private static ThemedButton CreateButton(string text, ButtonVariant variant, string glyph)
    {
        var button = new ThemedButton(text, variant) { IconGlyph = glyph, Anchor = AnchorStyles.Left };
        button.Size = new Size(Math.Max(Theme.S(132), button.GetPreferredSize(Size.Empty).Width), Theme.S(42));
        button.MinimumSize = button.Size;
        return button;
    }

    // Responsive layout: tracker height follows its layout mode, the question column is
    // capped for readable line length, and option cards grow with their wrapped text.
    private void AdjustLayout()
    {
        if (root == null || progressTracker == null || body == null || questionCard == null)
            return;

        int trackerRow = progressTracker.GetPreferredHeight() + Theme.S(18 + 10);
        if ((int)root.RowStyles[1].Height != trackerRow)
        {
            root.RowStyles[1].Height = trackerRow;
            // This can run in the middle of a layout pass, where the change is not picked up; re-layout afterwards.
            if (IsHandleCreated) BeginInvoke(() => root.PerformLayout());
        }

        int maxContent = Theme.S(1100);
        int available = body.ClientSize.Width;
        int side = Math.Max(Theme.S(28), (available - maxContent) / 2);
        if (body.Padding.Left != side)
            body.Padding = new Padding(side, Theme.S(18), side, Theme.S(18));

        int innerWidth = Math.Max(Theme.S(240), body.ClientSize.Width - side * 2 - questionCard.Padding.Horizontal);
        lblQuestion.MaximumSize = new Size(innerWidth, 0);

        foreach (var option in Options)
        {
            int height = option.GetHeightForWidth(innerWidth);
            if (option.Height != height) option.Height = height;
            if (option.Width != innerWidth) option.Width = innerWidth;
        }
    }

    private void RenderQuestion()
    {
        if (questions.Count == 0)
            return;

        loadingQuestion = true;

        var question = questions[currentQuestionIndex];
        visitedQuestions.Add(question.QuestionId);

        lblQuestionNumber.Text =
            $"QUESTION {currentQuestionIndex + 1} OF {questions.Count}";

        lblQuestion.Text = question.Text;

        optionA.Text = question.OptionA;
        optionB.Text = question.OptionB;
        optionC.Text = question.OptionC;
        optionD.Text = question.OptionD;

        // Re-measure: the new question/options may need more or less height
        AdjustLayout();
        body.AutoScrollPosition = Point.Empty;

        optionA.Checked = false;
        optionB.Checked = false;
        optionC.Checked = false;
        optionD.Checked = false;

        bool isExpired = expiredQuestions.Contains(question.QuestionId);
        bool isLocked = lockedQuestions.Contains(question.QuestionId);

        // Do not allow answering or editing expired / locked questions
        foreach (var option in Options)
            option.Enabled = !isExpired && !isLocked;

        if (answers.TryGetValue(question.QuestionId, out string? selected))
        {
            switch (selected)
            {
                case "A": optionA.Checked = true; break;
                case "B": optionB.Checked = true; break;
                case "C": optionC.Checked = true; break;
                case "D": optionD.Checked = true; break;
            }
        }

        loadingQuestion = false;

        btnPrevious.Enabled = currentQuestionIndex > 0;
        btnNext.Enabled = currentQuestionIndex < questions.Count - 1;

        // Synchronize all question status colors dynamically
        UpdateAllQuestionStatuses();

        // Update Question Timer display
        UpdateQuestionTimerDisplay();

        if (isExpired)
        {
            lblStatus.ForeColor = Theme.Danger;
            lblStatus.Text = "Time expired for this question. It cannot be answered or modified.";
        }
        else if (isLocked)
        {
            lblStatus.ForeColor = Theme.TextMuted;
            lblStatus.Text = "This question is locked according to examination rules.";
        }
        else if (savedAnswers.Contains(question.QuestionId))
        {
            lblStatus.ForeColor = Theme.Success;
            lblStatus.Text = "Answer saved successfully.";
        }
        else
        {
            lblStatus.Text = "";
        }
    }

    private void UpdateAllQuestionStatuses()
    {
        for (int i = 0; i < questions.Count; i++)
        {
            var qId = questions[i].QuestionId;
            QuestionBoxStatus status;

            if (expiredQuestions.Contains(qId))
            {
                status = QuestionBoxStatus.TimeExpired; // Red
            }
            else if (lockedQuestions.Contains(qId))
            {
                status = QuestionBoxStatus.Locked; // Muted / Locked
            }
            else if (savedAnswers.Contains(qId))
            {
                status = QuestionBoxStatus.Answered; // Green
            }
            else if (i == currentQuestionIndex)
            {
                status = QuestionBoxStatus.Current; // Blue
            }
            else
            {
                status = QuestionBoxStatus.NotVisited; // Gray
            }

            progressTracker.SetStatus(i, status);
        }

        progressTracker.SetCurrentIndex(currentQuestionIndex);
        progressTracker.UpdateCounts(savedAnswers.Count, currentQuestionIndex);
    }

    private async void Option_CheckedChanged(object? sender, EventArgs e)
    {
        if (loadingQuestion || submitting || submitted)
            return;

        if (sender is not RadioButton radio || !radio.Checked)
            return;

        // Capture the question now: the student may move to another question while the save is in flight.
        int questionIndex = currentQuestionIndex;
        int questionId = questions[questionIndex].QuestionId;

        // Guard against modifications on expired or locked questions
        if (expiredQuestions.Contains(questionId) || lockedQuestions.Contains(questionId))
            return;

        string selectedOption =
            radio == optionA ? "A" :
            radio == optionB ? "B" :
            radio == optionC ? "C" : "D";

        answers[questionId] = selectedOption;

        lblStatus.ForeColor = Theme.Primary;
        lblStatus.Text = "Saving answer…";

        string? saveError = null;
        ApiException? terminalError = null;

        // One save at a time, in click order, so the server always ends up with the latest choice.
        await saveGate.WaitAsync();
        try
        {
            // A newer click on this question is queued behind this one; let that one save instead.
            if (!answers.TryGetValue(questionId, out string? latest) || latest != selectedOption)
                return;

            await ApiClient.PostNoResult(
                "api/sessions/answer",
                new
                {
                    sessionId = sessionId,
                    questionId = questionId,
                    selectedOption = selectedOption
                },
                accessToken);

            // Mark confirmed saved on server
            confirmedAnswers[questionId] = selectedOption;
            savedAnswers.Add(questionId);

            // Dynamically update progress tracker with scale pulse & green color animation
            progressTracker.MarkAnswered(questionIndex);
            progressTracker.UpdateCounts(savedAnswers.Count, currentQuestionIndex);

            if (questionIndex == currentQuestionIndex)
            {
                lblStatus.ForeColor = Theme.Success;
                lblStatus.Text = "Answer saved successfully.";
                UpdateQuestionTimerDisplay();
            }
        }
        catch (Exception ex)
        {
            // Go back to what the server actually has, so the screen never disagrees
            // with what will be graded.
            if (confirmedAnswers.TryGetValue(questionId, out string? serverOption))
                answers[questionId] = serverOption;
            else
                answers.Remove(questionId);

            if (questionIndex == currentQuestionIndex)
                RenderQuestion();

            lblStatus.ForeColor = Theme.Danger;
            lblStatus.Text = $"Answer for Question {questionIndex + 1} could not be saved.";
            saveError = ex.Message;
            if (ex is ApiException api && IsTerminal(api)) terminalError = api;
        }
        finally
        {
            saveGate.Release();
        }

        if (terminalError != null)
        {
            EndBecauseSessionClosed(terminalError);
            return;
        }

        // Shown after releasing the gate so a waiting save or submit is not blocked by the dialog.
        if (saveError != null)
        {
            Dialogs.Error(this, saveError, "Save Answer Error");
        }
    }

    // The server no longer accepts this attempt (submitted elsewhere, voided, or reopened on another PC).
    private static bool IsTerminal(ApiException ex) =>
        ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Conflict;

    private void EndBecauseSessionClosed(ApiException ex)
    {
        if (submitted) return;
        submitted = true;
        examTimer.Stop();
        Dialogs.Warning(this,
            ex.Message + "\n\nThis exam window will now close. Please contact your invigilator if you think this is a mistake.",
            "Exam session closed");
        Close();
    }

    private void ProgressTracker_QuestionClicked(object? sender, int index)
    {
        if (index < 0 || index >= questions.Count)
            return;

        var targetQ = questions[index];

        // Requirement: "Do not allow clicking on locked or expired questions."
        if (expiredQuestions.Contains(targetQ.QuestionId) || lockedQuestions.Contains(targetQ.QuestionId))
        {
            System.Media.SystemSounds.Beep.Play();
            lblStatus.ForeColor = Theme.Danger;
            lblStatus.Text = $"Question {index + 1} has expired or is locked. Access is disallowed.";
            return;
        }

        currentQuestionIndex = index;
        RenderQuestion();
    }

    private void PreviousQuestion()
    {
        if (currentQuestionIndex > 0)
        {
            currentQuestionIndex--;
            RenderQuestion();
        }
    }

    private void NextQuestion()
    {
        if (currentQuestionIndex < questions.Count - 1)
        {
            currentQuestionIndex++;
            RenderQuestion();
        }
    }

    // Keyboard: Left/Right (or PageUp/PageDown) move between questions, A-D or 1-4 pick an answer.
    // Up/Down are swallowed so arrow keys can never silently change a selected answer.
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!submitting && !submitted)
        {
            switch (keyData)
            {
                case Keys.Left:
                case Keys.PageUp:
                    PreviousQuestion();
                    return true;
                case Keys.Right:
                case Keys.PageDown:
                    NextQuestion();
                    return true;
                case Keys.Up:
                case Keys.Down:
                    return true;
                case Keys.A: case Keys.D1: case Keys.NumPad1: SelectOption(optionA); return true;
                case Keys.B: case Keys.D2: case Keys.NumPad2: SelectOption(optionB); return true;
                case Keys.C: case Keys.D3: case Keys.NumPad3: SelectOption(optionC); return true;
                case Keys.D: case Keys.D4: case Keys.NumPad4: SelectOption(optionD); return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static void SelectOption(OptionCard option)
    {
        if (option.Enabled && !option.Checked)
        {
            option.Focus();
            option.Checked = true;
        }
    }

    private void ExamTimer_Tick(object? sender, EventArgs e)
    {
        UpdateTimer();
        UpdateQuestionTimer();
    }

    private void UpdateTimer()
    {
        TimeSpan remaining = endsAtUtc - ServerNow;

        if (remaining.TotalSeconds <= 0)
        {
            examTimer.Stop();
            lblTimer.Text = "Time left 00:00";
            lblTimer.SetColors(Theme.Danger, Color.White);

            // Mark all unanswered questions as expired (Red)
            for (int i = 0; i < questions.Count; i++)
            {
                var qId = questions[i].QuestionId;
                if (!savedAnswers.Contains(qId))
                {
                    expiredQuestions.Add(qId);
                    progressTracker.SetStatus(i, QuestionBoxStatus.TimeExpired);
                }
            }
            progressTracker.UpdateCounts(savedAnswers.Count, currentQuestionIndex);

            _ = SubmitExam(askConfirmation: false);
            return;
        }

        int totalMinutes = (int)remaining.TotalMinutes;

        lblTimer.Text =
            $"Time left {totalMinutes:00}:{remaining.Seconds:00}";

        // Last five minutes: warning colours; last minute: red.
        if (remaining.TotalSeconds <= 60)
            lblTimer.SetColors(Theme.Danger, Color.White);
        else if (remaining.TotalMinutes <= 5)
            lblTimer.SetColors(Theme.WarningSoft, Theme.Warning);
        else
            lblTimer.SetColors(Theme.DangerSoft, Theme.Danger);
    }

    private void UpdateQuestionTimer()
    {
        if (questions.Count == 0 || submitting || submitted)
            return;

        var currentQ = questions[currentQuestionIndex];

        // If question is already saved, timer is completed
        if (savedAnswers.Contains(currentQ.QuestionId))
        {
            UpdateQuestionTimerDisplay();
            return;
        }

        // If question already expired
        if (expiredQuestions.Contains(currentQ.QuestionId))
        {
            UpdateQuestionTimerDisplay();
            return;
        }

        // Active countdown for current unanswered question
        if (questionTimeRemaining[currentQuestionIndex] > 0)
        {
            questionTimeRemaining[currentQuestionIndex]--;
        }

        UpdateQuestionTimerDisplay();

        // Check if question timer expired
        if (questionTimeRemaining[currentQuestionIndex] <= 0)
        {
            // Requirement: "If the student leaves a question unanswered and its timer expires, mark that question red."
            expiredQuestions.Add(currentQ.QuestionId);
            progressTracker.SetStatus(currentQuestionIndex, QuestionBoxStatus.TimeExpired);
            progressTracker.UpdateCounts(savedAnswers.Count, currentQuestionIndex);

            // Disable options
            foreach (var option in Options)
                option.Enabled = false;

            lblStatus.ForeColor = Theme.Danger;
            lblStatus.Text = $"Time expired for Question {currentQuestionIndex + 1}.";

            UpdateQuestionTimerDisplay();

            // Advance to the next accessible question automatically
            AdvanceToNextAccessibleQuestion();
        }
    }

    private void UpdateQuestionTimerDisplay()
    {
        if (questions.Count == 0) return;

        var currentQ = questions[currentQuestionIndex];

        if (savedAnswers.Contains(currentQ.QuestionId))
        {
            lblQuestionTimer.Text = "Question answered";
            lblQuestionTimer.SetColors(Theme.SuccessSoft, Theme.Success);
        }
        else if (expiredQuestions.Contains(currentQ.QuestionId))
        {
            lblQuestionTimer.Text = "Question expired";
            lblQuestionTimer.SetColors(Theme.DangerSoft, Theme.Danger);
        }
        else
        {
            int remainingSec = questionTimeRemaining[currentQuestionIndex];
            int mins = remainingSec / 60;
            int secs = remainingSec % 60;
            lblQuestionTimer.Text = $"Question {mins:00}:{secs:00}";
            if (remainingSec <= 15)
                lblQuestionTimer.SetColors(Theme.DangerSoft, Theme.Danger);
            else
                lblQuestionTimer.SetColors(Theme.PrimarySoft, Theme.Primary);
        }
    }

    private void AdvanceToNextAccessibleQuestion()
    {
        for (int i = currentQuestionIndex + 1; i < questions.Count; i++)
        {
            var qId = questions[i].QuestionId;
            if (!expiredQuestions.Contains(qId) && !lockedQuestions.Contains(qId))
            {
                currentQuestionIndex = i;
                RenderQuestion();
                return;
            }
        }

        for (int i = 0; i < currentQuestionIndex; i++)
        {
            var qId = questions[i].QuestionId;
            if (!expiredQuestions.Contains(qId) && !lockedQuestions.Contains(qId))
            {
                currentQuestionIndex = i;
                RenderQuestion();
                return;
            }
        }
    }

    private async Task SubmitExam(bool askConfirmation)
    {
        if (submitting || submitted)
            return;

        if (askConfirmation)
        {
            int unanswered = questions.Count - savedAnswers.Count;
            string message = unanswered > 0
                ? $"You have {unanswered} unanswered question(s).\n\nAre you sure you want to submit your examination? You cannot change your answers afterwards."
                : "Are you sure you want to submit your examination? You cannot change your answers afterwards.";

            if (!Dialogs.Confirm(this, message, "Confirm Submission"))
                return;
        }

        submitting = true;
        examTimer.Stop();

        btnSubmit.Enabled = false;
        btnNext.Enabled = false;
        btnPrevious.Enabled = false;

        lblStatus.ForeColor = Theme.Primary;
        lblStatus.Text = "Submitting examination…";

        bool timeUp = ServerNow >= endsAtUtc;

        try
        {
            // Let any answer saves still in flight reach the server before grading.
            await saveGate.WaitAsync();
            saveGate.Release();

            var result = await ApiClient.Post<ExamSubmitResponse>(
                "api/sessions/submit",
                new
                {
                    sessionId = sessionId
                },
                accessToken);

            if (result == null)
                throw new ApiException("No submission result received.");

            submitted = true;

            using (var dialog = new ExamResultDialog(result, examTitle, studentName, timeUp))
                dialog.ShowDialog(this);

            Close();
        }
        catch (ApiException ex) when (IsTerminal(ex))
        {
            submitting = false;
            EndBecauseSessionClosed(ex);
        }
        catch (Exception ex)
        {
            submitting = false;

            btnSubmit.Enabled = true;
            btnSubmit.Text = "Retry submit";
            btnNext.Enabled = currentQuestionIndex < questions.Count - 1;
            btnPrevious.Enabled = currentQuestionIndex > 0;

            lblStatus.ForeColor = Theme.Danger;
            lblStatus.Text = "Submission failed. Your saved answers are kept on the server. Press Retry submit.";

            Dialogs.Error(this, ex.Message, "Submission Error");

            // Restart the clock only after the dialog is closed, and only if time remains.
            // Once time is up, every tick would retry the submit and open another error dialog.
            if (ServerNow < endsAtUtc)
                examTimer.Start();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        bool systemClosing =
            e.CloseReason == CloseReason.WindowsShutDown ||
            e.CloseReason == CloseReason.TaskManagerClosing;

        if (!submitted && !systemClosing)
        {
            // Never close an unsubmitted exam: that left the session open and let the
            // student start a fresh attempt. Offer to submit instead.
            e.Cancel = true;

            if (submitting)
                return;

            if (Dialogs.Confirm(this,
                    "Your examination is still in progress.\n\nSubmit your answers and exit?",
                    "ExamPro Security", warning: true))
                _ = SubmitExam(askConfirmation: false);

            return;
        }

        examTimer?.Stop();

        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // saveGate is deliberately not disposed: a save still finishing in the background releases it.
        examTimer?.Dispose();
        base.OnFormClosed(e);
    }
}

/// <summary>Result summary shown after a successful submission.</summary>
public class ExamResultDialog : Form
{
    public ExamResultDialog(ExamSubmitResponse result, string examTitle, string studentName, bool timeUp)
    {
        Theme.ApplyWindowDefaults(this);
        Text = timeUp ? "Time Expired - Result" : "Exam Result";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = Theme.S(16, 16, 16, 16);

        int width = Theme.S(420);
        var card = new CardPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = Theme.S(32, 28, 32, 24), Margin = new Padding(0) };
        var stack = UiFactory.Stack(width);

        bool passed = result.Passed;
        var badge = new Label
        {
            Text = Icons.Accept,
            Font = Icons.Large,
            ForeColor = Theme.Success,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, Theme.S(8))
        };
        stack.AddRow(badge, stretch: false);
        stack.AddRow(UiFactory.Label(timeUp ? "Time is up — your exam was submitted" : "Examination submitted successfully", Theme.H2, Theme.Text));
        stack.AddRow(UiFactory.Paragraph($"{studentName}  ·  {examTitle}", Theme.Small, Theme.TextMuted, width)).Margin = new Padding(0, 0, 0, Theme.S(20));

        var scores = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Margin = new Padding(0, 0, 0, Theme.S(20)), BackColor = Color.Transparent };
        for (int i = 0; i < 3; i++) scores.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        scores.Controls.Add(Metric("Correct", $"{result.CorrectAnswers} / {result.TotalQuestions}"), 0, 0);
        scores.Controls.Add(Metric("Score", result.MaxScore > 0 ? $"{result.Score:0.##} / {result.MaxScore:0.##}" : $"{result.Score:0.##}"), 1, 0);
        scores.Controls.Add(Metric("Percentage", $"{result.Percentage:0.#}%"), 2, 0);
        stack.AddRow(scores);

        if (!string.IsNullOrEmpty(result.Status))
        {
            var verdict = new StatusBanner();
            stack.AddRow(verdict);
            verdict.Show(passed ? "Result: PASS" : "Result: Not passed", passed ? BannerKind.Success : BannerKind.Warning);
        }

        var finish = new ThemedButton("Finish") { Anchor = AnchorStyles.Right, Margin = new Padding(0, Theme.S(4), 0, 0) };
        finish.Size = new Size(Theme.S(120), Theme.S(40));
        finish.Click += (_, _) => Close();
        stack.AddRow(finish, stretch: false).Anchor = AnchorStyles.Right;
        AcceptButton = finish;

        card.Controls.Add(stack);
        card.Location = new Point(Padding.Left, Padding.Top); // AutoSize forms only pad docked children
        Controls.Add(card);
    }

    private static Control Metric(string label, string value)
    {
        var stack = UiFactory.Stack();
        stack.Margin = new Padding(0, 0, Theme.S(12), 0);
        stack.AddRow(UiFactory.Label(label.ToUpperInvariant(), Theme.Caption, Theme.TextMuted));
        stack.AddRow(UiFactory.Label(value, Theme.H1, Theme.Text));
        return stack;
    }
}
