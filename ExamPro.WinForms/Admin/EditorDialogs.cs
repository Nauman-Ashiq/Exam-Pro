using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms.Admin;

/// <summary>
/// Base for add/edit dialogs: header, a single column of labelled fields, an inline
/// error banner and Save/Cancel. The dialog stays open (keeping the input) when saving fails.
/// </summary>
public abstract class EditorDialog : Form
{
    protected readonly TableLayoutPanel Fields;
    protected readonly StatusBanner Banner;
    protected readonly ThemedButton SaveButton;
    protected readonly ThemedButton CancelButtonControl;
    protected readonly int FieldWidth;

    protected EditorDialog(string title, string subtitle, int width = 460)
    {
        Theme.ApplyWindowDefaults(this);
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Theme.Surface;
        FieldWidth = Theme.S(width);

        Padding = Theme.S(28, 24, 28, 20);
        var root = UiFactory.Stack(FieldWidth);
        root.Location = new Point(Padding.Left, Padding.Top);
        root.AddRow(UiFactory.Label(title, Theme.H2, Theme.Text));
        root.AddRow(UiFactory.Paragraph(subtitle, Theme.Small, Theme.TextMuted, FieldWidth)).Margin = new Padding(0, 0, 0, Theme.S(18));

        Fields = UiFactory.Stack(FieldWidth);
        root.AddRow(Fields);

        Banner = root.AddRow(new StatusBanner());

        var buttons = UiFactory.Row();
        buttons.Anchor = AnchorStyles.Right;
        buttons.Margin = new Padding(0, Theme.S(8), 0, 0);
        CancelButtonControl = new ThemedButton("Cancel", ButtonVariant.Secondary) { DialogResult = DialogResult.Cancel };
        SaveButton = new ThemedButton("Save");
        CancelButtonControl.Size = CancelButtonControl.GetPreferredSize(Size.Empty);
        SaveButton.Size = new Size(Math.Max(Theme.S(110), SaveButton.GetPreferredSize(Size.Empty).Width), Theme.S(Theme.ControlHeight));
        SaveButton.Margin = new Padding(0);
        buttons.Controls.Add(CancelButtonControl);
        buttons.Controls.Add(SaveButton);
        root.AddRow(buttons, stretch: false);

        Controls.Add(root);
        AcceptButton = SaveButton;
        CancelButton = CancelButtonControl;
        SaveButton.Click += (_, _) => AsyncUi.Run(this, SaveClickedAsync);
    }

    protected T AddField<T>(string label, T control, string? hint = null) where T : Control
    {
        Fields.AddRow(UiFactory.FieldLabel(label));
        Fields.AddRow(control);
        if (hint != null)
        {
            control.Margin = new Padding(0, 0, 0, Theme.S(2));
            Fields.AddRow(UiFactory.Paragraph(hint, Theme.Small, Theme.TextMuted, FieldWidth)).Margin = new Padding(0, 0, 0, Theme.S(12));
        }
        return control;
    }

    /// <summary>Two controls side by side (e.g. short numeric fields).</summary>
    protected void AddPair(string leftLabel, Control left, string rightLabel, Control right)
    {
        var grid = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, AutoSize = true, Margin = new Padding(0), BackColor = Color.Transparent };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var l1 = UiFactory.FieldLabel(leftLabel);
        var l2 = UiFactory.FieldLabel(rightLabel);
        l2.Margin = new Padding(Theme.S(8), 0, 0, Theme.S(4));
        left.Anchor = right.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        left.Margin = new Padding(0, 0, Theme.S(8), Theme.S(12));
        right.Margin = new Padding(Theme.S(8), 0, 0, Theme.S(12));
        grid.Controls.Add(l1, 0, 0);
        grid.Controls.Add(l2, 1, 0);
        grid.Controls.Add(left, 0, 1);
        grid.Controls.Add(right, 1, 1);
        Fields.AddRow(grid);
    }

    private async Task SaveClickedAsync()
    {
        Banner.Clear();
        var error = ValidateInput();
        if (error != null)
        {
            Banner.Show(error, BannerKind.Error);
            return;
        }

        using (new BusyScope(this, SaveButton, CancelButtonControl, Fields))
        {
            try
            {
                await SaveAsync();
            }
            catch (ApiException ex)
            {
                Banner.Show(ex.Message, BannerKind.Error);
                return;
            }
        }

        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>Client-side validation; return an error message or null.</summary>
    protected abstract string? ValidateInput();

    protected abstract Task SaveAsync();

    protected static string? Required(params (ThemedTextBox Box, string Name)[] fields)
    {
        foreach (var (box, name) in fields)
        {
            if (string.IsNullOrWhiteSpace(box.Text))
            {
                box.HasError = true;
                box.Focus();
                return $"{name} is required.";
            }
        }
        return null;
    }
}

public sealed class StudentEditorDialog : EditorDialog
{
    private readonly StudentRow? existing;
    private readonly ThemedTextBox name;
    private readonly ThemedTextBox roll;
    private readonly ThemedTextBox department;
    private readonly ThemedTextBox semester;
    private readonly ThemedTextBox email;

    public StudentEditorDialog(StudentRow? student)
        : base(student == null ? "Add student" : "Edit student",
               student == null ? "Students sign in to the exam portal with their roll number." : $"Update the details for {student.FullName}.")
    {
        existing = student;
        name = AddField("Full name *", new ThemedTextBox { MaxLength = 150, Text = student?.FullName ?? "" });
        roll = AddField("Roll number *", new ThemedTextBox { MaxLength = 50, Text = student?.RollNumber ?? "", PlaceholderText = "e.g. SE-001" },
            "Must be unique. Students type this exactly to sign in.");
        department = new ThemedTextBox { MaxLength = 100, Text = student?.Department ?? "" };
        semester = new ThemedTextBox { MaxLength = 20, Text = student?.Semester ?? "" };
        AddPair("Department", department, "Class / semester", semester);
        email = AddField("Email", new ThemedTextBox { MaxLength = 200, Text = student?.Email ?? "", PlaceholderText = "Optional, e.g. name@example.edu" },
            "Optional. Must be unique when given.");
    }

    protected override string? ValidateInput()
    {
        var error = Required((name, "Full name"), (roll, "Roll number"));
        if (error != null) return error;
        var mail = email.Text.Trim();
        if (mail.Length > 0 && (!mail.Contains('@') || mail.Contains(' ') || mail.StartsWith('@') || mail.EndsWith('@')))
        {
            email.HasError = true;
            return "Enter a valid email address, or leave it empty.";
        }
        return null;
    }

    protected override async Task SaveAsync()
    {
        var body = new
        {
            fullName = name.Text.Trim(),
            rollNumber = roll.Text.Trim(),
            department = department.Text.Trim(),
            semester = semester.Text.Trim(),
            email = email.Text.Trim()
        };

        if (existing == null) await ApiClient.Post<StudentRow>("api/students", body);
        else await ApiClient.Put<StudentRow>($"api/students/{existing.Id}", body);
    }
}

public sealed class QuestionEditorDialog : EditorDialog
{
    private readonly QuestionRow? existing;
    private readonly ThemedTextBox text;
    private readonly ThemedTextBox[] options;
    private readonly ThemedComboBox correct;
    private readonly ThemedTextBox subject;
    private readonly ThemedTextBox topic;
    private readonly ThemedComboBox difficulty;
    private readonly ThemedTextBox explanation;

    public QuestionEditorDialog(QuestionRow? question, IEnumerable<string> subjects)
        : base(question == null ? "Add question" : $"Edit question #{question.Id}",
               "Write the question and four answer options, then choose the correct one. Students never see the correct answer.", 620)
    {
        existing = question;
        text = AddField("Question *", new ThemedTextBox(multiline: true, lines: 3) { Text = question?.Text ?? "" });

        options = new ThemedTextBox[4];
        string[] values = { question?.OptionA ?? "", question?.OptionB ?? "", question?.OptionC ?? "", question?.OptionD ?? "" };
        string[] letters = { "A", "B", "C", "D" };
        for (int i = 0; i < 4; i++)
            options[i] = AddField($"Option {letters[i]} *", new ThemedTextBox { Text = values[i] });

        correct = new ThemedComboBox();
        correct.Items.AddRange(letters);
        correct.SelectedItem = question?.CorrectOption ?? "A";

        difficulty = new ThemedComboBox();
        difficulty.Items.AddRange(new object[] { "Basic", "Intermediate", "Advanced" });
        difficulty.SelectedItem = question?.Difficulty ?? "Basic";
        if (difficulty.SelectedIndex < 0) difficulty.SelectedIndex = 0;
        AddPair("Correct option *", correct, "Difficulty", difficulty);

        // Free text with suggestions from the subjects already in the bank.
        subject = new ThemedTextBox { MaxLength = 100, Text = question?.Subject ?? "" };
        subject.TextBox.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        subject.TextBox.AutoCompleteSource = AutoCompleteSource.CustomSource;
        subject.TextBox.AutoCompleteCustomSource.AddRange(subjects.ToArray());
        topic = new ThemedTextBox { MaxLength = 100, Text = question?.Topic ?? "" };
        AddPair("Subject", subject, "Category", topic);
        explanation = AddField("Explanation", new ThemedTextBox(multiline: true, lines: 2) { Text = question?.Explanation ?? "" },
            "Optional. Why the answer is correct. Administrators only; never shown to students.");
    }

    protected override string? ValidateInput()
    {
        var error = Required((text, "Question text"), (options[0], "Option A"), (options[1], "Option B"), (options[2], "Option C"), (options[3], "Option D"));
        if (error != null) return error;

        var distinct = options.Select(o => o.Text.Trim()).Distinct(StringComparer.Ordinal).Count();
        return distinct < 4 ? "The four options must all be different." : null;
    }

    protected override async Task SaveAsync()
    {
        var body = new
        {
            text = text.Text.Trim(),
            optionA = options[0].Text.Trim(),
            optionB = options[1].Text.Trim(),
            optionC = options[2].Text.Trim(),
            optionD = options[3].Text.Trim(),
            correctOption = correct.SelectedItem?.ToString() ?? "A",
            subject = subject.Text.Trim(),
            topic = topic.Text.Trim(),
            difficulty = difficulty.SelectedItem?.ToString() ?? "Basic",
            explanation = explanation.Text.Trim()
        };

        if (existing == null) await ApiClient.PostNoResult("api/questions", body);
        else await ApiClient.Put<object>($"api/questions/{existing.Id}", body);
    }
}

public sealed class ExamEditorDialog : EditorDialog
{
    private const string AllSubjects = "(All subjects)";
    private const string OtherSet = "Other (choose subject and difficulty below)";
    private readonly ExamRow? existing;
    private readonly ThemedTextBox title;
    private readonly ThemedComboBox questionSet;
    private readonly Label setDescription;
    private readonly ThemedComboBox subject;
    private readonly ThemedNumeric questionCount;
    private readonly ThemedNumeric duration;
    private readonly ThemedNumeric marks;
    private readonly ThemedNumeric passing;
    private readonly ThemedComboBox examDifficulty;
    private readonly CheckBox opensCheck;
    private readonly DateTimePicker opens;
    private readonly CheckBox closesCheck;
    private readonly DateTimePicker closes;

    public ExamEditorDialog(ExamRow? exam, IEnumerable<string> subjects)
        : base(exam == null ? "New exam" : "Edit exam",
               exam?.Attempts > 0
                   ? $"{exam.Attempts} attempt(s) already exist. Changes apply to students who start after you save."
                   : "Questions are drawn at random for every student from the active question bank.")
    {
        existing = exam;
        title = AddField("Title *", new ThemedTextBox { MaxLength = 200, Text = exam?.Title ?? "" });

        // Question set: the three C++ parts, or Other for any subject/difficulty combination.
        questionSet = AddField("Question set *", new ThemedComboBox());
        foreach (var set in QuestionSets.All) questionSet.Items.Add(set.Name);
        questionSet.Items.Add(OtherSet);
        setDescription = UiFactory.Paragraph("", Theme.Small, Theme.TextMuted, FieldWidth);
        setDescription.Margin = new Padding(0, 0, 0, Theme.S(12));
        Fields.AddRow(setDescription);

        subject = AddField("Question subject", new ThemedComboBox(),
            "Choose a subject to draw questions only from it, or use all subjects.");
        subject.Items.Add(AllSubjects);
        foreach (var s in subjects) subject.Items.Add(s);
        if (!string.IsNullOrEmpty(exam?.Subject) && !subject.Items.Contains(exam.Subject)) subject.Items.Add(exam.Subject);
        subject.SelectedItem = string.IsNullOrEmpty(exam?.Subject) ? AllSubjects : exam.Subject;

        questionCount = new ThemedNumeric(1, 500, exam?.QuestionCount ?? 20);
        duration = new ThemedNumeric(1, 600, exam?.DurationMinutes ?? 30);
        AddPair("Number of questions *", questionCount, "Duration (minutes) *", duration);

        marks = new ThemedNumeric(0.5m, 100, exam?.MarksPerQuestion ?? 1, decimals: 2);
        passing = new ThemedNumeric(0, 100, exam?.PassingPercentage ?? 50, decimals: 0);
        AddPair("Marks per question *", marks, "Pass mark (%)", passing);

        examDifficulty = AddField("Question difficulty", new ThemedComboBox(),
            "Draw only questions of one difficulty, or any difficulty.");
        examDifficulty.Items.AddRange(new object[] { "Any difficulty", "Basic", "Intermediate", "Advanced" });
        examDifficulty.SelectedItem = string.IsNullOrEmpty(exam?.Difficulty) ? "Any difficulty" : exam.Difficulty;
        if (examDifficulty.SelectedIndex < 0) examDifficulty.SelectedIndex = 0;

        // New exams start on C++ (Fundamentals); existing exams show the set they match, or Other.
        var current = exam == null ? QuestionSets.All[0] : QuestionSets.Match(exam.Subject, exam.Difficulty);
        questionSet.SelectedItem = current?.Name ?? OtherSet;
        questionSet.SelectedIndexChanged += (_, _) => ApplyQuestionSet(updateTitle: true);
        ApplyQuestionSet(updateTitle: exam == null);

        (opensCheck, opens) = Schedule("Opens at", exam?.AvailableFromUtc);
        (closesCheck, closes) = Schedule("Closes at", exam?.AvailableUntilUtc);
        var schedule = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, AutoSize = true, Margin = new Padding(0), BackColor = Color.Transparent };
        schedule.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        schedule.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        schedule.Controls.Add(opensCheck, 0, 0);
        schedule.Controls.Add(closesCheck, 1, 0);
        schedule.Controls.Add(opens, 0, 1);
        schedule.Controls.Add(closes, 1, 1);
        Fields.AddRow(UiFactory.FieldLabel("Availability (exam schedule)"));
        Fields.AddRow(schedule);
        Fields.AddRow(UiFactory.Paragraph("Students can start the exam only between these times (when ticked). A student already sitting it can always finish.",
            Theme.Small, Theme.TextMuted, FieldWidth)).Margin = new Padding(0, 0, 0, Theme.S(12));
    }

    private QuestionSet? SelectedSet => QuestionSets.All.FirstOrDefault(s => s.Name == questionSet.SelectedItem as string);

    /// <summary>A chosen set fills in and locks Subject and Difficulty; Other unlocks them.</summary>
    private void ApplyQuestionSet(bool updateTitle)
    {
        var set = SelectedSet;
        subject.Enabled = examDifficulty.Enabled = set == null;
        if (set == null)
        {
            setDescription.Text = "Choose the subject and difficulty yourself (for example, all C++ chapters, or another subject).";
            return;
        }

        if (!subject.Items.Contains(set.Subject)) subject.Items.Add(set.Subject);
        subject.SelectedItem = set.Subject;
        examDifficulty.SelectedItem = set.Difficulty;
        setDescription.Text = $"{set.Chapters}. Questions are drawn at random from this part only.";

        // Suggest a title while the administrator has not typed their own.
        var t = title.Text.Trim();
        if (updateTitle && (t.Length == 0 || QuestionSets.All.Any(s => t == $"{s.Name} Examination")))
            title.Text = $"{set.Name} Examination";
    }

    private static (CheckBox, DateTimePicker) Schedule(string label, DateTime? utc)
    {
        var check = new CheckBox { Text = label, AutoSize = true, Checked = utc.HasValue, Font = Theme.Small, ForeColor = Theme.TextSecondary, Margin = new Padding(0, 0, Theme.S(8), Theme.S(4)) };
        var picker = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "dd MMM yyyy  HH:mm",
            Value = (utc?.ToLocalTime() ?? DateTime.Now.Date.AddHours(9)),
            Enabled = utc.HasValue,
            Font = Theme.Body,
            Width = Theme.S(200),
            Margin = new Padding(0, 0, Theme.S(8), Theme.S(4))
        };
        check.CheckedChanged += (_, _) => picker.Enabled = check.Checked;
        return (check, picker);
    }

    protected override string? ValidateInput()
    {
        var error = Required((title, "Title"));
        if (error != null) return error;
        if (questionSet.SelectedItem == null) return "Choose a question set.";
        if (opensCheck.Checked && closesCheck.Checked && closes.Value <= opens.Value)
            return "The exam must close after it opens.";
        return null;
    }

    protected override async Task SaveAsync()
    {
        var body = new
        {
            title = title.Text.Trim(),
            questionCount = (int)questionCount.Value,
            durationMinutes = (int)duration.Value,
            marksPerQuestion = marks.Value,
            subject = subject.SelectedItem as string == AllSubjects ? "" : subject.SelectedItem as string ?? "",
            passingPercentage = passing.Value,
            difficulty = examDifficulty.SelectedIndex <= 0 ? "" : examDifficulty.SelectedItem as string,
            availableFromUtc = opensCheck.Checked ? opens.Value.ToUniversalTime() : (DateTime?)null,
            availableUntilUtc = closesCheck.Checked ? closes.Value.ToUniversalTime() : (DateTime?)null
        };

        if (existing == null) await ApiClient.Post<ExamRow>("api/exams", body);
        else await ApiClient.Put<ExamRow>($"api/exams/{existing.Id}", body);
    }
}

public sealed class ChangePasswordDialog : EditorDialog
{
    private readonly ThemedTextBox current;
    private readonly ThemedTextBox next;
    private readonly ThemedTextBox confirm;
    private readonly string username;

    public ChangePasswordDialog(string username)
        : base("Change password", "Use at least 8 characters.", 400)
    {
        this.username = username;
        current = AddField("Current password", new ThemedTextBox { UseSystemPasswordChar = true, MaxLength = 128 });
        next = AddField("New password", new ThemedTextBox { UseSystemPasswordChar = true, MaxLength = 128 });
        confirm = AddField("Confirm new password", new ThemedTextBox { UseSystemPasswordChar = true, MaxLength = 128 });
        SaveButton.Text = "Change password";
        SaveButton.Size = SaveButton.GetPreferredSize(Size.Empty);
    }

    protected override string? ValidateInput()
    {
        var error = Required((current, "Current password"), (next, "New password"));
        if (error != null) return error;
        if (next.Text.Length < 8) { next.HasError = true; return "The new password must be at least 8 characters."; }
        if (next.Text != confirm.Text) { confirm.HasError = true; return "The new passwords do not match."; }
        return null;
    }

    protected override Task SaveAsync() =>
        ApiClient.PostNoResult("api/admin/password", new { username, currentPassword = current.Text, newPassword = next.Text });
}

public sealed class AddAdminDialog : EditorDialog
{
    private readonly ThemedTextBox username;
    private readonly ThemedTextBox password;
    private readonly ThemedTextBox confirm;

    public AddAdminDialog()
        : base("Add administrator", "The new administrator can manage everything in this console.", 400)
    {
        username = AddField("Username", new ThemedTextBox { MaxLength = 64 });
        password = AddField("Password", new ThemedTextBox { UseSystemPasswordChar = true, MaxLength = 128 }, "At least 8 characters.");
        confirm = AddField("Confirm password", new ThemedTextBox { UseSystemPasswordChar = true, MaxLength = 128 });
        SaveButton.Text = "Create";
    }

    protected override string? ValidateInput()
    {
        var error = Required((username, "Username"), (password, "Password"));
        if (error != null) return error;
        if (username.Text.Trim().Length < 3) { username.HasError = true; return "The username must be at least 3 characters."; }
        if (password.Text.Length < 8) { password.HasError = true; return "The password must be at least 8 characters."; }
        if (password.Text != confirm.Text) { confirm.HasError = true; return "The passwords do not match."; }
        return null;
    }

    protected override Task SaveAsync() =>
        ApiClient.Post<AdminRow>("api/admin/admins", new { username = username.Text.Trim(), password = password.Text });
}

/// <summary>
/// Clears the ENTIRE question bank through the API (every question in the database, not the rows on
/// screen). Deactivate all (recommended) or permanently delete unused questions; questions used by
/// exam attempts are never deleted, only deactivated.
/// </summary>
public sealed class ClearQuestionBankDialog : EditorDialog
{
    public const string ConfirmWord = "CLEAR";
    private readonly QuestionBankSummary summary;
    private readonly RadioButton deactivate;
    private readonly RadioButton delete;
    private readonly ThemedTextBox confirm;

    public ClearQuestionBankDialog(QuestionBankSummary summary)
        : base("Clear entire question bank",
               "This affects every question in the database, not just the rows shown on screen or selected. Exam results, students and exam history are never changed.", 560)
    {
        this.summary = summary;

        var counts = UiFactory.Paragraph(
            $"{summary.Total:N0} question(s) in the bank: {summary.Active:N0} active, {summary.Inactive:N0} inactive.\n" +
            $"{summary.UsedInAttempts:N0} were used in previous exam attempts; {summary.Unused:N0} have never been used.",
            Theme.BodyStrong, Theme.Text, FieldWidth);
        counts.Margin = new Padding(0, 0, 0, Theme.S(14));
        Fields.AddRow(counts);

        deactivate = Option("Deactivate all questions (recommended)",
            $"All {summary.Active:N0} active question(s) become inactive and are no longer picked for new exams. Nothing is deleted; you can activate them again later.");
        delete = Option("Permanently delete unused questions",
            $"The {summary.Unused:N0} question(s) never used in an exam are deleted forever. The {summary.UsedInAttempts:N0} question(s) used in previous exams are kept and deactivated, so results stay complete.");
        deactivate.Checked = true;

        if (summary.PublishedExams > 0)
        {
            var warning = UiFactory.Paragraph(
                $"{summary.PublishedExams:N0} published exam(s) will have no active questions afterwards. Students will not be able to start them until you add or activate questions.",
                Theme.Small, Theme.Warning, FieldWidth);
            warning.Margin = new Padding(0, Theme.S(4), 0, Theme.S(12));
            Fields.AddRow(warning);
        }

        confirm = AddField($"Type {ConfirmWord} to confirm *", new ThemedTextBox { MaxLength = 10, PlaceholderText = ConfirmWord });
        SaveButton.Text = "Clear question bank";
        SaveButton.Variant = ButtonVariant.Danger;
        SaveButton.Size = new Size(Math.Max(Theme.S(110), SaveButton.GetPreferredSize(Size.Empty).Width), Theme.S(Theme.ControlHeight));
        AcceptButton = null; // Enter must not trigger a destructive action.
    }

    public ClearQuestionBankResult? Result { get; private set; }
    public bool DeleteMode => delete.Checked;

    private RadioButton Option(string title, string description)
    {
        var radio = new RadioButton { Text = title, AutoSize = true, Font = Theme.BodyStrong, ForeColor = Theme.Text, Cursor = Cursors.Hand, Margin = new Padding(0, Theme.S(4), 0, 0) };
        Fields.AddRow(radio);
        var text = UiFactory.Paragraph(description, Theme.Small, Theme.TextMuted, FieldWidth - Theme.S(20));
        text.Margin = new Padding(Theme.S(20), 0, 0, Theme.S(10));
        Fields.AddRow(text);
        return radio;
    }

    protected override string? ValidateInput()
    {
        if (summary.Total == 0) return "The question bank is already empty.";
        if (!string.Equals(confirm.Text.Trim(), ConfirmWord, StringComparison.Ordinal))
        {
            confirm.HasError = true;
            return $"Type {ConfirmWord} (in capitals) to confirm.";
        }
        if (DeleteMode && !Dialogs.Confirm(this,
                $"Permanently delete {summary.Unused:N0} unused question(s)?\n\nThis cannot be undone. Questions used in previous exams are kept and deactivated.",
                "Delete unused questions", warning: true))
            return "Cancelled. Nothing was changed.";
        return null;
    }

    protected override async Task SaveAsync()
    {
        Result = await ApiClient.Post<ClearQuestionBankResult>("api/questions/clear",
            new { mode = DeleteMode ? "DeleteUnused" : "DeactivateAll", confirm = true });
    }
}
