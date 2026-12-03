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
    private readonly string rollNumber;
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
    private Pill answerTag = null!;
    private Pill reviewTag = null!;
    private StatusText lblStatus = null!;

    private Panel questionHeader = null!;
    private Label lblHint = null!;

    private OptionCard optionA = null!;
    private OptionCard optionB = null!;
    private OptionCard optionC = null!;
    private OptionCard optionD = null!;

    private ThemedButton btnPrevious = null!;
    private ThemedButton btnNext = null!;
    private ThemedButton btnSubmit = null!;
    private ThemedButton btnReview = null!;

    private System.Windows.Forms.Timer examTimer = null!;

    // Animates only the visual swap between questions; the question itself changes instantly.
    private ContentTransition questionTransition = null!;

    /// <summary>Raised once the window has finished fading in.</summary>
    public event EventHandler? EntranceCompleted;

    // Tracking states
    private readonly Dictionary<int, string> answers = new();
    private readonly HashSet<int> savedAnswers = new();       // Server-validated saved answers
    private readonly HashSet<int> visitedQuestions = new();   // Visited question IDs
    private readonly HashSet<int> expiredQuestions = new();   // Expired question IDs
    private readonly HashSet<int> lockedQuestions = new();    // Examination rule locked question IDs
    private int[] questionTimeRemaining = Array.Empty<int>(); // Seconds remaining per question
    private readonly Dictionary<int, string> confirmedAnswers = new(); // What the server actually has
    private readonly SemaphoreSlim saveGate = new(1, 1);      // Answer saves run one at a time, in click order
    private readonly HashSet<int> reviewQuestions = new();    // Marked for review (client-side reminder only)
    private readonly Dictionary<int, int> pendingSaves = new(); // Question ID -> saves in flight
    private bool submitted = false;

    private OptionCard[] Options => new[] { optionA, optionB, optionC, optionD };

    public ExamForm(ExamStartResponse start, string examTitle, string studentName)
    {
        InitializeComponent();
        Theme.ApplyWindowDefaults(this);

        sessionId = start.SessionId;
        endsAtUtc = start.EndsAtUtc;
        questions = start.Questions;
        // The attempt is identified on the server by session id + roll number (no token).
        rollNumber = start.RollNumber;
        this.examTitle = string.IsNullOrWhiteSpace(start.ExamTitle) ? examTitle : start.ExamTitle;
        this.studentName = string.IsNullOrWhiteSpace(start.StudentName) ? studentName : start.StudentName;
        clockOffset = start.ServerTimeUtc == default ? TimeSpan.Zero : start.ServerTimeUtc - DateTime.UtcNow;

        if (questions.Count == 0)
            throw new ArgumentException("The exam contains no questions.", nameof(start));

        // Full-screen examination settings
        Text = $"{Brand.AppName} - Secure Examination";
        WindowState = FormWindowState.Maximized;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;

        ControlBox = false;
        MaximizeBox = false;
        MinimizeBox = false;

        KeyPreview = true;
        ShowInTaskbar = true;
        DoubleBuffered = true;
        WindowFader.FadeInOnShow(this, 240, () => EntranceCompleted?.Invoke(this, EventArgs.Empty));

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
                SetStatus($"Exam resumed. {savedAnswers.Count} saved answer(s) restored.", Theme.Primary);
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

        // Co-branding: app logo (UORMSSN), hairline, university crest.
        var marks = UiFactory.Row();
        marks.Anchor = AnchorStyles.Left;
        marks.Margin = new Padding(0, 0, Theme.S(16), 0);
        marks.Controls.Add(new LogoMark(44) { Margin = new Padding(0) });
        marks.Controls.Add(new Panel { BackColor = Theme.Border, Width = 1, Height = Theme.S(36), Margin = new Padding(Theme.S(12), Theme.S(4), Theme.S(12), 0) });
        var universityMark = new UniversityMark(44) { Margin = new Padding(0) };
        var universityTip = new ToolTip();
        universityTip.SetToolTip(universityMark, Brand.UniversityName);
        universityMark.Disposed += (_, _) => universityTip.Dispose();
        marks.Controls.Add(universityMark);
        layout.Controls.Add(marks, 0, 0);

        // Titles shrink with an ellipsis instead of wrapping when the timers need the space.
        var titles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0), BackColor = Theme.Surface };
        titles.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        titles.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        lblTitle = new Label { Text = examTitle, Font = Theme.H2, ForeColor = Theme.Text, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.BottomLeft, UseMnemonic = false, Margin = new Padding(0) };
        var subtitle = new Label { Text = $"{Brand.UniversityName}  ·  {studentName}  ·  {questions.Count} questions  ·  Answers save automatically", Font = Theme.Small, ForeColor = Theme.TextMuted, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.TopLeft, UseMnemonic = false, Margin = new Padding(0) };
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
        body = new SmoothPanel { Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(0), Padding = Theme.S(28, 18, 28, 18), BackColor = Theme.Background };

        // The card is laid out by hand in LayoutQuestionCard(): nested auto-size panels re-measured
        // every row on each question change (up to ~150 ms when the height changed).
        questionCard = new CardPanel
        {
            Dock = DockStyle.Top,
            Padding = Theme.S(32, 26, 32, 18)
        };

        // Question number on the left; answer status and review marker on the right.
        questionHeader = new Panel { BackColor = Color.Transparent, Height = Theme.S(28) };
        lblQuestionNumber = new Label
        {
            Text = "QUESTION 1", Font = Theme.Caption, ForeColor = Theme.Primary, BackColor = Color.Transparent,
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoSize = false
        };
        var tags = UiFactory.Row();
        tags.Dock = DockStyle.Right;
        tags.Padding = new Padding(0, Theme.S(1), 0, 0);
        reviewTag = CreateTag(Icons.Flag);
        reviewTag.Text = "Marked for review";
        reviewTag.SetColors(Theme.WarningSoft, Theme.Warning);
        reviewTag.Size = reviewTag.GetPreferredSize(Size.Empty);
        reviewTag.Visible = false;
        answerTag = CreateTag("");
        tags.Controls.Add(reviewTag);
        tags.Controls.Add(answerTag);
        questionHeader.Controls.Add(lblQuestionNumber);
        questionHeader.Controls.Add(tags);

        // Question text (wraps; the card grows with long questions)
        lblQuestion = new Label { Font = Theme.QuestionText, ForeColor = Theme.Text, BackColor = Color.Transparent, AutoSize = false, UseMnemonic = false };
        lblHint = new Label { Text = "Select one answer. Your choice is saved immediately.", Font = Theme.Small, ForeColor = Theme.TextMuted, BackColor = Color.Transparent, AutoSize = false, UseMnemonic = false };

        // Answer options: same parent, so they behave as one radio group.
        optionA = CreateOption("A");
        optionB = CreateOption("B");
        optionC = CreateOption("C");
        optionD = CreateOption("D");

        questionCard.Controls.Add(questionHeader);
        questionCard.Controls.Add(lblQuestion);
        questionCard.Controls.Add(lblHint);
        foreach (var option in Options)
        {
            questionCard.Controls.Add(option);
            option.CheckedChanged += Option_CheckedChanged;
        }
        body.Controls.Add(questionCard);

        // Question changes animate snapshots of the card on an overlay; the real controls are
        // reused for every question (never rebuilt) and update before the animation starts.
        questionTransition = new ContentTransition(body);
        questionTransition.ClickThrough += (_, control) =>
        {
            if (control is OptionCard option) SelectOption(option);
        };
        body.Resize += (_, _) => AdjustLayout();
        body.ClientSizeChanged += (_, _) => AdjustLayout(); // vertical scrollbar appearing/disappearing
        return body;
    }

    private static Pill CreateTag(string glyph)
    {
        var tag = new Pill { PillHeight = 26, Font = Theme.SmallStrong, Glyph = glyph, Margin = new Padding(Theme.S(6), 0, 0, 0) };
        tag.Height = Theme.S(26);
        return tag;
    }

    private Control BuildFooter()
    {
        var footer = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(0), Padding = Theme.S(28, 0, 28, 0) };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, BackColor = Theme.Surface, Margin = new Padding(0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Navigation & Submission Buttons
        btnPrevious = CreateButton("Previous", ButtonVariant.Secondary, Icons.Back);
        btnNext = CreateButton("Next", ButtonVariant.Primary, Icons.Forward);
        btnReview = CreateButton("Mark for review", ButtonVariant.Ghost, Icons.Flag);
        btnReview.Margin = new Padding(Theme.S(8), 0, 0, 0);
        btnSubmit = CreateButton("Submit exam", ButtonVariant.Success, Icons.Send);

        btnPrevious.Click += (s, e) => PreviousQuestion();
        btnNext.Click += (s, e) => NextQuestion();
        btnReview.Click += (s, e) => ToggleReview();
        btnSubmit.Click += async (s, e) => await SubmitExam(askConfirmation: true);

        // Status message: fades in on every change
        lblStatus = new StatusText
        {
            Font = Theme.Body,
            Dock = DockStyle.Fill,
            Margin = Theme.S(16, 0, 16, 0)
        };

        layout.Controls.Add(btnPrevious, 0, 0);
        layout.Controls.Add(btnNext, 1, 0);
        layout.Controls.Add(btnReview, 2, 0);
        layout.Controls.Add(lblStatus, 3, 0);
        layout.Controls.Add(btnSubmit, 4, 0);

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
        LayoutQuestionCard(innerWidth);
    }

    /// <summary>Positions the card's contents directly from measured text heights: one cheap pass.</summary>
    private void LayoutQuestionCard(int width)
    {
        const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
        int x = questionCard.Padding.Left;
        int y = questionCard.Padding.Top;

        questionHeader.SetBounds(x, y, width, Theme.S(28));
        y += questionHeader.Height + Theme.S(10);

        int textHeight = TextRenderer.MeasureText(string.IsNullOrEmpty(lblQuestion.Text) ? " " : lblQuestion.Text, lblQuestion.Font, new Size(width, int.MaxValue), wrap).Height;
        lblQuestion.SetBounds(x, y, width, textHeight + Theme.S(2));
        y += lblQuestion.Height + Theme.S(6);

        int hintHeight = TextRenderer.MeasureText(lblHint.Text, lblHint.Font, new Size(width, int.MaxValue), wrap).Height;
        lblHint.SetBounds(x, y, width, hintHeight + Theme.S(2));
        y += lblHint.Height + Theme.S(18);

        foreach (var option in Options)
        {
            option.SetBounds(x, y, width, option.GetHeightForWidth(width));
            y += option.Height + option.Margin.Bottom;
        }

        int height = y - Theme.S(Theme.Space3) + questionCard.Padding.Bottom;
        if (questionCard.Height != height) questionCard.Height = height;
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

        // A newly loaded question shows its saved answer straight away; only clicks animate.
        foreach (var option in Options)
            option.CompleteAnimation();

        loadingQuestion = false;

        UpdateQuestionTags();
        body.AutoScrollPosition = Point.Empty;

        btnPrevious.Enabled = currentQuestionIndex > 0;
        btnNext.Enabled = currentQuestionIndex < questions.Count - 1;

        // Synchronize all question status colors dynamically
        UpdateAllQuestionStatuses();

        // Update Question Timer display
        UpdateQuestionTimerDisplay();

        if (isExpired)
        {
            SetStatus("Time expired for this question. It cannot be answered or modified.", Theme.Danger);
        }
        else if (isLocked)
        {
            SetStatus("This question is locked according to examination rules.", Theme.TextMuted);
        }
        else if (savedAnswers.Contains(question.QuestionId))
        {
            SetStatus("Answer saved successfully.", Theme.Success);
        }
        else
        {
            lblStatus.Clear();
        }
    }

    private enum NavigationKind { Step, Jump }

    /// <summary>
    /// Moves to another question. All questions and answers are already in memory, so the new
    /// question is rendered immediately (no API call, no database work); the transition only
    /// animates snapshots of the old and new card. Rapid clicks continue from the frame on screen.
    /// </summary>
    private void NavigateTo(int index, NavigationKind kind)
    {
        if (index < 0 || index >= questions.Count || index == currentQuestionIndex)
            return;

        int direction = index > currentQuestionIndex ? 1 : -1;
        // Next/Previous: a clear horizontal slide. Jumps from the navigator: a shorter, subtler slide.
        int distance = kind == NavigationKind.Step ? 56 : 24;
        double duration = kind == NavigationKind.Step ? 260 : 220;

        questionTransition.Run(() =>
        {
            currentQuestionIndex = index;
            RenderQuestion();
        }, questionCard, direction, TransitionAxis.Horizontal, distance, duration);
    }

    private void UpdateQuestionTags()
    {
        var qId = questions[currentQuestionIndex].QuestionId;
        bool marked = reviewQuestions.Contains(qId);

        if (expiredQuestions.Contains(qId))
        {
            answerTag.Text = "Time expired";
            answerTag.SetColors(Theme.DangerSoft, Theme.Danger);
        }
        else if (lockedQuestions.Contains(qId))
        {
            answerTag.Text = "Locked";
            answerTag.SetColors(Theme.Border, Theme.TextMuted);
        }
        else if (pendingSaves.ContainsKey(qId))
        {
            answerTag.Text = "Saving…";
            answerTag.SetColors(Theme.PrimarySoft, Theme.Primary);
        }
        else if (savedAnswers.Contains(qId))
        {
            answerTag.Text = "Answered";
            answerTag.SetColors(Theme.SuccessSoft, Theme.Success);
        }
        else
        {
            answerTag.Text = "Not answered";
            answerTag.SetColors(Theme.SurfaceAlt, Theme.TextMuted);
        }
        answerTag.Size = answerTag.GetPreferredSize(Size.Empty);

        reviewTag.Visible = marked;
        btnReview.Text = marked ? "Unmark review" : "Mark for review";
        btnReview.Enabled = !submitting && !submitted && !expiredQuestions.Contains(qId) && !lockedQuestions.Contains(qId);
    }

    private void ToggleReview()
    {
        if (submitting || submitted) return;
        var qId = questions[currentQuestionIndex].QuestionId;
        bool marked = !reviewQuestions.Remove(qId);
        if (marked) reviewQuestions.Add(qId);
        progressTracker.SetMarkedForReview(currentQuestionIndex, marked);
        UpdateQuestionTags();
        SetStatus(marked ? $"Question {currentQuestionIndex + 1} marked for review." : $"Review mark removed from Question {currentQuestionIndex + 1}.",
            marked ? Theme.Warning : Theme.TextMuted);
    }

    private void SetStatus(string text, Color color) => lblStatus.Set(text, color);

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
        pendingSaves[questionId] = pendingSaves.GetValueOrDefault(questionId) + 1;

        SetStatus("Saving answer…", Theme.Primary);
        UpdateQuestionTags();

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
                    rollNumber = rollNumber,
                    questionId = questionId,
                    selectedOption = selectedOption
                });

            // Mark confirmed saved on server
            confirmedAnswers[questionId] = selectedOption;
            savedAnswers.Add(questionId);

            // Dynamically update progress tracker with scale pulse & green color animation
            progressTracker.MarkAnswered(questionIndex);
            progressTracker.UpdateCounts(savedAnswers.Count, currentQuestionIndex);

            if (questionIndex == currentQuestionIndex)
            {
                SetStatus("Answer saved successfully.", Theme.Success);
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

            SetStatus($"Answer for Question {questionIndex + 1} could not be saved.", Theme.Danger);
            saveError = ex.Message;
            if (ex is ApiException api && IsTerminal(api)) terminalError = api;
        }
        finally
        {
            saveGate.Release();
            if (pendingSaves.TryGetValue(questionId, out int pending) && pending > 1)
                pendingSaves[questionId] = pending - 1;
            else
                pendingSaves.Remove(questionId);
            if (!IsDisposed && questionIndex == currentQuestionIndex)
                UpdateQuestionTags();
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
        ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict;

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
            SetStatus($"Question {index + 1} has expired or is locked. Access is disallowed.", Theme.Danger);
            return;
        }

        NavigateTo(index, NavigationKind.Jump);
    }

    private void PreviousQuestion()
    {
        if (currentQuestionIndex > 0)
            NavigateTo(currentQuestionIndex - 1, NavigationKind.Step);
    }

    private void NextQuestion()
    {
        if (currentQuestionIndex < questions.Count - 1)
            NavigateTo(currentQuestionIndex + 1, NavigationKind.Step);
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
                case Keys.R:
                    if (btnReview.Enabled) ToggleReview();
                    return true;
                case Keys.Alt | Keys.F4:
                case Keys.Escape:
                    RefuseToLeave();
                    return true;
                case Keys.A: case Keys.D1: case Keys.NumPad1: SelectOption(optionA); return true;
                case Keys.B: case Keys.D2: case Keys.NumPad2: SelectOption(optionB); return true;
                case Keys.C: case Keys.D3: case Keys.NumPad3: SelectOption(optionC); return true;
                case Keys.D: case Keys.D4: case Keys.NumPad4: SelectOption(optionD); return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void SelectOption(OptionCard option)
    {
        if (option.Enabled && !option.Checked)
        {
            // Answering always wins over a running transition: show the real card at once.
            questionTransition.Finish();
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
            UpdateQuestionTags();

            SetStatus($"Time expired for Question {currentQuestionIndex + 1}.", Theme.Danger);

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
                NavigateTo(i, NavigationKind.Step);
                return;
            }
        }

        for (int i = 0; i < currentQuestionIndex; i++)
        {
            var qId = questions[i].QuestionId;
            if (!expiredQuestions.Contains(qId) && !lockedQuestions.Contains(qId))
            {
                NavigateTo(i, NavigationKind.Step);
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
        btnSubmit.Busy = true;
        btnNext.Enabled = false;
        btnPrevious.Enabled = false;
        btnReview.Enabled = false;

        SetStatus("Submitting examination…", Theme.Primary);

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
                    sessionId = sessionId,
                    rollNumber = rollNumber
                });

            if (result == null)
                throw new ApiException("No submission result received.");

            submitted = true;

            // Students do not see marks here; results are released by the department.
            using (var dialog = new ExamSubmittedDialog(examTitle, studentName, savedAnswers.Count, questions.Count, timeUp))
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

            btnSubmit.Busy = false;
            btnSubmit.Enabled = true;
            btnSubmit.Text = "Retry submit";
            UpdateQuestionTags();
            btnNext.Enabled = currentQuestionIndex < questions.Count - 1;
            btnPrevious.Enabled = currentQuestionIndex > 0;

            SetStatus("Submission failed. Your saved answers are kept on the server. Press Retry submit.", Theme.Danger);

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
            // The exam window cannot be closed while the exam is in progress (Alt+F4, taskbar
            // "Close window", Application.Exit, ...). The only way out is Submit exam, or the
            // timer running out, which submits automatically.
            e.Cancel = true;
            RefuseToLeave();
            return;
        }

        examTimer?.Stop();

        base.OnFormClosing(e);
    }

    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_CLOSE = 0xF060;
    private const int SC_MINIMIZE = 0xF020;

    /// <summary>The window manager's close/minimize commands (taskbar menu, Win+Down, ...) are ignored during the exam.</summary>
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_SYSCOMMAND && !submitted)
        {
            int command = (int)m.WParam & 0xFFF0;
            if (command == SC_CLOSE || command == SC_MINIMIZE)
            {
                RefuseToLeave();
                return;
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // Win+M / "Show desktop" can still minimize; bring the exam straight back.
        if (!submitted && WindowState == FormWindowState.Minimized && IsHandleCreated)
            BeginInvoke(() => { if (!submitted) { WindowState = FormWindowState.Maximized; Activate(); } });
    }

    private void RefuseToLeave()
    {
        System.Media.SystemSounds.Beep.Play();
        SetStatus(submitting
            ? "Submitting your examination… please wait."
            : "The examination cannot be closed. Press Submit exam when you have finished.", Theme.Danger);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        questionTransition?.Dispose();
        examTimer?.Stop();
        // saveGate is deliberately not disposed: a save still finishing in the background releases it.
        examTimer?.Dispose();
        base.OnFormClosed(e);
    }
}

/// <summary>
/// Shown after a successful submission. Deliberately shows no score, percentage or pass/fail:
/// only that the exam was submitted and how many questions were answered.
/// </summary>
public class ExamSubmittedDialog : Form
{
    public ExamSubmittedDialog(string examTitle, string studentName, int answered, int total, bool timeUp)
    {
        Theme.ApplyWindowDefaults(this);
        Text = timeUp ? "Time is up - Exam submitted" : "Exam submitted";
        WindowFader.FadeInOnShow(this, 200);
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

        stack.AddRow(new Label
        {
            Text = Icons.Accept,
            Font = Icons.Large,
            ForeColor = Theme.Success,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, Theme.S(8))
        }, stretch: false);
        stack.AddRow(UiFactory.Label(timeUp ? "Time is up — your exam has been submitted" : "Your exam has been submitted", Theme.H2, Theme.Text));
        stack.AddRow(UiFactory.Paragraph($"{studentName}  ·  {examTitle}", Theme.Small, Theme.TextMuted, width)).Margin = new Padding(0, 0, 0, Theme.S(18));

        var receipt = new StatusBanner();
        stack.AddRow(receipt);
        receipt.Show($"{answered} of {total} questions answered and saved. Your answers can no longer be changed.", BannerKind.Success);

        stack.AddRow(UiFactory.Paragraph("Results will be announced by your department.", Theme.Body, Theme.TextSecondary, width))
            .Margin = new Padding(0, Theme.S(4), 0, Theme.S(18));

        var finish = new ThemedButton("Finish") { Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        finish.Size = new Size(Theme.S(120), Theme.S(40));
        finish.Click += (_, _) => Close();
        stack.AddRow(finish, stretch: false).Anchor = AnchorStyles.Right;
        AcceptButton = finish;

        card.Controls.Add(stack);
        card.Location = new Point(Padding.Left, Padding.Top); // AutoSize forms only pad docked children
        Controls.Add(card);
    }
}
