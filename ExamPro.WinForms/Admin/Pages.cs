using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Files;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms.Admin;

// ====================================================================== Dashboard

public sealed class DashboardPage : AdminPage
{
    private readonly StatCard students = new("Active students", Icons.People, Theme.Primary);
    private readonly StatCard questions = new("Question bank", Icons.Library, Color.FromArgb(124, 58, 237));
    private readonly StatCard exams = new("Published exams", Icons.Exam, Color.FromArgb(14, 116, 144));
    private readonly StatCard completed = new("Completed attempts", Icons.Accept, Theme.Success);
    private readonly StatCard inProgress = new("In progress now", Icons.Clock, Theme.Warning);
    private readonly StatCard average = new("Average score", Icons.Chart, Color.FromArgb(219, 39, 119));
    private readonly DataGridView recent;

    public DashboardPage() : base("Dashboard", "Overview of the examination system")
    {
        AddToolbarButton("Add student", Icons.Add, () => { OpenPage("Students"); return Task.CompletedTask; });
        AddToolbarButton("New exam", Icons.Exam, () => { OpenPage("Exams"); return Task.CompletedTask; });
        AddToolbarButton("View all results", Icons.Chart, () => { OpenPage("Results"); return Task.CompletedTask; });

        // Stat tiles sit above the card that holds the recent results table.
        var tiles = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, RowCount = 2, Height = Theme.S(2 * (116 + 16)), Margin = new Padding(0), BackColor = Theme.Background };
        for (int i = 0; i < 3; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        tiles.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(132)));
        tiles.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(132)));
        StatCard[] cards = { students, questions, exams, completed, inProgress, average };
        for (int i = 0; i < cards.Length; i++)
        {
            if (i % 3 == 2) cards[i].Margin = new Padding(0, 0, 0, Theme.S(16));
            tiles.Controls.Add(cards[i], i % 3, i / 3);
        }

        InsertAboveBody(tiles);

        var heading = new Label { Text = "Recent results", Font = Theme.H3, ForeColor = Theme.Text, Dock = DockStyle.Top, Height = Theme.S(44), Padding = Theme.S(18, 14, 0, 0), BackColor = Theme.Surface };
        recent = AddGrid();
        BodyCard.Controls.Add(heading);
        recent.Columns.AddRange(
            GridStyler.Column("Student", nameof(ResultView.Student), 160),
            GridStyler.Column("Roll number", nameof(ResultView.RollNumber), 90),
            GridStyler.Column("Exam", nameof(ResultView.Exam), 160),
            GridStyler.Column("Status", nameof(ResultView.StatusText), 90),
            GridStyler.Column("Correct", nameof(ResultView.Correct), 70, right: true),
            GridStyler.Column("Percentage", nameof(ResultView.PercentText), 80, right: true),
            GridStyler.Column("Result", nameof(ResultView.Verdict), 70),
            GridStyler.Column("Submitted", nameof(ResultView.Submitted), 120));
        ResultView.StyleVerdictColumn(recent);
    }

    protected override async Task LoadAsync()
    {
        var stats = await ApiClient.Get<DashboardStats>("api/admin/stats") ?? throw new ApiException("No statistics returned.");

        students.SetValue(stats.ActiveStudents.ToString("N0"), "Can sign in to the exam portal");
        questions.SetValue(stats.ActiveQuestions.ToString("N0"), "Active questions available");
        exams.SetValue(stats.PublishedExams.ToString("N0"), $"of {stats.TotalExams:N0} exam(s) created");
        completed.SetValue(stats.SessionsCompleted.ToString("N0"), "Submitted or auto-submitted");
        inProgress.SetValue(stats.SessionsInProgress.ToString("N0"), "Students sitting an exam");
        average.SetValue(stats.SessionsCompleted == 0 ? "—" : $"{stats.AveragePercentage:0.#}%",
            stats.SessionsCompleted == 0 ? "No completed attempts yet" : $"Pass rate {stats.PassRate:0.#}%");

        recent.DataSource = stats.RecentResults.Select(r => new ResultView(r)).ToList();
    }
}

// ====================================================================== Students

public sealed class StudentsPage : AdminPage
{
    private const string AllDepartments = "All departments";
    private readonly DataGridView grid;
    private readonly GridPager<StudentRow> pager;
    private readonly ThemedTextBox search;
    private readonly ThemedComboBox departmentFilter;
    private readonly CheckBox showInactive;
    private readonly ThemedButton btnEdit;
    private readonly ThemedButton btnToggle;
    private readonly ThemedButton btnDelete;
    private readonly ThemedButton btnExport;
    private List<StudentRow> all = new();

    public StudentsPage() : base("Students", "Students sign in to the exam portal with their roll number. Select several rows for bulk actions.")
    {
        AddToolbarButton("Add student", Icons.Add, AddAsync, ButtonVariant.Primary);
        AddToolbarButton("Import", DataIcons.Upload, ImportAsync);
        btnEdit = AddToolbarButton("Edit", Icons.Edit, EditAsync);
        btnToggle = AddToolbarButton("Deactivate", Icons.Block, ToggleAsync);
        btnDelete = AddToolbarButton("Delete", DataIcons.Delete, DeleteAsync);
        btnExport = AddToolbarButton("Export", Icons.Export, ExportAsync);

        showInactive = AddToggle("Show inactive", ApplyFilter);
        departmentFilter = DataUi.Combo(190, AllDepartments);
        departmentFilter.SelectedIndexChanged += (_, _) => ApplyFilter();
        ToolbarRight.Controls.Add(departmentFilter);
        search = AddSearchBox("Search name, roll number, email or department", ApplyFilter, 300);

        grid = AddGrid();
        grid.MultiSelect = true;
        grid.Columns.AddRange(
            GridStyler.Column("Roll number", nameof(StudentRow.RollNumber), 90),
            GridStyler.Column("Full name", nameof(StudentRow.FullName), 170),
            GridStyler.Column("Email", nameof(StudentRow.Email), 170),
            GridStyler.Column("Department", nameof(StudentRow.Department), 120),
            GridStyler.Column("Class", nameof(StudentRow.Semester), 50),
            new DataGridViewTextBoxColumn { HeaderText = "Status", Name = "Status", FillWeight = 55, MinimumWidth = Theme.S(80) });
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Columns[e.ColumnIndex].Name != "Status") return;
            if (grid.Rows[e.RowIndex].DataBoundItem is not StudentRow s) return;
            e.Value = s.IsActive ? "Active" : "Inactive";
            e.CellStyle!.ForeColor = s.IsActive ? Theme.Success : Theme.TextMuted;
            e.FormattingApplied = true;
        };
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) btnEdit.PerformClick(); };
        pager = new GridPager<StudentRow>(grid);
        BodyCard.Controls.Add(pager);
    }

    protected override async Task LoadAsync()
    {
        all = await ApiClient.Get<List<StudentRow>>("api/students") ?? new List<StudentRow>();
        var keep = departmentFilter.SelectedItem as string;
        departmentFilter.BeginUpdate();
        departmentFilter.Items.Clear();
        departmentFilter.Items.Add(AllDepartments);
        foreach (var d in all.Select(s => s.Department).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d => d))
            departmentFilter.Items.Add(d);
        departmentFilter.SelectedItem = keep != null && departmentFilter.Items.Contains(keep) ? keep : AllDepartments;
        departmentFilter.EndUpdate();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var term = search.Text.Trim();
        var department = departmentFilter.SelectedIndex > 0 ? departmentFilter.SelectedItem as string : null;
        var rows = all.Where(s => showInactive.Checked || s.IsActive)
            .Where(s => department == null || s.Department.Equals(department, StringComparison.OrdinalIgnoreCase))
            .Where(s => term.Length == 0 ||
                        s.FullName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        s.RollNumber.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        s.Email.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        s.Department.Contains(term, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var keep = Selected<StudentRow>(grid)?.Id;
        pager.SetItems(rows);
        Reselect(grid, keep, (StudentRow s) => s.Id);
        ReportStatus($"{rows.Count:N0} of {all.Count:N0} student(s)");
        UpdateCommands();
    }

    private IReadOnlyList<StudentRow> Selection => DataUi.SelectedItems<StudentRow>(grid);

    protected override void UpdateCommands()
    {
        var selection = Selection;
        var s = Selected<StudentRow>(grid);
        btnEdit.Enabled = s != null && selection.Count <= 1;
        btnToggle.Enabled = selection.Count > 0;
        btnDelete.Enabled = selection.Count > 0;
        bool activate = selection.Count > 0 && selection.All(x => !x.IsActive);
        btnToggle.Text = selection.Count > 1 ? (activate ? $"Activate {selection.Count}" : $"Deactivate {selection.Count}") : activate ? "Activate" : "Deactivate";
        btnToggle.IconGlyph = activate ? Icons.Accept : Icons.Block;
        btnDelete.Text = selection.Count > 1 ? $"Delete {selection.Count}" : "Delete";
        btnExport.Text = selection.Count > 1 ? $"Export {selection.Count} selected" : "Export";
        foreach (var b in new[] { btnToggle, btnDelete, btnExport }) b.Size = b.GetPreferredSize(Size.Empty);
    }

    private async Task AddAsync()
    {
        using var dialog = new StudentEditorDialog(null);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        Notify("Student added.", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task ImportAsync()
    {
        using var wizard = new ImportWizardForm(ImportClient.Students);
        wizard.ShowDialog(FindForm());
        if (wizard.ImportedAny) Notify("Students imported.", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task EditAsync()
    {
        var s = Selected<StudentRow>(grid);
        if (s == null) return;
        using var dialog = new StudentEditorDialog(s);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        Notify($"Saved changes to {s.FullName}.", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task ToggleAsync()
    {
        var selection = Selection;
        if (selection.Count == 0) return;
        bool activate = selection.All(x => !x.IsActive);

        if (selection.Count == 1)
        {
            var s = selection[0];
            if (!activate)
            {
                if (!Dialogs.Confirm(FindForm(), $"Deactivate {s.FullName} ({s.RollNumber})?\n\nThey will no longer be able to sign in to sit exams. Their past results are kept, and you can activate them again later."))
                    return;
                await ApiClient.Delete($"api/students/{s.Id}");
                Notify($"{s.FullName} was deactivated.", BannerKind.Success);
            }
            else
            {
                await ApiClient.PostNoResult($"api/students/{s.Id}/activate", null);
                Notify($"{s.FullName} was activated.", BannerKind.Success);
            }
        }
        else
        {
            if (!activate && !Dialogs.Confirm(FindForm(), $"Deactivate {selection.Count} students?\n\nThey will no longer be able to sign in. Their results are kept."))
                return;
            var r = await ApiClient.Post<BulkResult>($"api/students/bulk/{(activate ? "activate" : "deactivate")}", new { ids = selection.Select(x => x.Id).ToList() });
            Notify($"{DataUi.Plural(r?.Updated ?? 0, "student was", "students were")} {(activate ? "activated" : "deactivated")}.", BannerKind.Success);
        }
        await ReloadAsync();
    }

    private async Task DeleteAsync()
    {
        var selection = Selection;
        if (selection.Count == 0) return;
        var who = selection.Count == 1 ? $"{selection[0].FullName} ({selection[0].RollNumber})" : $"{selection.Count} students";
        if (!Dialogs.Confirm(FindForm(),
                $"Permanently delete {who}?\n\nThis cannot be undone. Students who have sat any exam are not deleted (their results must stay complete) — deactivate them instead.",
                "Delete students", warning: true))
            return;

        var r = await ApiClient.Post<BulkResult>("api/students/bulk/delete", new { ids = selection.Select(x => x.Id).ToList() });
        var text = $"{DataUi.Plural(r?.Updated ?? 0, "student", "students")} deleted.";
        if (r?.Messages.Count > 0) text += " " + string.Join(" ", r.Messages);
        Notify(text, r?.Skipped > 0 ? BannerKind.Warning : BannerKind.Success);
        await ReloadAsync();
    }

    private async Task ExportAsync()
    {
        var selection = Selection;
        var ids = selection.Count > 1 ? selection.Select(s => s.Id).ToList() : null;
        var path = DataUi.AskSavePath(FindForm(), $"examcore-students-{DateTime.Now:yyyyMMdd}.xlsx",
            "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv|JSON file (*.json)|*.json|PDF report (*.pdf)|*.pdf");
        if (path == null) return;
        var table = await ExportClient.BuildAsync(ExportClient.Students, new ExportClient.Filters
        {
            SelectedIds = ids,
            Status = ids == null && !showInactive.Checked ? "Active" : null,
            Department = ids == null && departmentFilter.SelectedIndex > 0 ? departmentFilter.SelectedItem as string : null,
            Search = ids == null ? search.Text.Trim() : null
        });
        await Task.Run(() => DataFile.Write(path, ExportCenterPage.FormatFromPath(path), table));
        Notify($"Exported {table.Rows.Count:N0} student(s) to {path}.", BannerKind.Success);
    }

    internal static void Reselect<T>(DataGridView grid, int? id, Func<T, int> key) where T : class
    {
        if (id == null) return;
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.DataBoundItem is T item && key(item) == id)
            {
                grid.CurrentCell = row.Cells[0];
                return;
            }
        }
    }
}

// ====================================================================== Question bank

public sealed class QuestionsPage : AdminPage
{
    private const string AllSubjects = "All subjects";
    private const string AnyDifficulty = "Any difficulty";

    private readonly DataGridView grid;
    private readonly GridPager<QuestionRow> pager;
    private readonly ThemedTextBox search;
    private readonly ThemedComboBox subjectFilter;
    private readonly ThemedComboBox difficultyFilter;
    private readonly CheckBox showInactive;
    private readonly ThemedButton btnEdit;
    private readonly ThemedButton btnToggle;
    private readonly ThemedButton btnDelete;
    private readonly ThemedButton btnExport;
    private List<QuestionRow> all = new();

    public QuestionsPage() : base("Question bank", "Multiple-choice questions that exams draw from at random. Select several rows for bulk actions.")
    {
        AddToolbarButton("Add question", Icons.Add, AddAsync, ButtonVariant.Primary);
        AddToolbarButton("Import", DataIcons.Upload, ImportAsync);
        btnEdit = AddToolbarButton("Edit", Icons.Edit, EditAsync);
        btnToggle = AddToolbarButton("Deactivate", Icons.Block, ToggleAsync);
        btnDelete = AddToolbarButton("Delete", DataIcons.Delete, DeleteAsync);
        btnExport = AddToolbarButton("Export", Icons.Export, ExportAsync);
        AddToolbarButton("Clear question bank", DataIcons.Delete, ClearBankAsync, ButtonVariant.Danger);

        showInactive = AddToggle("Show inactive", () => AsyncUi.Run(this, ReloadAsync));
        subjectFilter = DataUi.Combo(190, AllSubjects);
        subjectFilter.SelectedIndexChanged += (_, _) => ApplyFilter();
        ToolbarRight.Controls.Add(subjectFilter);
        difficultyFilter = DataUi.Combo(140, AnyDifficulty, "Basic", "Intermediate", "Advanced");
        difficultyFilter.SelectedIndexChanged += (_, _) => ApplyFilter();
        ToolbarRight.Controls.Add(difficultyFilter);
        search = AddSearchBox("Search question text or category", ApplyFilter, 260);

        grid = AddGrid();
        grid.MultiSelect = true;
        grid.Columns.AddRange(
            GridStyler.Column("ID", nameof(QuestionRow.Id), 40, 70, right: true),
            GridStyler.Column("Question", nameof(QuestionRow.Text), 320, 200),
            GridStyler.Column("Answer", nameof(QuestionRow.CorrectOption), 50, 70),
            GridStyler.Column("Subject", nameof(QuestionRow.Subject), 90),
            GridStyler.Column("Category", nameof(QuestionRow.Topic), 100),
            GridStyler.Column("Difficulty", nameof(QuestionRow.Difficulty), 80, 110),
            new DataGridViewTextBoxColumn { HeaderText = "Status", Name = "Status", FillWeight = 55, MinimumWidth = Theme.S(70) });
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Columns[e.ColumnIndex].Name != "Status") return;
            if (grid.Rows[e.RowIndex].DataBoundItem is not QuestionRow q) return;
            e.Value = q.IsActive ? "Active" : "Inactive";
            e.CellStyle!.ForeColor = q.IsActive ? Theme.Success : Theme.TextMuted;
            e.FormattingApplied = true;
        };
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) btnEdit.PerformClick(); };
        pager = new GridPager<QuestionRow>(grid);
        BodyCard.Controls.Add(pager);
    }

    protected override async Task LoadAsync()
    {
        all = await ApiClient.Get<List<QuestionRow>>($"api/questions?includeInactive={(showInactive.Checked ? "true" : "false")}") ?? new List<QuestionRow>();

        var current = subjectFilter.SelectedItem as string;
        subjectFilter.BeginUpdate();
        subjectFilter.Items.Clear();
        subjectFilter.Items.Add(AllSubjects);
        foreach (var s in KnownSubjects()) subjectFilter.Items.Add(s);
        subjectFilter.SelectedItem = current != null && subjectFilter.Items.Contains(current) ? current : AllSubjects;
        subjectFilter.EndUpdate();

        ApplyFilter();
    }

    private IEnumerable<string> KnownSubjects() =>
        all.Select(q => q.Subject).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s);

    private void ApplyFilter()
    {
        var term = search.Text.Trim();
        var subject = subjectFilter.SelectedIndex > 0 ? subjectFilter.SelectedItem as string : null;
        var difficulty = difficultyFilter.SelectedIndex > 0 ? difficultyFilter.SelectedItem as string : null;
        var rows = all
            .Where(q => subject == null || q.Subject.Equals(subject, StringComparison.OrdinalIgnoreCase))
            .Where(q => difficulty == null || q.Difficulty == difficulty)
            .Where(q => term.Length == 0 ||
                        q.Text.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        q.Topic.Contains(term, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var keep = Selected<QuestionRow>(grid)?.Id;
        pager.SetItems(rows);
        StudentsPage.Reselect(grid, keep, (QuestionRow q) => q.Id);
        ReportStatus($"{rows.Count:N0} of {all.Count:N0} question(s)");
        UpdateCommands();
    }

    private IReadOnlyList<QuestionRow> Selection => DataUi.SelectedItems<QuestionRow>(grid);

    protected override void UpdateCommands()
    {
        var selection = Selection;
        btnEdit.Enabled = Selected<QuestionRow>(grid) != null && selection.Count <= 1;
        btnToggle.Enabled = selection.Count > 0;
        btnDelete.Enabled = selection.Count > 0;
        bool activate = selection.Count > 0 && selection.All(x => !x.IsActive);
        btnToggle.Text = selection.Count > 1 ? (activate ? $"Activate {selection.Count}" : $"Deactivate {selection.Count}") : activate ? "Activate" : "Deactivate";
        btnToggle.IconGlyph = activate ? Icons.Accept : Icons.Block;
        btnDelete.Text = selection.Count > 1 ? $"Delete {selection.Count}" : "Delete";
        btnExport.Text = selection.Count > 1 ? $"Export {selection.Count} selected" : "Export";
        foreach (var b in new[] { btnToggle, btnDelete, btnExport }) b.Size = b.GetPreferredSize(Size.Empty);
    }

    private async Task AddAsync()
    {
        using var dialog = new QuestionEditorDialog(null, KnownSubjects());
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        Notify("Question added to the bank.", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task ImportAsync()
    {
        using var wizard = new ImportWizardForm(ImportClient.Questions);
        wizard.ShowDialog(FindForm());
        if (wizard.ImportedAny) Notify("Questions imported.", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task EditAsync()
    {
        var q = Selected<QuestionRow>(grid);
        if (q == null) return;
        using var dialog = new QuestionEditorDialog(q, KnownSubjects());
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        Notify($"Question #{q.Id} saved. Exams already in progress keep the version they started with.", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task ToggleAsync()
    {
        var selection = Selection;
        if (selection.Count == 0) return;
        bool activate = selection.All(x => !x.IsActive);
        if (selection.Count == 1)
        {
            var q = selection[0];
            if (!activate)
            {
                if (!Dialogs.Confirm(FindForm(), $"Deactivate question #{q.Id}?\n\nIt will no longer be picked for new exam attempts. Past results that used it are not affected."))
                    return;
                await ApiClient.Delete($"api/questions/{q.Id}");
                Notify($"Question #{q.Id} was deactivated.", BannerKind.Success);
            }
            else
            {
                await ApiClient.PostNoResult($"api/questions/{q.Id}/activate", null);
                Notify($"Question #{q.Id} was activated.", BannerKind.Success);
            }
        }
        else
        {
            if (!activate && !Dialogs.Confirm(FindForm(), $"Deactivate {selection.Count} questions?\n\nThey will no longer be picked for new exam attempts."))
                return;
            var r = await ApiClient.Post<BulkResult>($"api/questions/bulk/{(activate ? "activate" : "deactivate")}", new { ids = selection.Select(x => x.Id).ToList() });
            Notify($"{DataUi.Plural(r?.Updated ?? 0, "question was", "questions were")} {(activate ? "activated" : "deactivated")}.", BannerKind.Success);
        }
        await ReloadAsync();
    }

    private async Task DeleteAsync()
    {
        var selection = Selection;
        if (selection.Count == 0) return;
        var what = selection.Count == 1 ? $"question #{selection[0].Id}" : $"{selection.Count} questions";
        if (!Dialogs.Confirm(FindForm(),
                $"Permanently delete {what}?\n\nThis cannot be undone. Questions that were used in any exam attempt are not deleted (past results must stay complete) — deactivate them instead.",
                "Delete questions", warning: true))
            return;

        var r = await ApiClient.Post<BulkResult>("api/questions/bulk/delete", new { ids = selection.Select(x => x.Id).ToList() });
        var text = $"{DataUi.Plural(r?.Updated ?? 0, "question", "questions")} deleted.";
        if (r?.Messages.Count > 0) text += " " + string.Join(" ", r.Messages);
        Notify(text, r?.Skipped > 0 ? BannerKind.Warning : BannerKind.Success);
        await ReloadAsync();
    }

    /// <summary>Clears every question in the database (through the API), not just the visible rows.</summary>
    private async Task ClearBankAsync()
    {
        var summary = await ApiClient.Get<QuestionBankSummary>("api/questions/bank-summary") ?? throw new ApiException("No summary returned.");
        if (summary.Total == 0)
        {
            Dialogs.Info(FindForm(), "The question bank is already empty.", "Clear question bank");
            return;
        }
        using var dialog = new ClearQuestionBankDialog(summary);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || dialog.Result == null) return;

        var r = dialog.Result;
        var text = $"Question bank cleared: {r.Deleted:N0} deleted, {r.Deactivated:N0} deactivated, {r.Skipped:N0} skipped (already inactive). {r.Remaining:N0} question(s) remain in the database.";
        if (r.Messages.Count > 0) text += "\n\n" + string.Join("\n", r.Messages);
        Dialogs.Info(FindForm(), text, "Clear question bank");
        Notify(text.Replace("\n\n", " ").Replace("\n", " "), BannerKind.Success);
        // Show the inactive questions that remain, then reload from the server.
        showInactive.Checked = true;
        await ReloadAsync();
    }

    private async Task ExportAsync()
    {
        var selection = Selection;
        var ids = selection.Count > 1 ? selection.Select(q => q.Id).ToList() : null;
        var path = DataUi.AskSavePath(FindForm(), $"examcore-question-bank-{DateTime.Now:yyyyMMdd}.xlsx",
            "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv|JSON file (*.json)|*.json|PDF report (*.pdf)|*.pdf");
        if (path == null) return;
        var table = await ExportClient.BuildAsync(ExportClient.Questions, new ExportClient.Filters
        {
            SelectedIds = ids,
            Status = showInactive.Checked ? null : "Active",
            Subject = ids == null && subjectFilter.SelectedIndex > 0 ? subjectFilter.SelectedItem as string : null,
            Difficulty = ids == null && difficultyFilter.SelectedIndex > 0 ? difficultyFilter.SelectedItem as string : null,
            Search = ids == null ? search.Text.Trim() : null
        });
        await Task.Run(() => DataFile.Write(path, ExportCenterPage.FormatFromPath(path), table));
        Notify($"Exported {table.Rows.Count:N0} question(s) to {path}.", BannerKind.Success);
    }
}

// ====================================================================== Exams

public sealed class ExamsPage : AdminPage
{
    private readonly DataGridView grid;
    private readonly ThemedButton btnEdit;
    private readonly ThemedButton btnPublish;
    private readonly ThemedButton btnCode;
    private readonly ThemedButton btnCopy;
    private readonly ThemedButton btnDelete;
    private bool deleting;
    private List<ExamRow> all = new();

    public ExamsPage() : base("Exams", "Create exams, publish them to students and manage access codes")
    {
        AddToolbarButton("New exam", Icons.Add, AddAsync, ButtonVariant.Primary);
        btnEdit = AddToolbarButton("Edit", Icons.Edit, EditAsync);
        btnPublish = AddToolbarButton("Publish", Icons.Send, TogglePublishAsync);
        btnCode = AddToolbarButton("New access code", Icons.Key, NewCodeAsync);
        btnCopy = AddToolbarButton("Copy code", Icons.Copy, CopyCodeAsync);
        btnDelete = AddToolbarButton("Delete", DataIcons.Delete, DeleteAsync, ButtonVariant.DangerOutline);

        grid = AddGrid();
        grid.Columns.AddRange(
            GridStyler.Column("Title", nameof(ExamView.Title), 220, 190),
            GridStyler.Column("Question set", nameof(ExamView.QuestionSet), 120, 150),
            GridStyler.Column("Questions", nameof(ExamView.Questions), 60, right: true),
            GridStyler.Column("Duration", nameof(ExamView.Duration), 70, right: true),
            GridStyler.Column("Marks / Q", nameof(ExamView.Marks), 55, right: true),
            GridStyler.Column("Pass mark", nameof(ExamView.PassMark), 55, right: true),
            GridStyler.Column("Access code", nameof(ExamView.AccessCode), 90),
            GridStyler.Column("Status", nameof(ExamView.Status), 80, 100),
            GridStyler.Column("Schedule", nameof(ExamView.Schedule), 150, 150),
            GridStyler.Column("Attempts", nameof(ExamView.Attempts), 55, right: true));
        grid.Columns[nameof(ExamView.AccessCode)]!.DefaultCellStyle.Font = Theme.Code;
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Columns[e.ColumnIndex].Name != nameof(ExamView.Status)) return;
            if (grid.Rows[e.RowIndex].DataBoundItem is ExamView v)
                e.CellStyle!.ForeColor = v.Row.IsPublished ? Theme.Success : Theme.TextMuted;
        };
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) btnEdit.PerformClick(); };
    }

    private ExamRow? Current => Selected<ExamView>(grid)?.Row;

    protected override async Task LoadAsync()
    {
        all = await ApiClient.Get<List<ExamRow>>("api/exams") ?? new List<ExamRow>();
        var keep = Current?.Id;
        grid.DataSource = all.Select(e => new ExamView(e)).ToList();
        StudentsPage.Reselect(grid, keep, (ExamView v) => v.Row.Id);
        ReportStatus($"{all.Count:N0} exam(s), {all.Count(e => e.IsPublished):N0} published");
        UpdateCommands();
    }

    protected override void UpdateCommands()
    {
        var exam = Current;
        btnEdit.Enabled = exam != null;
        btnPublish.Enabled = exam != null;
        btnCode.Enabled = exam != null;
        btnCopy.Enabled = !string.IsNullOrEmpty(exam?.AccessCode);
        btnDelete.Enabled = exam != null && !deleting;
        btnPublish.Text = exam?.IsPublished == true ? "Unpublish" : "Publish";
        btnPublish.IconGlyph = exam?.IsPublished == true ? Icons.Undo : Icons.Send;
        btnPublish.Size = btnPublish.GetPreferredSize(Size.Empty);
    }

    private async Task<List<string>> SubjectsAsync() =>
        await ApiClient.Get<List<string>>("api/questions/subjects") ?? new List<string>();

    private async Task AddAsync()
    {
        using var dialog = new ExamEditorDialog(null, await SubjectsAsync());
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        Notify("Exam created as a draft. Select it and press Publish when it is ready for students.", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task EditAsync()
    {
        var exam = Current;
        if (exam == null) return;
        using var dialog = new ExamEditorDialog(exam, await SubjectsAsync());
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        Notify($"Saved changes to \"{exam.Title}\".", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task TogglePublishAsync()
    {
        var exam = Current;
        if (exam == null) return;

        if (exam.IsPublished)
        {
            if (!Dialogs.Confirm(FindForm(), $"Unpublish \"{exam.Title}\"?\n\nStudents will no longer be able to start it. Students already sitting it can finish."))
                return;
            await ApiClient.Post<ExamRow>($"api/exams/{exam.Id}/unpublish", null);
            Notify($"\"{exam.Title}\" is now a draft.", BannerKind.Success);
        }
        else
        {
            var published = await ApiClient.Post<ExamRow>($"api/exams/{exam.Id}/publish", null);
            Notify(string.IsNullOrEmpty(published?.AccessCode)
                ? $"\"{exam.Title}\" is published. No access code is required."
                : $"\"{exam.Title}\" is published. Announce access code {published.AccessCode} to the students in the lab.",
                BannerKind.Success);
        }
        await ReloadAsync();
    }

    private async Task NewCodeAsync()
    {
        var exam = Current;
        if (exam == null) return;
        if (!string.IsNullOrEmpty(exam.AccessCode) &&
            !Dialogs.Confirm(FindForm(), $"Replace the access code {exam.AccessCode} for \"{exam.Title}\"?\n\nStudents who have not started yet will need the new code. Students already sitting the exam are not affected."))
            return;

        var updated = await ApiClient.Post<ExamRow>($"api/exams/{exam.Id}/access-code", null);
        Notify($"New access code for \"{exam.Title}\": {updated?.AccessCode}", BannerKind.Success);
        await ReloadAsync();
    }

    /// <summary>
    /// Deletes the selected exam (Draft or Published) after confirmation. The server removes an exam
    /// nobody has attempted, and hides (soft-deletes) one with attempts so every result is kept.
    /// </summary>
    private async Task DeleteAsync()
    {
        var exam = Current;
        if (exam == null || deleting) return;

        using (var confirm = new ExamDeleteDialog(exam))
            if (confirm.ShowDialog(FindForm()) != DialogResult.OK) return;

        // AddToolbarButton already disables the button while this runs; the flag and spinner make the
        // in-progress state visible and keep it disabled through the reload.
        deleting = true;
        btnDelete.Busy = true;
        UpdateCommands();
        try
        {
            var result = await ApiClient.Delete<ExamDeleteResult>($"api/exams/{exam.Id}");
            Notify(result?.Mode == "Archived"
                    ? $"Exam deleted. \"{exam.Title}\" is hidden and its access code removed; its {DataUi.Plural(result.AttemptsKept, "student attempt", "student attempts")} and results are kept."
                    : $"Exam deleted. \"{exam.Title}\" was removed.",
                BannerKind.Success);
        }
        catch (ApiException ex)
        {
            // The exam stays in the list; show why.
            Notify($"\"{exam.Title}\" was not deleted: {ex.Message}", BannerKind.Error);
            Dialogs.Error(FindForm(), ex.Message, "Delete exam");
            return;
        }
        finally
        {
            deleting = false;
            btnDelete.Busy = false;
        }

        await ReloadAsync();
        grid.ClearSelection();
        grid.CurrentCell = null;
        UpdateCommands();
    }

    private Task CopyCodeAsync()
    {
        var exam = Current;
        if (!string.IsNullOrEmpty(exam?.AccessCode))
        {
            Clipboard.SetText(exam.AccessCode);
            Notify($"Access code {exam.AccessCode} copied to the clipboard.", BannerKind.Info);
        }
        return Task.CompletedTask;
    }

    private sealed class ExamView
    {
        public ExamView(ExamRow row) => Row = row;
        [Browsable(false)] public ExamRow Row { get; }
        public string Title => Row.Title;
        public string QuestionSet => QuestionSets.Describe(Row.Subject, Row.Difficulty);
        public int Questions => Row.QuestionCount;
        public string Duration => $"{Row.DurationMinutes} min";
        public string Marks => Row.MarksPerQuestion.ToString("0.##");
        public string PassMark => $"{Row.PassingPercentage:0.#}%";
        public string AccessCode => string.IsNullOrEmpty(Row.AccessCode) ? "—" : Row.AccessCode;
        public string Status => !Row.IsPublished ? "Draft"
            : Row.AvailableFromUtc > DateTime.UtcNow ? "Scheduled"
            : Row.AvailableUntilUtc <= DateTime.UtcNow ? "Closed"
            : "Published";
        public string Schedule => (Row.AvailableFromUtc, Row.AvailableUntilUtc) switch
        {
            (null, null) => "Always open",
            ({ } f, null) => $"From {f.ToLocalTime():dd MMM HH:mm}",
            (null, { } u) => $"Until {u.ToLocalTime():dd MMM HH:mm}",
            ({ } f, { } u) => $"{f.ToLocalTime():dd MMM HH:mm} – {u.ToLocalTime():dd MMM HH:mm}"
        };
        public int Attempts => Row.Attempts;
    }
}

// ====================================================================== Results

public sealed class ResultsPage : AdminPage
{
    private const string AllExams = "All exams";
    private readonly DataGridView grid;
    private readonly ThemedComboBox examFilter;
    private readonly ThemedTextBox search;
    private readonly CheckBox showVoided;
    private readonly ThemedButton btnVoid;
    private List<ResultRow> all = new();
    private List<ResultView> shown = new();

    public ResultsPage() : base("Results", "Every exam attempt, graded on the server")
    {
        AddToolbarButton("Export CSV", Icons.Export, ExportAsync, ButtonVariant.Primary);
        AddToolbarButton("More exports", DataIcons.Download, () => { OpenPage("Export center"); return Task.CompletedTask; });
        btnVoid = AddToolbarButton("Allow retake", Icons.Undo, VoidAsync);

        showVoided = AddToggle("Show voided", () => AsyncUi.Run(this, ReloadAsync));
        examFilter = new ThemedComboBox { Width = Theme.S(220), Margin = new Padding(0, 0, Theme.S(10), Theme.S(4)) };
        examFilter.Items.Add(AllExams);
        examFilter.SelectedIndex = 0;
        examFilter.SelectedIndexChanged += (_, _) => ApplyFilter();
        ToolbarRight.Controls.Add(examFilter);
        search = AddSearchBox("Search student or roll number", ApplyFilter, 240);

        grid = AddGrid();
        grid.Columns.AddRange(
            GridStyler.Column("Student", nameof(ResultView.Student), 150, 140),
            GridStyler.Column("Roll number", nameof(ResultView.RollNumber), 90),
            GridStyler.Column("Exam", nameof(ResultView.Exam), 150, 140),
            GridStyler.Column("Status", nameof(ResultView.StatusText), 95, 105),
            GridStyler.Column("Started", nameof(ResultView.Started), 115),
            GridStyler.Column("Submitted", nameof(ResultView.Submitted), 115),
            GridStyler.Column("Correct", nameof(ResultView.Correct), 65, right: true),
            GridStyler.Column("Score", nameof(ResultView.ScoreText), 70, right: true),
            GridStyler.Column("Percentage", nameof(ResultView.PercentText), 75, right: true),
            GridStyler.Column("Result", nameof(ResultView.Verdict), 65));
        ResultView.StyleVerdictColumn(grid);
    }

    protected override async Task LoadAsync()
    {
        all = await ApiClient.Get<List<ResultRow>>($"api/results?includeVoided={(showVoided.Checked ? "true" : "false")}") ?? new List<ResultRow>();

        var current = examFilter.SelectedItem as string;
        examFilter.BeginUpdate();
        examFilter.Items.Clear();
        examFilter.Items.Add(AllExams);
        foreach (var title in all.Select(r => r.ExamTitle).Distinct().OrderBy(t => t)) examFilter.Items.Add(title);
        examFilter.SelectedItem = current != null && examFilter.Items.Contains(current) ? current : AllExams;
        examFilter.EndUpdate();

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var exam = examFilter.SelectedItem as string;
        var term = search.Text.Trim();
        shown = all
            .Where(r => exam is null or AllExams || r.ExamTitle == exam)
            .Where(r => term.Length == 0 ||
                        r.StudentName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        r.RollNumber.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(r => new ResultView(r))
            .ToList();
        grid.DataSource = shown;

        var graded = shown.Where(r => r.Row.Passed.HasValue).ToList();
        ReportStatus(graded.Count == 0
            ? $"{shown.Count:N0} attempt(s)"
            : $"{shown.Count:N0} attempt(s) · average {graded.Average(r => r.Row.Percentage):0.#}% · pass rate {graded.Count(r => r.Row.Passed == true) * 100.0 / graded.Count:0.#}%");
        UpdateCommands();
    }

    protected override void UpdateCommands()
    {
        var r = Selected<ResultView>(grid)?.Row;
        btnVoid.Enabled = r != null && r.Status != "Voided";
    }

    private async Task VoidAsync()
    {
        var r = Selected<ResultView>(grid)?.Row;
        if (r == null) return;

        var inProgress = r.Status == "InProgress";
        if (!Dialogs.Confirm(FindForm(),
                $"Allow {r.StudentName} ({r.RollNumber}) to sit \"{r.ExamTitle}\" again?\n\n" +
                (inProgress ? "Their attempt in progress will be stopped immediately. " : "") +
                "This attempt will be marked Voided. Nothing is deleted: it stays in the records and can be shown with \"Show voided\".",
                "Allow retake", warning: true))
            return;

        await ApiClient.PostNoResult($"api/results/{r.SessionId}/void", null);
        Notify($"Attempt voided. {r.StudentName} can now start \"{r.ExamTitle}\" again.", BannerKind.Success);
        await ReloadAsync();
    }

    private Task ExportAsync()
    {
        if (shown.Count == 0)
        {
            Dialogs.Info(FindForm(), "There are no results to export with the current filter.");
            return Task.CompletedTask;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "CSV file (*.csv)|*.csv",
            FileName = $"exampro-results-{DateTime.Now:yyyyMMdd-HHmm}.csv"
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return Task.CompletedTask;

        var sb = new StringBuilder();
        sb.AppendLine(Csv.Line(new[] { "Student", "Roll number", "Exam", "Status", "Started", "Submitted", "Correct", "Total", "Score", "Max score", "Percentage", "Result" }));
        foreach (var v in shown)
        {
            var r = v.Row;
            sb.AppendLine(Csv.Line(new[]
            {
                r.StudentName, r.RollNumber, r.ExamTitle, v.StatusText, v.Started, v.Submitted,
                r.CorrectAnswers.ToString(), r.TotalQuestions.ToString(), r.Score.ToString("0.##"), r.MaxScore.ToString("0.##"),
                r.Percentage.ToString("0.##"), v.Verdict
            }));
        }
        File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(true));
        Notify($"Exported {shown.Count:N0} result(s) to {dialog.FileName}.", BannerKind.Success);
        return Task.CompletedTask;
    }
}

/// <summary>Display wrapper for a result row (local times, readable status, pass/fail).</summary>
public sealed class ResultView
{
    public ResultView(ResultRow row) => Row = row;

    [Browsable(false)] public ResultRow Row { get; }
    public string Student => Row.StudentName;
    public string RollNumber => Row.RollNumber;
    public string Exam => Row.ExamTitle;
    public string StatusText => Row.Status switch
    {
        "InProgress" => "In progress",
        "Submitted" => "Submitted",
        "AutoSubmitted" => "Time expired",
        "Voided" => "Voided",
        _ => Row.Status
    };
    public string Started => Row.StartedAtUtc.ToLocalTime().ToString("dd MMM yyyy HH:mm");
    public string Submitted => Row.SubmittedAtUtc?.ToLocalTime().ToString("dd MMM yyyy HH:mm") ?? "—";
    public string Correct => Row.Passed.HasValue || Row.TotalQuestions > 0 ? $"{Row.CorrectAnswers} / {Row.TotalQuestions}" : "—";
    public string ScoreText => Row.Passed.HasValue ? $"{Row.Score:0.##} / {Row.MaxScore:0.##}" : "—";
    public string PercentText => Row.Passed.HasValue ? $"{Row.Percentage:0.#}%" : "—";
    public string Verdict => Row.Passed switch { true => "Pass", false => "Fail", _ => "—" };

    public static void StyleVerdictColumn(DataGridView grid)
    {
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not ResultView v) return;
            var name = grid.Columns[e.ColumnIndex].Name;
            if (name == nameof(Verdict) && v.Row.Passed.HasValue)
            {
                e.CellStyle!.ForeColor = v.Row.Passed.Value ? Theme.Success : Theme.Danger;
                e.CellStyle.Font = Theme.BodyStrong;
            }
            else if (name == nameof(StatusText))
            {
                e.CellStyle!.ForeColor = v.Row.Status switch
                {
                    "InProgress" => Theme.Primary,
                    "AutoSubmitted" => Theme.Warning,
                    "Voided" => Theme.TextMuted,
                    _ => Theme.Text
                };
            }
        };
    }
}

// ====================================================================== Audit log

public sealed class AuditPage : AdminPage
{
    private readonly DataGridView grid;
    private readonly ThemedTextBox search;
    private List<AuditRow> all = new();

    public AuditPage() : base("Audit log", "Sign-ins, changes and exam activity (most recent 1,000 entries)")
    {
        search = AddSearchBox("Search actor, action or details", ApplyFilter, 300);
        grid = AddGrid();
        grid.Columns.AddRange(
            GridStyler.Column("Time", nameof(AuditView.Time), 110),
            GridStyler.Column("Actor", nameof(AuditView.Actor), 90),
            GridStyler.Column("Action", nameof(AuditView.Action), 110),
            GridStyler.Column("Details", nameof(AuditView.Details), 300),
            GridStyler.Column("IP address", nameof(AuditView.IpAddress), 90));
    }

    protected override async Task LoadAsync()
    {
        all = await ApiClient.Get<List<AuditRow>>("api/admin/audit?take=1000") ?? new List<AuditRow>();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var term = search.Text.Trim();
        var rows = all.Where(a => term.Length == 0 ||
                                  a.Actor.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                  a.Action.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                  a.Details.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(a => new AuditView(a)).ToList();
        grid.DataSource = rows;
        ReportStatus($"{rows.Count:N0} of {all.Count:N0} entr{(all.Count == 1 ? "y" : "ies")}");
    }

    private sealed class AuditView
    {
        private readonly AuditRow row;
        public AuditView(AuditRow row) => this.row = row;
        public string Time => row.AtUtc.ToLocalTime().ToString("dd MMM yyyy HH:mm:ss");
        public string Actor => row.Actor;
        public string Action => row.Action;
        public string Details => row.Details;
        public string IpAddress => row.IpAddress;
    }
}

// ====================================================================== Administrators

public sealed class AdminsPage : AdminPage
{
    private readonly DataGridView grid;

    public AdminsPage() : base("Administrators", "People who can sign in to this console")
    {
        AddToolbarButton("Add administrator", Icons.Add, AddAsync, ButtonVariant.Primary);
        AddToolbarButton("Change my password", Icons.Key, ChangePasswordAsync);

        grid = AddGrid();
        grid.Columns.AddRange(
            GridStyler.Column("Username", nameof(AdminView.Username), 150),
            GridStyler.Column("Status", nameof(AdminView.Status), 80),
            GridStyler.Column("Created", nameof(AdminView.Created), 120),
            GridStyler.Column("Last sign-in", nameof(AdminView.LastLogin), 120));
    }

    protected override async Task LoadAsync()
    {
        var admins = await ApiClient.Get<List<AdminRow>>("api/admin/admins") ?? new List<AdminRow>();
        grid.DataSource = admins.Select(a => new AdminView(a)).ToList();
        ReportStatus($"{admins.Count:N0} administrator(s)");
    }

    private async Task AddAsync()
    {
        using var dialog = new AddAdminDialog();
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        Notify("Administrator account created.", BannerKind.Success);
        await ReloadAsync();
    }

    private Task ChangePasswordAsync()
    {
        using var dialog = new ChangePasswordDialog(ApiClient.CurrentAdmin ?? "");
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
            Notify("Your password has been changed.", BannerKind.Success);
        return Task.CompletedTask;
    }

    private sealed class AdminView
    {
        private readonly AdminRow row;
        public AdminView(AdminRow row) => this.row = row;
        public string Username => row.Username;
        public string Status => row.IsActive ? "Active" : "Disabled";
        public string Created => row.CreatedAtUtc.ToLocalTime().ToString("dd MMM yyyy");
        public string LastLogin => row.LastLoginAtUtc?.ToLocalTime().ToString("dd MMM yyyy HH:mm") ?? "Never";
    }
}
