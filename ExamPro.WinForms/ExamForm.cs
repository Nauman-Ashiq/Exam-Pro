using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ExamPro.WinForms;

partial class ExamForm : Form
{
    private readonly int sessionId;
    private readonly DateTime endsAtUtc;
    private readonly List<ExamQuestionItem> questions;

    private int currentQuestionIndex = 0;
    private bool loadingQuestion = false;
    private bool submitting = false;

    // UI controls
    private Label lblTitle = null!;
    private Label lblTimer = null!;
    private Label lblQuestionTimer = null!;

    private Panel pnlTrackerCard = null!;
    private McqProgressTracker progressTracker = null!;

    private Label lblQuestionNumber = null!;
    private Label lblQuestion = null!;
    private Label lblStatus = null!;

    private GroupBox optionsGroup = null!;

    private RadioButton optionA = null!;
    private RadioButton optionB = null!;
    private RadioButton optionC = null!;
    private RadioButton optionD = null!;

    private Button btnPrevious = null!;
    private Button btnNext = null!;
    private Button btnSubmit = null!;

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

    public ExamForm(
        int sessionId,
        DateTime endsAtUtc,
        List<ExamQuestionItem> questions)
    {
        InitializeComponent();

        this.sessionId = sessionId;
        this.endsAtUtc = endsAtUtc;
        this.questions = questions;

        if (questions.Count == 0)
            throw new ArgumentException("The exam contains no questions.", nameof(questions));

        // Full-screen examination settings
        Text = "ExamPro - Secure Examination";
        WindowState = FormWindowState.Maximized;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;

        BackColor = Color.White;
        TopMost = true;

        ControlBox = false;
        MaximizeBox = false;
        MinimizeBox = false;

        KeyPreview = true;
        ShowInTaskbar = true;

        // Initialize per-question timer budgets
        // e.g. Total exam time divided by question count (e.g. 90s for a 30m / 20q exam), minimum 30s
        int totalSeconds = Math.Max(60, (int)(endsAtUtc - DateTime.UtcNow).TotalSeconds);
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
        Shown += (s, e) => AdjustLayout();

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

    private void ExamForm_Load(object? sender, EventArgs e)
    {
        // Handled by constructor
    }

    private void BuildInterface()
    {
        // 1. Header: Application Title
        lblTitle = new Label
        {
            Text = "EXAM PRO",
            Font = new Font("Segoe UI", 20, FontStyle.Bold),
            ForeColor = Color.FromArgb(35, 75, 140),
            AutoSize = true
        };

        // 2. Header: Question Countdown Timer
        lblQuestionTimer = new Label
        {
            Text = "Question: 01:30",
            Font = new Font("Segoe UI", 13, FontStyle.Bold),
            ForeColor = Color.FromArgb(35, 75, 140),
            AutoSize = true
        };

        // 3. Header: Overall Exam Timer
        lblTimer = new Label
        {
            Text = "Time: 30:00",
            Font = new Font("Segoe UI", 16, FontStyle.Bold),
            ForeColor = Color.FromArgb(220, 38, 38),
            AutoSize = true
        };

        // 4. Progress Tracker Container Card
        pnlTrackerCard = new Panel
        {
            BackColor = Color.FromArgb(250, 252, 255)
        };

        pnlTrackerCard.Paint += (s, pe) =>
        {
            var g = pe.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Color.FromArgb(222, 230, 240), 1.2f);
            using var path = CreateRoundedRectangle(pnlTrackerCard.ClientRectangle, 10);
            g.DrawPath(pen, path);
        };

        progressTracker = new McqProgressTracker
        {
            Dock = DockStyle.Fill
        };
        progressTracker.SetQuestionCount(questions.Count);
        progressTracker.QuestionClicked += ProgressTracker_QuestionClicked;
        progressTracker.PreferredHeightChanged += (s, e) => AdjustLayout();

        pnlTrackerCard.Controls.Add(progressTracker);

        // 5. Question Number Header
        lblQuestionNumber = new Label
        {
            Text = "Question 1",
            Font = new Font("Segoe UI", 13, FontStyle.Bold),
            ForeColor = Color.FromArgb(35, 75, 140),
            AutoSize = true
        };

        // 6. Question Text
        lblQuestion = new Label
        {
            Text = "",
            Font = new Font("Segoe UI", 15, FontStyle.Bold),
            AutoSize = false,
            AutoEllipsis = true, // only if a question is longer than the space we can give it
            Height = 80
        };

        // 7. Answer Options Group
        optionsGroup = new GroupBox
        {
            Text = "Select Your Answer",
            Font = new Font("Segoe UI", 11, FontStyle.Bold),
            ForeColor = Color.FromArgb(50, 60, 75)
        };

        optionA = CreateOption(35, 40);
        optionB = CreateOption(35, 80);
        optionC = CreateOption(35, 120);
        optionD = CreateOption(35, 160);

        optionsGroup.Controls.Add(optionA);
        optionsGroup.Controls.Add(optionB);
        optionsGroup.Controls.Add(optionC);
        optionsGroup.Controls.Add(optionD);

        optionA.CheckedChanged += Option_CheckedChanged;
        optionB.CheckedChanged += Option_CheckedChanged;
        optionC.CheckedChanged += Option_CheckedChanged;
        optionD.CheckedChanged += Option_CheckedChanged;

        // 8. Navigation & Submission Buttons
        btnPrevious = CreateButton("PREVIOUS");
        btnNext = CreateButton("NEXT");
        btnSubmit = CreateButton("SUBMIT EXAM");
        btnSubmit.BackColor = Color.FromArgb(34, 140, 70); // Green accent for submit

        btnPrevious.Click += (s, e) => PreviousQuestion();
        btnNext.Click += (s, e) => NextQuestion();
        btnSubmit.Click += async (s, e) => await SubmitExam(askConfirmation: true);

        // 9. Status Message Label
        lblStatus = new Label
        {
            Text = "",
            Font = new Font("Segoe UI", 10),
            ForeColor = Color.FromArgb(34, 160, 80),
            AutoSize = true
        };

        // Add controls to form
        Controls.Add(lblTitle);
        Controls.Add(lblQuestionTimer);
        Controls.Add(lblTimer);
        Controls.Add(pnlTrackerCard);
        Controls.Add(lblQuestionNumber);
        Controls.Add(lblQuestion);
        Controls.Add(optionsGroup);
        Controls.Add(btnPrevious);
        Controls.Add(btnNext);
        Controls.Add(btnSubmit);
        Controls.Add(lblStatus);
    }

    private RadioButton CreateOption(int x, int y)
    {
        return new RadioButton
        {
            Text = "",
            Font = new Font("Segoe UI", 12),
            Location = new Point(x, y),
            Size = new Size(730, 30),
            AutoSize = false,
            // Long options wrap onto several lines; keep the radio circle on the first line.
            CheckAlign = ContentAlignment.TopLeft,
            TextAlign = ContentAlignment.TopLeft,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Cursor = Cursors.Hand
        };
    }

    // Height needed to show the text word-wrapped within the given width.
    private static int MeasureWrappedHeight(string text, Font font, int width)
    {
        return TextRenderer.MeasureText(
            string.IsNullOrEmpty(text) ? " " : text,
            font,
            new Size(Math.Max(1, width), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
    }

    private Button CreateButton(string text)
    {
        Button button = new Button
        {
            Text = text,
            Font = new Font("Segoe UI", 10, FontStyle.Bold),
            Size = new Size(150, 45),
            BackColor = Color.FromArgb(35, 75, 140),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand
        };

        button.FlatAppearance.BorderSize = 0;
        return button;
    }

    // Responsive layout adjustment
    private void AdjustLayout()
    {
        if (lblTimer == null || optionsGroup == null || pnlTrackerCard == null || progressTracker == null)
            return;

        int width = ClientSize.Width;
        int height = ClientSize.Height;
        int margin = 36;

        // 1. Header: Title
        lblTitle.Location = new Point(margin, 18);

        // 2. Header: Timers at top-right
        lblTimer.Location = new Point(
            Math.Max(margin, width - lblTimer.Width - margin),
            18
        );

        lblQuestionTimer.Location = new Point(
            Math.Max(margin, lblTimer.Left - lblQuestionTimer.Width - 28),
            20
        );

        // 3. Progress Tracker Card (responsive height)
        int trackerTop = 64;
        int trackerHeight = progressTracker.GetPreferredHeight();

        pnlTrackerCard.Location = new Point(margin, trackerTop);
        pnlTrackerCard.Size = new Size(
            Math.Max(300, width - (margin * 2)),
            trackerHeight
        );

        // 4. Question number
        int questionNumY = pnlTrackerCard.Bottom + 14;
        lblQuestionNumber.Location = new Point(margin, questionNumY);

        // 5. Question text: grows with long questions, capped so the options stay visible
        int questionTextY = lblQuestionNumber.Bottom + 6;
        int questionWidth = Math.Max(200, width - (margin * 2));
        int questionHeight = Math.Clamp(
            MeasureWrappedHeight(lblQuestion.Text, lblQuestion.Font, questionWidth),
            40,
            Math.Max(72, height / 4));

        lblQuestion.Location = new Point(margin, questionTextY);
        lblQuestion.Size = new Size(questionWidth, questionHeight);

        // 6. Answer options area
        int optionsTop = lblQuestion.Bottom + 10;
        int bottomSpace = 100;
        int optionsHeight = height - optionsTop - bottomSpace;

        if (optionsHeight < 180)
            optionsHeight = 180;

        optionsGroup.Location = new Point(margin, optionsTop);
        optionsGroup.Size = new Size(
            Math.Max(300, width - (margin * 2)),
            optionsHeight
        );

        // Stack the options, each tall enough for its wrapped text
        int optionWidth = optionsGroup.ClientSize.Width - 60;
        int optionY = 40;
        foreach (var option in new[] { optionA, optionB, optionC, optionD })
        {
            // ~24px of the width is taken by the radio circle
            int optionHeight = Math.Max(30, MeasureWrappedHeight(option.Text, option.Font, optionWidth - 24) + 6);
            option.SetBounds(35, optionY, optionWidth, optionHeight);
            optionY += optionHeight + 10;
        }

        // 7. Buttons at the bottom
        int buttonY = height - 80;

        btnPrevious.Location = new Point(margin, buttonY);
        btnNext.Location = new Point(margin + 165, buttonY);
        btnSubmit.Location = new Point(width - 190, buttonY);

        // 8. Status message
        lblStatus.Location = new Point(margin, height - 28);
    }

    private void RenderQuestion()
    {
        if (questions.Count == 0)
            return;

        loadingQuestion = true;

        var question = questions[currentQuestionIndex];
        visitedQuestions.Add(question.QuestionId);

        lblQuestionNumber.Text =
            $"Question {currentQuestionIndex + 1} of {questions.Count}";

        lblQuestion.Text = question.Text;

        optionA.Text = "A. " + question.OptionA;
        optionB.Text = "B. " + question.OptionB;
        optionC.Text = "C. " + question.OptionC;
        optionD.Text = "D. " + question.OptionD;

        // Re-measure: the new question/options may need more or less height
        AdjustLayout();

        optionA.Checked = false;
        optionB.Checked = false;
        optionC.Checked = false;
        optionD.Checked = false;

        bool isExpired = expiredQuestions.Contains(question.QuestionId);
        bool isLocked = lockedQuestions.Contains(question.QuestionId);

        // Do not allow answering or editing expired / locked questions
        optionA.Enabled = !isExpired && !isLocked;
        optionB.Enabled = !isExpired && !isLocked;
        optionC.Enabled = !isExpired && !isLocked;
        optionD.Enabled = !isExpired && !isLocked;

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
            lblStatus.ForeColor = Color.Red;
            lblStatus.Text = "Time expired for this question. It cannot be answered or modified.";
        }
        else if (isLocked)
        {
            lblStatus.ForeColor = Color.FromArgb(120, 120, 120);
            lblStatus.Text = "This question is locked according to examination rules.";
        }
        else if (savedAnswers.Contains(question.QuestionId))
        {
            lblStatus.ForeColor = Color.FromArgb(34, 160, 80);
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
            else if (!visitedQuestions.Contains(qId))
            {
                status = QuestionBoxStatus.NotVisited; // Gray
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
        if (loadingQuestion || submitting)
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

        lblStatus.ForeColor = Color.FromArgb(35, 75, 140);
        lblStatus.Text = "Saving answer...";

        string? saveError = null;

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
                });

            // Mark confirmed saved on server
            confirmedAnswers[questionId] = selectedOption;
            savedAnswers.Add(questionId);

            // Dynamically update progress tracker with scale pulse & green color animation
            progressTracker.MarkAnswered(questionIndex);
            progressTracker.UpdateCounts(savedAnswers.Count, currentQuestionIndex);

            if (questionIndex == currentQuestionIndex)
            {
                lblStatus.ForeColor = Color.FromArgb(34, 160, 80);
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

            lblStatus.ForeColor = Color.Red;
            lblStatus.Text = $"Answer for Question {questionIndex + 1} could not be saved.";
            saveError = ex.Message;
        }
        finally
        {
            saveGate.Release();
        }

        // Shown after releasing the gate so a waiting save or submit is not blocked by the dialog.
        if (saveError != null)
        {
            MessageBox.Show(
                this,
                saveError,
                "Save Answer Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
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
            lblStatus.ForeColor = Color.Red;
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

    private void ExamTimer_Tick(object? sender, EventArgs e)
    {
        UpdateTimer();
        UpdateQuestionTimer();
    }

    private void UpdateTimer()
    {
        TimeSpan remaining = endsAtUtc - DateTime.UtcNow;

        if (remaining.TotalSeconds <= 0)
        {
            examTimer.Stop();
            lblTimer.Text = "Time: 00:00";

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
            $"Time: {totalMinutes:00}:{remaining.Seconds:00}";

        AdjustLayout();
    }

    private void UpdateQuestionTimer()
    {
        if (questions.Count == 0 || submitting)
            return;

        var currentQ = questions[currentQuestionIndex];

        // If question is already saved, timer is completed
        if (savedAnswers.Contains(currentQ.QuestionId))
        {
            lblQuestionTimer.Text = "Question: Answered";
            lblQuestionTimer.ForeColor = Color.FromArgb(34, 160, 80);
            return;
        }

        // If question already expired
        if (expiredQuestions.Contains(currentQ.QuestionId))
        {
            lblQuestionTimer.Text = "Question: Expired";
            lblQuestionTimer.ForeColor = Color.FromArgb(220, 38, 38);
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
            optionA.Enabled = false;
            optionB.Enabled = false;
            optionC.Enabled = false;
            optionD.Enabled = false;

            lblStatus.ForeColor = Color.Red;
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
            lblQuestionTimer.Text = "Question: Answered";
            lblQuestionTimer.ForeColor = Color.FromArgb(34, 160, 80);
        }
        else if (expiredQuestions.Contains(currentQ.QuestionId))
        {
            lblQuestionTimer.Text = "Question: Expired";
            lblQuestionTimer.ForeColor = Color.FromArgb(220, 38, 38);
        }
        else
        {
            int remainingSec = questionTimeRemaining[currentQuestionIndex];
            int mins = remainingSec / 60;
            int secs = remainingSec % 60;
            lblQuestionTimer.Text = $"Question: {mins:00}:{secs:00}";
            lblQuestionTimer.ForeColor = remainingSec <= 15 ? Color.FromArgb(220, 38, 38) : Color.FromArgb(35, 75, 140);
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
            var confirm = MessageBox.Show(
                this,
                "Are you sure you want to submit your examination?",
                "Confirm Submission",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes)
                return;
        }

        submitting = true;
        examTimer.Stop();

        btnSubmit.Enabled = false;
        btnNext.Enabled = false;
        btnPrevious.Enabled = false;

        lblStatus.ForeColor = Color.FromArgb(35, 75, 140);
        lblStatus.Text = "Submitting examination...";

        bool timeUp = DateTime.UtcNow >= endsAtUtc;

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
                });

            if (result == null)
                throw new Exception("No submission result received.");

            submitted = true;

            MessageBox.Show(
                this,
                $"Examination Submitted Successfully!\n\n" +
                $"Total Questions: {result.TotalQuestions}\n" +
                $"Correct Answers: {result.CorrectAnswers}\n" +
                $"Score: {result.Score}",
                timeUp ? "Time Expired - Result" : "Exam Result",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            Close();
        }
        catch (Exception ex)
        {
            submitting = false;

            btnSubmit.Enabled = true;
            btnSubmit.Text = "RETRY SUBMIT";
            btnNext.Enabled = currentQuestionIndex < questions.Count - 1;
            btnPrevious.Enabled = currentQuestionIndex > 0;

            lblStatus.ForeColor = Color.Red;
            lblStatus.Text = "Submission failed. Your saved answers are kept on the server. Press RETRY SUBMIT.";

            MessageBox.Show(
                this,
                ex.Message,
                "Submission Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);

            // Restart the clock only after the dialog is closed, and only if time remains.
            // Once time is up, every tick would retry the submit and open another error dialog.
            if (DateTime.UtcNow < endsAtUtc)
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

            var confirm = MessageBox.Show(
                this,
                "Your examination is still in progress.\n\nSubmit your answers and exit?",
                "ExamPro Security",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (confirm == DialogResult.Yes)
                _ = SubmitExam(askConfirmation: false);

            return;
        }

        examTimer?.Stop();

        base.OnFormClosing(e);
    }

    private static GraphicsPath CreateRoundedRectangle(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        int diameter = radius * 2;
        var arc = new Rectangle(rect.Location, new Size(diameter, diameter));

        path.AddArc(arc, 180, 90);
        arc.X = rect.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = rect.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = rect.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }
}
