
using System;
using System.Collections.Generic;
using System.Drawing;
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
    private Label lblTimer = null!;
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

    private readonly Dictionary<int, string> answers = new();

    public ExamForm(
        int sessionId,
        DateTime endsAtUtc,
        List<ExamQuestionItem> questions)
    {
        InitializeComponent();

        this.sessionId = sessionId;
        this.endsAtUtc = endsAtUtc;
        this.questions = questions;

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
    }

    private void ExamForm_Load(object? sender, EventArgs e)
    {
        // Initialization is handled by the constructor.
    }

    private void BuildInterface()
    {
        // Title
        Label lblTitle = new Label
        {
            Text = "EXAM PRO",
            Font = new Font("Segoe UI", 22, FontStyle.Bold),
            ForeColor = Color.FromArgb(35, 75, 140),
            Location = new Point(40, 20),
            AutoSize = true
        };

        // Timer
        lblTimer = new Label
        {
            Text = "Time: 30:00",
            Font = new Font("Segoe UI", 18, FontStyle.Bold),
            ForeColor = Color.Red,
            AutoSize = true
        };

        // Question number
        lblQuestionNumber = new Label
        {
            Text = "Question 1",
            Font = new Font("Segoe UI", 14, FontStyle.Bold),
            ForeColor = Color.FromArgb(35, 75, 140),
            AutoSize = true
        };

        // Question text
        lblQuestion = new Label
        {
            Text = "",
            Font = new Font("Segoe UI", 16, FontStyle.Bold),
            AutoSize = false,
            Height = 100
        };

        // Answer options group
        optionsGroup = new GroupBox
        {
            Text = "Select Your Answer",
            Font = new Font("Segoe UI", 12, FontStyle.Bold)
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

        // Navigation buttons
        btnPrevious = CreateButton("PREVIOUS");
        btnNext = CreateButton("NEXT");
        btnSubmit = CreateButton("SUBMIT EXAM");

        btnPrevious.Click += (s, e) => PreviousQuestion();
        btnNext.Click += (s, e) => NextQuestion();
        btnSubmit.Click += async (s, e) => await SubmitExam(false);

        // Status message
        lblStatus = new Label
        {
            Text = "",
            Font = new Font("Segoe UI", 10),
            ForeColor = Color.Green,
            AutoSize = true
        };

        // Add controls to form
        Controls.Add(lblTitle);
        Controls.Add(lblTimer);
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
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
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

    // Responsive layout
    private void AdjustLayout()
    {
        if (lblTimer == null || optionsGroup == null)
            return;

        int width = ClientSize.Width;
        int height = ClientSize.Height;

        int margin = 40;

        // Timer: top-right
        lblTimer.Location = new Point(
            Math.Max(margin, width - lblTimer.Width - margin),
            25
        );

        // Question number
        lblQuestionNumber.Location = new Point(margin, 100);

        // Question text
        lblQuestion.Location = new Point(margin, 145);
        lblQuestion.Size = new Size(
            Math.Max(200, width - (margin * 2)),
            100
        );

        // Answer options area
        int optionsTop = 265;
        int bottomSpace = 130;

        int optionsHeight = height - optionsTop - bottomSpace;

        if (optionsHeight < 200)
            optionsHeight = 200;

        optionsGroup.Location = new Point(margin, optionsTop);
        optionsGroup.Size = new Size(
            Math.Max(300, width - (margin * 2)),
            optionsHeight
        );

        // Adjust answer option widths
        int optionWidth = optionsGroup.ClientSize.Width - 60;

        optionA.Size = new Size(optionWidth, 30);
        optionB.Size = new Size(optionWidth, 30);
        optionC.Size = new Size(optionWidth, 30);
        optionD.Size = new Size(optionWidth, 30);

        // Buttons at the bottom
        int buttonY = height - 95;

        btnPrevious.Location = new Point(margin, buttonY);
        btnNext.Location = new Point(margin + 165, buttonY);
        btnSubmit.Location = new Point(width - 190, buttonY);

        // Status message
        lblStatus.Location = new Point(margin, height - 35);
    }

    private void RenderQuestion()
    {
        if (questions.Count == 0)
        {
            MessageBox.Show("No questions were received.");
            Close();
            return;
        }

        loadingQuestion = true;

        var question = questions[currentQuestionIndex];

        lblQuestionNumber.Text =
            $"Question {currentQuestionIndex + 1} of {questions.Count}";

        lblQuestion.Text = question.Text;

        optionA.Text = "A. " + question.OptionA;
        optionB.Text = "B. " + question.OptionB;
        optionC.Text = "C. " + question.OptionC;
        optionD.Text = "D. " + question.OptionD;

        optionA.Checked = false;
        optionB.Checked = false;
        optionC.Checked = false;
        optionD.Checked = false;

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

        lblStatus.Text = "";
    }

    private async void Option_CheckedChanged(object? sender, EventArgs e)
    {
        if (loadingQuestion || submitting)
            return;

        if (sender is not RadioButton radio || !radio.Checked)
            return;

        string selectedOption =
            radio == optionA ? "A" :
            radio == optionB ? "B" :
            radio == optionC ? "C" : "D";

        var question = questions[currentQuestionIndex];

        answers[question.QuestionId] = selectedOption;

        try
        {
            lblStatus.ForeColor = Color.Blue;
            lblStatus.Text = "Saving answer...";

            await ApiClient.PostNoResult(
                "api/sessions/answer",
                new
                {
                    sessionId = sessionId,
                    questionId = question.QuestionId,
                    selectedOption = selectedOption
                });

            lblStatus.ForeColor = Color.Green;
            lblStatus.Text = "Answer saved successfully.";
        }
        catch (Exception ex)
        {
            lblStatus.ForeColor = Color.Red;
            lblStatus.Text = "Answer could not be saved.";

            MessageBox.Show(
                ex.Message,
                "Save Answer Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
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
    }

    private void UpdateTimer()
    {
        TimeSpan remaining = endsAtUtc - DateTime.UtcNow;

        if (remaining.TotalSeconds <= 0)
        {
            examTimer.Stop();
            lblTimer.Text = "Time: 00:00";
            _ = SubmitExam(true);
            return;
        }

        int totalMinutes = (int)remaining.TotalMinutes;

        lblTimer.Text =
            $"Time: {totalMinutes:00}:{remaining.Seconds:00}";

        // Reposition timer if its text width changes
        AdjustLayout();
    }

    private async Task SubmitExam(bool automatic)
    {
        if (submitting)
            return;

        if (!automatic)
        {
            var confirm = MessageBox.Show(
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

        try
        {
            var result = await ApiClient.Post<ExamSubmitResponse>(
                "api/sessions/submit",
                new
                {
                    sessionId = sessionId
                });

            if (result == null)
                throw new Exception("No submission result received.");

            MessageBox.Show(
                $"Examination Submitted Successfully!\n\n" +
                $"Total Questions: {result.TotalQuestions}\n" +
                $"Correct Answers: {result.CorrectAnswers}\n" +
                $"Score: {result.Score}",
                automatic ? "Time Expired - Result" : "Exam Result",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            Close();
        }
        catch (Exception ex)
        {
            submitting = false;
            examTimer.Start();

            btnSubmit.Enabled = true;
            btnNext.Enabled = true;
            btnPrevious.Enabled = true;

            MessageBox.Show(
                ex.Message,
                "Submission Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!submitting)
        {
            var confirm = MessageBox.Show(
                "Your examination is still in progress. Close this window?",
                "ExamPro Security",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (confirm != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        if (examTimer != null)
            examTimer.Stop();

        base.OnFormClosing(e);
    }
}
