using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Files;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms.Admin;

// ====================================================================== Data management (hub)

public sealed class DataManagementPage : AdminPage
{
    private readonly Dictionary<string, StatCard> entityCards = new();
    private readonly Label importStats = new() { AutoSize = true, Font = Theme.Small, ForeColor = Theme.TextSecondary, Margin = new Padding(Theme.S(18), Theme.S(17), 0, 0), UseMnemonic = false };
    private readonly DataGridView recent;

    private static readonly (string Entity, string Title, string Glyph, Color Accent, string Page)[] Tiles =
    {
        ("Students", "Students", Icons.People, Theme.Primary, "Students"),
        ("Questions", "Questions", Icons.Library, Color.FromArgb(124, 58, 237), "Question bank"),
        ("Exams", "Exams", Icons.Exam, Color.FromArgb(14, 116, 144), "Exams"),
        ("Results", "Exam results", Icons.Chart, Color.FromArgb(219, 39, 119), "Results"),
        ("Subjects", "Subjects", DataIcons.Tag, Color.FromArgb(5, 150, 105), "Catalog"),
        ("Categories", "Categories", DataIcons.Tag, Color.FromArgb(202, 138, 4), "Catalog"),
        ("Departments", "Departments", Icons.Home, Color.FromArgb(71, 85, 105), "Catalog"),
        ("Administrators", "Administrators", Icons.Shield, Color.FromArgb(30, 64, 175), "Administrators"),
    };

    public DataManagementPage() : base("Data management", "Every record in the central database, with import, export and history")
    {
        AddToolbarButton("Import data", DataIcons.Upload, () => { OpenPage("Import center"); return Task.CompletedTask; }, ButtonVariant.Primary);
        AddToolbarButton("Export data", DataIcons.Download, () => { OpenPage("Export center"); return Task.CompletedTask; });
        AddToolbarButton("Import history", Icons.History, () => { OpenPage("Import history"); return Task.CompletedTask; });
        AddToolbarButton("Subjects & categories", DataIcons.Tag, () => { OpenPage("Catalog"); return Task.CompletedTask; });

        var tiles = new TableLayoutPanel { ColumnCount = 4, RowCount = 2, Height = Theme.S(2 * 124), Margin = new Padding(0), BackColor = Theme.Background };
        for (int i = 0; i < 4; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        for (int i = 0; i < 2; i++) tiles.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(124)));

        for (int i = 0; i < Tiles.Length; i++)
        {
            var t = Tiles[i];
            var card = new StatCard(t.Title, t.Glyph, t.Accent) { Cursor = Cursors.Hand };
            card.Click += (_, _) => OpenPage(t.Page);
            card.Margin = new Padding(0, 0, i % 4 == 3 ? 0 : Theme.S(12), Theme.S(12));
            entityCards[t.Entity] = card;
            tiles.Controls.Add(card, i % 4, i / 4);
        }
        InsertAboveBody(tiles);

        // Import statistics sit in the heading of the recent-imports list.
        var heading = UiFactory.Row();
        heading.Dock = DockStyle.Top;
        heading.AutoSize = false;
        heading.Height = Theme.S(46);
        heading.BackColor = Theme.Surface;
        var headingTitle = new Label { Text = "Imports", Font = Theme.H3, ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(Theme.S(18), Theme.S(14), 0, 0) };
        heading.Controls.Add(headingTitle);
        heading.Controls.Add(importStats);
        var all = UiFactory.Link("View import history", () => OpenPage("Import history"));
        all.Margin = new Padding(Theme.S(16), Theme.S(17), 0, 0);
        heading.Controls.Add(all);
        recent = AddGrid();
        BodyCard.Controls.Add(heading);
        ImportBatchView.AddColumns(recent);
        recent.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && recent.Rows[e.RowIndex].DataBoundItem is ImportBatchView v)
                AsyncUi.Run(this, () => ImportDetailDialog.ShowAsync(FindForm(), v.Row.Id));
        };
    }

    protected override async Task LoadAsync()
    {
        var s = await ApiClient.Get<DataSummary>("api/data/summary") ?? throw new ApiException("No summary returned.");
        foreach (var e in s.Entities)
        {
            if (!entityCards.TryGetValue(e.Entity, out var card)) continue;
            string caption = e.Entity switch
            {
                "Exams" => $"{e.Active:N0} published",
                "Results" => $"{e.Active:N0} graded",
                "Subjects" or "Categories" or "Departments" => $"{e.Active:N0} in active use",
                _ => $"{e.Active:N0} active"
            };
            if (e.AddedLast7Days > 0) caption += $" · +{e.AddedLast7Days:N0} this week";
            card.SetValue(e.Total.ToString("N0"), caption);
        }
        importStats.Text = $"{s.ImportsTotal:N0} run ({s.ImportsLast7Days:N0} this week)   ·   {s.ImportedRecords:N0} records imported   ·   " +
                           $"{s.FailedImportRows:N0} failed rows   ·   {s.DuplicateImportRows:N0} duplicates skipped";
        recent.DataSource = s.RecentImports.Select(b => new ImportBatchView(b)).ToList();
        ReportStatus($"Connected to {ApiClient.BaseUrl}");
    }
}

// ====================================================================== Import center

public sealed class ImportCenterPage : AdminPage
{
    private readonly DataGridView recent;

    public ImportCenterPage() : base("Import center", "Bulk-import students and MCQs from Excel (.xlsx), CSV or JSON")
    {
        AddToolbarButton("Import questions", DataIcons.Upload, () => RunWizardAsync(ImportClient.Questions), ButtonVariant.Primary);
        AddToolbarButton("Import students", DataIcons.Upload, () => RunWizardAsync(ImportClient.Students), ButtonVariant.Primary);
        AddToolbarButton("Add one student", Icons.Add, AddStudentAsync);
        AddToolbarButton("Add one question", Icons.Add, AddQuestionAsync);
        AddToolbarButton("Import history", Icons.History, () => { OpenPage("Import history"); return Task.CompletedTask; });

        // One compact templates panel (a row per entity) above the recent imports.
        var templates = new CardPanel { Height = Theme.S(150), Margin = new Padding(0, 0, 0, Theme.S(16)), Padding = Theme.S(18, 12, 18, 8) };
        var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, BackColor = Color.Transparent };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.S(190)));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rows.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(52)));
        rows.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(52)));
        var title = UiFactory.Label("Templates — keep the header row; column order does not matter. The wizard explains every column.", Theme.Small, Theme.TextMuted);
        title.Margin = new Padding(0, 0, 0, Theme.S(6));
        rows.Controls.Add(title, 0, 0);
        rows.SetColumnSpan(title, 2);
        AddTemplateRow(rows, 1, ImportClient.Questions, "Question bank (MCQs)");
        AddTemplateRow(rows, 2, ImportClient.Students, "Students");
        templates.Controls.Add(rows);
        InsertAboveBody(templates);

        var heading = new Label { Text = "Recent imports (double-click for details)", Font = Theme.H3, ForeColor = Theme.Text, Dock = DockStyle.Top, Height = Theme.S(44), Padding = Theme.S(18, 14, 0, 0), BackColor = Theme.Surface };
        recent = AddGrid();
        BodyCard.Controls.Add(heading);
        ImportBatchView.AddColumns(recent);
        recent.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && recent.Rows[e.RowIndex].DataBoundItem is ImportBatchView v)
                AsyncUi.Run(this, () => ImportDetailDialog.ShowAsync(FindForm(), v.Row.Id));
        };
    }

    private void AddTemplateRow(TableLayoutPanel rows, int row, string entity, string title)
    {
        var label = UiFactory.Label(title, Theme.BodyStrong, Theme.Text);
        label.Anchor = AnchorStyles.Left;
        rows.Controls.Add(label, 0, row);
        var buttons = UiFactory.Row();
        buttons.Anchor = AnchorStyles.Left;
        void B(string text, FileFormat format, bool populated)
        {
            var b = new ThemedButton(text, ButtonVariant.Secondary) { IconGlyph = DataIcons.Download };
            b.Size = b.GetPreferredSize(Size.Empty);
            b.Margin = new Padding(0, 0, Theme.S(6), 0);
            b.Click += (_, _) => SaveTemplate(entity, format, populated);
            buttons.Controls.Add(b);
        }
        B("Excel", FileFormat.Excel, false);
        B("CSV", FileFormat.Csv, false);
        B("Sample .xlsx", FileFormat.Excel, true);
        B("Sample .json", FileFormat.Json, true);
        rows.Controls.Add(buttons, 1, row);
    }

    private void SaveTemplate(string entity, FileFormat format, bool populated)
    {
        var path = DataUi.AskSavePath(FindForm(), Templates.DefaultName(entity, format, populated), DataFile.Filter(format));
        if (path == null) return;
        try
        {
            Templates.Write(path, entity, format, populated);
            Notify($"Saved {path}. Fill it in (keep the header row), then press Import {entity.ToLowerInvariant()}.", BannerKind.Success);
        }
        catch (IOException ex)
        {
            Notify(ex.Message, BannerKind.Error);
        }
    }

    private async Task RunWizardAsync(string entity)
    {
        using var wizard = new ImportWizardForm(entity);
        wizard.ShowDialog(FindForm());
        if (wizard.ImportedAny) Notify("Import finished. The new records are available on every computer connected to this server.", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task AddStudentAsync()
    {
        using var dialog = new StudentEditorDialog(null);
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK) Notify("Student added.", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task AddQuestionAsync()
    {
        var subjects = await ApiClient.Get<List<string>>("api/questions/subjects") ?? new List<string>();
        using var dialog = new QuestionEditorDialog(null, subjects);
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK) Notify("Question added to the bank.", BannerKind.Success);
        await ReloadAsync();
    }

    protected override async Task LoadAsync()
    {
        var rows = await ApiClient.Get<List<ImportBatchRow>>("api/import/history?take=25") ?? new();
        recent.DataSource = rows.Select(b => new ImportBatchView(b)).ToList();
        ReportStatus($"{rows.Count:N0} recent import(s)");
    }
}

// ====================================================================== Import history

public sealed class ImportHistoryPage : AdminPage
{
    private readonly DataGridView grid;
    private readonly GridPager<ImportBatchView> pager;
    private readonly ThemedComboBox entityFilter = DataUi.Combo(150, "All imports", "Students", "Questions");
    private readonly ThemedComboBox statusFilter = DataUi.Combo(180, "Any status", "Completed", "Completed with errors", "Failed");
    private readonly ThemedTextBox search;
    private readonly ThemedButton btnDetails;
    private readonly ThemedButton btnReport;
    private List<ImportBatchRow> all = new();

    public ImportHistoryPage() : base("Import history", "Every file import: rows inserted, failed and skipped")
    {
        btnDetails = AddToolbarButton("View details", DataIcons.View, DetailsAsync, ButtonVariant.Primary);
        btnReport = AddToolbarButton("Download error report", DataIcons.Download, ReportAsync);
        AddToolbarButton("Export history", Icons.Export, ExportAsync);
        AddToolbarButton("Import center", DataIcons.Upload, () => { OpenPage("Import center"); return Task.CompletedTask; });

        entityFilter.SelectedIndexChanged += (_, _) => ApplyFilter();
        statusFilter.SelectedIndexChanged += (_, _) => ApplyFilter();
        ToolbarRight.Controls.Add(entityFilter);
        ToolbarRight.Controls.Add(statusFilter);
        search = AddSearchBox("Search file name or administrator", ApplyFilter, 260);

        grid = AddGrid();
        ImportBatchView.AddColumns(grid);
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) btnDetails.PerformClick(); };
        pager = new GridPager<ImportBatchView>(grid);
        BodyCard.Controls.Add(pager);
    }

    protected override async Task LoadAsync()
    {
        all = await ApiClient.Get<List<ImportBatchRow>>("api/import/history?take=5000") ?? new();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var entity = entityFilter.SelectedIndex > 0 ? entityFilter.SelectedItem as string : null;
        var status = statusFilter.SelectedIndex switch { 1 => "Completed", 2 => "CompletedWithErrors", 3 => "Failed", _ => null };
        var term = search.Text.Trim();
        var rows = all.Where(b => entity == null || b.EntityType == entity)
            .Where(b => status == null || b.Status == status)
            .Where(b => term.Length == 0 || b.FileName.Contains(term, StringComparison.OrdinalIgnoreCase) || b.Actor.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(b => new ImportBatchView(b)).ToList();
        pager.SetItems(rows, resetPage: true);
        ReportStatus($"{rows.Count:N0} of {all.Count:N0} import(s) · {rows.Sum(r => r.Row.InsertedRows):N0} records inserted");
        UpdateCommands();
    }

    protected override void UpdateCommands()
    {
        var v = Selected<ImportBatchView>(grid);
        btnDetails.Enabled = v != null;
        btnReport.Enabled = v != null && v.Row.SkippedRows > 0;
    }

    private async Task DetailsAsync()
    {
        var v = Selected<ImportBatchView>(grid);
        if (v != null) await ImportDetailDialog.ShowAsync(FindForm(), v.Row.Id);
    }

    private async Task ReportAsync()
    {
        var v = Selected<ImportBatchView>(grid);
        if (v == null) return;
        var detail = await ApiClient.Get<ImportBatchDetail>($"api/import/history/{v.Row.Id}") ?? throw new ApiException("Import not found.");
        ImportDetailDialog.SaveReport(FindForm(), detail);
    }

    private async Task ExportAsync()
    {
        var path = DataUi.AskSavePath(FindForm(), $"examcore-import-history-{DateTime.Now:yyyyMMdd}.xlsx", "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv|PDF report (*.pdf)|*.pdf");
        if (path == null) return;
        var table = await ExportClient.BuildAsync(ExportClient.ImportHistory, new ExportClient.Filters());
        DataFile.Write(path, ExportCenterPage.FormatFromPath(path), table);
        Notify($"Exported {table.Rows.Count:N0} import(s) to {path}.", BannerKind.Success);
    }
}

/// <summary>Display wrapper for an import batch.</summary>
public sealed class ImportBatchView
{
    public ImportBatchView(ImportBatchRow row) => Row = row;
    [Browsable(false)] public ImportBatchRow Row { get; }
    public int Id => Row.Id;
    public string Date => Row.AtUtc.ToLocalTime().ToString("dd MMM yyyy HH:mm");
    public string Entity => Row.EntityType;
    public string File => Row.FileName;
    public string Type => Row.FileType;
    public int Total => Row.TotalRows;
    public int Inserted => Row.InsertedRows;
    public int Failed => Row.FailedRows;
    public int Duplicates => Row.DuplicateRows;
    public int Skipped => Row.SkippedRows;
    public string StatusText => Row.Status switch { "CompletedWithErrors" => "Completed with errors", _ => Row.Status };
    public string Actor => Row.Actor;

    public static void AddColumns(DataGridView grid)
    {
        grid.Columns.AddRange(
            GridStyler.Column("ID", nameof(Id), 30, 50, right: true),
            GridStyler.Column("Date", nameof(Date), 110, 140),
            GridStyler.Column("Entity", nameof(Entity), 70, 90),
            GridStyler.Column("File", nameof(File), 170, 180),
            GridStyler.Column("Type", nameof(Type), 40, 60),
            GridStyler.Column("Total", nameof(Total), 45, right: true),
            GridStyler.Column("Inserted", nameof(Inserted), 55, right: true),
            GridStyler.Column("Invalid", nameof(Failed), 50, right: true),
            GridStyler.Column("Duplicates", nameof(Duplicates), 60, right: true),
            GridStyler.Column("Skipped", nameof(Skipped), 50, right: true),
            GridStyler.Column("Status", nameof(StatusText), 110, 165),
            GridStyler.Column("By", nameof(Actor), 70, 90));
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not ImportBatchView v) return;
            var name = grid.Columns[e.ColumnIndex].Name;
            if (name == nameof(StatusText))
                e.CellStyle!.ForeColor = v.Row.Status switch { "Completed" => Theme.Success, "Failed" => Theme.Danger, _ => Theme.Warning };
            else if (name == nameof(Failed) && v.Row.FailedRows > 0) e.CellStyle!.ForeColor = Theme.Danger;
            else if (name == nameof(Duplicates) && v.Row.DuplicateRows > 0) e.CellStyle!.ForeColor = Theme.Warning;
        };
    }
}

/// <summary>Details of one import: counts, message and every row that was not imported.</summary>
public sealed class ImportDetailDialog : Form
{
    private readonly ImportBatchDetail detail;

    private ImportDetailDialog(ImportBatchDetail detail)
    {
        this.detail = detail;
        var b = detail.Batch;
        Theme.ApplyWindowDefaults(this);
        Text = $"Import #{b.Id}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(Theme.S(960), Theme.S(600));
        MinimumSize = new Size(Theme.S(700), Theme.S(420));
        ShowInTaskbar = false;
        MinimizeBox = false;
        BackColor = Theme.Surface;
        Padding = Theme.S(24, 18, 24, 16);

        var info = new Label
        {
            Dock = DockStyle.Top, AutoSize = false, Height = Theme.S(86), Font = Theme.Body, ForeColor = Theme.TextSecondary,
            Text = $"{b.FileName} ({b.FileType}) · {b.EntityType} · {b.AtUtc.ToLocalTime():dd MMM yyyy HH:mm} · by {b.Actor}\n" +
                   $"Total rows {b.TotalRows:N0} · inserted {b.InsertedRows:N0} · invalid {b.FailedRows:N0} · duplicates {b.DuplicateRows:N0} · skipped {b.SkippedRows:N0}\n" +
                   $"Status: {(b.Status == "CompletedWithErrors" ? "Completed with errors" : b.Status)} — {b.Message}",
            UseMnemonic = false
        };
        var title = new Label { Dock = DockStyle.Top, Height = Theme.S(34), Text = $"Import #{b.Id}", Font = Theme.H2, ForeColor = Theme.Text };

        var grid = GridStyler.Create();
        grid.Columns.AddRange(
            GridStyler.Column("Row", nameof(ImportRowResultItem.RowNumber), 25, 55, right: true),
            GridStyler.Column("Status", nameof(ImportRowResultItem.Status), 40, 90),
            GridStyler.Column("Record", nameof(ImportRowResultItem.Summary), 120, 150),
            new DataGridViewTextBoxColumn { HeaderText = "Problems", Name = "Problems", FillWeight = 260, MinimumWidth = Theme.S(260), DefaultCellStyle = { WrapMode = DataGridViewTriState.True } });
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells;
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not ImportRowResultItem r) return;
            if (grid.Columns[e.ColumnIndex].Name == "Problems") { e.Value = string.Join(" ", r.Messages); e.FormattingApplied = true; }
            else if (grid.Columns[e.ColumnIndex].Name == nameof(ImportRowResultItem.Status)) e.CellStyle!.ForeColor = r.Status == "Invalid" ? Theme.Danger : Theme.Warning;
        };
        grid.DataSource = detail.Errors.OrderBy(r => r.RowNumber).ToList();
        var card = new CardPanel { Dock = DockStyle.Fill, Padding = Theme.S(1, 1, 1, 1) };
        card.Controls.Add(grid);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Theme.S(52), FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, Theme.S(10), 0, 0), BackColor = Theme.Surface };
        var close = new ThemedButton("Close", ButtonVariant.Secondary) { DialogResult = DialogResult.OK };
        var report = new ThemedButton("Download error report") { IconGlyph = DataIcons.Download, Enabled = detail.Errors.Count > 0 };
        foreach (var x in new[] { close, report }) { x.Size = x.GetPreferredSize(Size.Empty); x.Margin = new Padding(Theme.S(8), 0, 0, 0); buttons.Controls.Add(x); }
        report.Click += (_, _) => SaveReport(this, detail);
        CancelButton = close;

        Controls.Add(card);
        Controls.Add(info);
        Controls.Add(title);
        Controls.Add(buttons);
    }

    public static async Task ShowAsync(IWin32Window? owner, int id)
    {
        var detail = await ApiClient.Get<ImportBatchDetail>($"api/import/history/{id}") ?? throw new ApiException("Import not found.");
        using var dialog = new ImportDetailDialog(detail);
        dialog.ShowDialog(owner);
    }

    public static void SaveReport(IWin32Window? owner, ImportBatchDetail detail)
    {
        if (detail.Errors.Count == 0)
        {
            Dialogs.Info(owner, "Every row of this import was inserted — there is nothing to report.", "Error report");
            return;
        }
        var path = DataUi.AskSavePath(owner, $"import-{detail.Batch.Id}-errors.xlsx", "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv");
        if (path == null) return;
        try
        {
            DataFile.Write(path, ExportCenterPage.FormatFromPath(path),
                ImportClient.ErrorReport($"Import {detail.Batch.Id} errors", detail.Errors));
            Dialogs.Info(owner, $"Saved {DataUi.Plural(detail.Errors.Count, "row", "rows")} to {path}.", "Error report");
        }
        catch (IOException ex)
        {
            Dialogs.Error(owner, ex.Message, "Could not save the file");
        }
    }
}

// ====================================================================== Export center

public sealed class ExportCenterPage : AdminPage
{
    private readonly ThemedComboBox dataset = DataUi.Combo(240, ExportClient.Datasets);
    private readonly ThemedComboBox format = DataUi.Combo(150, "Excel (.xlsx)", "CSV (.csv)", "JSON (.json)", "PDF report (.pdf)");
    private readonly ThemedTextBox search;
    private readonly ThemedComboBox subject = DataUi.Combo(170, "Any subject");
    private readonly ThemedComboBox category = DataUi.Combo(150, "Any category");
    private readonly ThemedComboBox difficulty = DataUi.Combo(140, "Any difficulty", "Basic", "Intermediate", "Advanced");
    private readonly ThemedComboBox department = DataUi.Combo(170, "Any department");
    private readonly ThemedComboBox status = DataUi.Combo(120, "Any status", "Active", "Inactive");
    private readonly ThemedComboBox exam = DataUi.Combo(200, "All exams");
    private readonly ThemedTextBox roll = new() { PlaceholderText = "Student roll number", Width = Theme.S(170), Margin = new Padding(0, 0, Theme.S(10), Theme.S(4)) };
    private readonly CheckBox voided = new() { Text = "Include voided", AutoSize = true, Font = Theme.Small, ForeColor = Theme.TextSecondary, Margin = new Padding(Theme.S(4), Theme.S(10), Theme.S(12), 0) };
    private readonly (CheckBox Check, DateTimePicker Picker) from;
    private readonly (CheckBox Check, DateTimePicker Picker) to;
    private readonly DataGridView grid;
    private readonly GridPager<ExportRow> pager;
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 400 };
    private DataFile.Table? current;
    private CatalogData? catalog;
    private List<ExamRow> exams = new();
    private bool suppress;

    public ExportCenterPage() : base("Export center", "Export records to Excel, CSV, JSON or a PDF report. Passwords and access codes are never exported.")
    {
        AddToolbarButton("Export", DataIcons.Download, ExportAsync, ButtonVariant.Primary);
        Toolbar.Controls.Add(new Label { Text = "Data:", AutoSize = true, Font = Theme.Small, ForeColor = Theme.TextSecondary, Margin = new Padding(Theme.S(8), Theme.S(10), Theme.S(4), 0) });
        Toolbar.Controls.Add(dataset);
        Toolbar.Controls.Add(new Label { Text = "Format:", AutoSize = true, Font = Theme.Small, ForeColor = Theme.TextSecondary, Margin = new Padding(Theme.S(4), Theme.S(10), Theme.S(4), 0) });
        Toolbar.Controls.Add(format);

        search = AddSearchBox("Search", Changed, 200);
        from = DataUi.DateFilter("From", Changed);
        to = DataUi.DateFilter("To", Changed);
        foreach (var c in new Control[] { subject, category, difficulty, department, status, exam, roll, voided, from.Check, from.Picker, to.Check, to.Picker })
            ToolbarRight.Controls.Add(c);
        foreach (var combo in new[] { subject, category, difficulty, department, status, exam })
            combo.SelectedIndexChanged += (_, _) => Changed();
        subject.SelectedIndexChanged += (_, _) => FillCategories();
        roll.TextChanged += (_, _) => Changed();
        voided.CheckedChanged += (_, _) => Changed();
        dataset.SelectedIndexChanged += (_, _) => { UpdateFilterVisibility(); Changed(); };

        grid = AddGrid();
        grid.AutoGenerateColumns = false;
        pager = new GridPager<ExportRow>(grid);
        BodyCard.Controls.Add(pager);

        refresh.Tick += (_, _) => { refresh.Stop(); AsyncUi.Run(this, RefreshPreviewAsync, "Export"); };
        Disposed += (_, _) => refresh.Dispose();
        UpdateFilterVisibility();
    }

    /// <summary>Opens the page with a dataset and selected record ids (e.g. "export selected students").</summary>
    public IReadOnlyCollection<int>? SelectedIds { get; set; }

    private string Dataset => dataset.SelectedItem as string ?? ExportClient.Students;

    private void UpdateFilterVisibility()
    {
        var d = Dataset;
        bool results = d is ExportClient.Results or ExportClient.StudentResults or ExportClient.ExamReport;
        search.Visible = d is not (ExportClient.ExamReport or ExportClient.Catalog or ExportClient.Administrators or ExportClient.ImportHistory);
        subject.Visible = d is ExportClient.Questions or ExportClient.Exams;
        category.Visible = difficulty.Visible = d == ExportClient.Questions;
        department.Visible = d == ExportClient.Students;
        status.Visible = d is ExportClient.Students or ExportClient.Questions;
        exam.Visible = results;
        roll.Visible = d == ExportClient.StudentResults;
        voided.Visible = results;
        bool dates = d is not (ExportClient.Catalog or ExportClient.Administrators);
        from.Check.Visible = from.Picker.Visible = to.Check.Visible = to.Picker.Visible = dates;
        from.Check.Text = results ? "Started from" : d is ExportClient.Students or ExportClient.Questions or ExportClient.Exams ? "Created from" : "From";
    }

    private void Changed()
    {
        if (suppress) return;
        refresh.Stop();
        refresh.Start();
    }

    protected override async Task LoadAsync()
    {
        catalog = await ApiClient.Get<CatalogData>("api/data/catalog");
        exams = await ApiClient.Get<List<ExamRow>>("api/exams") ?? new();
        suppress = true;
        try
        {
            Refill(subject, "Any subject", catalog?.Subjects.Select(s => s.Name).Where(n => n != "(none)") ?? Enumerable.Empty<string>());
            Refill(department, "Any department", catalog?.Departments.Select(s => s.Name).Where(n => n != "(none)") ?? Enumerable.Empty<string>());
            var keep = exam.SelectedItem as string;
            exam.Items.Clear();
            exam.Items.Add("All exams");
            foreach (var e in exams) exam.Items.Add($"#{e.Id} {e.Title}");
            exam.SelectedItem = keep != null && exam.Items.Contains(keep) ? keep : "All exams";
            FillCategories();
        }
        finally { suppress = false; }
        await RefreshPreviewAsync();
    }

    private static void Refill(ThemedComboBox combo, string any, IEnumerable<string> items)
    {
        var keep = combo.SelectedItem as string;
        combo.BeginUpdate();
        combo.Items.Clear();
        combo.Items.Add(any);
        foreach (var i in items.Distinct().OrderBy(x => x)) combo.Items.Add(i);
        combo.SelectedItem = keep != null && combo.Items.Contains(keep) ? keep : any;
        combo.EndUpdate();
    }

    private void FillCategories()
    {
        var s = subject.SelectedIndex > 0 ? subject.SelectedItem as string : null;
        var names = catalog?.Categories.Where(c => s == null || c.Parent == s).Select(c => c.Name).Where(n => n != "(none)") ?? Enumerable.Empty<string>();
        bool was = suppress;
        suppress = true;
        Refill(category, "Any category", names);
        suppress = was;
    }

    private ExportClient.Filters CurrentFilters()
    {
        string? Pick(ThemedComboBox c) => c.Visible && c.SelectedIndex > 0 ? c.SelectedItem as string : null;
        int? examId = null;
        if (exam.Visible && exam.SelectedIndex > 0) examId = exams[exam.SelectedIndex - 1].Id;
        return new ExportClient.Filters
        {
            Search = search.Visible ? search.Text.Trim() : null,
            Subject = Pick(subject),
            Category = Pick(category),
            Difficulty = Pick(difficulty),
            Department = Pick(department),
            Status = Pick(status),
            ExamId = examId,
            RollNumber = roll.Visible ? roll.Text.Trim() : null,
            FromLocal = from.Check.Visible ? from.Value() : null,
            ToLocal = to.Check.Visible ? to.Value() : null,
            IncludeVoided = voided.Visible && voided.Checked,
            SelectedIds = Dataset is ExportClient.Students or ExportClient.Questions ? SelectedIds : null
        };
    }

    private async Task RefreshPreviewAsync()
    {
        if (Dataset == ExportClient.StudentResults && string.IsNullOrWhiteSpace(roll.Text))
        {
            current = null;
            ShowTable(null);
            ReportStatus("Enter a roll number to export that student's results.");
            return;
        }
        try
        {
            current = await ExportClient.BuildAsync(Dataset, CurrentFilters());
        }
        catch (ApiException ex)
        {
            current = null;
            ShowTable(null);
            PageBanner.Show(ex.Message, BannerKind.Error);
            return;
        }
        ShowTable(current);
        var sel = SelectedIds is { Count: > 0 } && Dataset is ExportClient.Students or ExportClient.Questions ? $" (only the {SelectedIds.Count:N0} selected record(s))" : "";
        ReportStatus($"{current.Rows.Count:N0} record(s) will be exported{sel}");
    }

    private void ShowTable(DataFile.Table? table)
    {
        grid.DataSource = null;
        grid.Columns.Clear();
        if (table == null) { pager.SetItems(Array.Empty<ExportRow>(), true); return; }
        for (int i = 0; i < table.Headers.Count; i++)
        {
            var col = new DataGridViewTextBoxColumn
            {
                HeaderText = table.Headers[i],
                Name = "c" + i,
                FillWeight = 100,
                MinimumWidth = Math.Max(Theme.S(70), TextRenderer.MeasureText(table.Headers[i], Theme.SmallStrong).Width + Theme.S(24)),
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
            grid.Columns.Add(col);
        }
        grid.CellFormatting -= FormatCell;
        grid.CellFormatting += FormatCell;
        pager.SetItems(table.Rows.Select(r => new ExportRow(r)).ToList(), resetPage: true);
    }

    private void FormatCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not ExportRow r) return;
        e.Value = e.ColumnIndex < r.Cells.Length ? DataFile.CellText(r.Cells[e.ColumnIndex]) : "";
        e.FormattingApplied = true;
    }

    public static FileFormat FormatFromPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".csv" => FileFormat.Csv,
        ".json" => FileFormat.Json,
        ".pdf" => FileFormat.Pdf,
        _ => FileFormat.Excel
    };

    private async Task ExportAsync()
    {
        if (current == null) await RefreshPreviewAsync();
        if (current == null) return;
        if (current.Rows.Count == 0)
        {
            Dialogs.Info(FindForm(), "There are no records to export with the current filters.", "Export");
            return;
        }
        var fmt = (FileFormat)format.SelectedIndex;
        var safe = string.Concat(Dataset.ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')).Trim('-');
        var path = DataUi.AskSavePath(FindForm(), $"examcore-{safe}-{DateTime.Now:yyyyMMdd-HHmm}{DataFile.Extension(fmt)}", DataFile.Filter(fmt));
        if (path == null) return;

        var table = current;
        await Task.Run(() => DataFile.Write(path, fmt, table));
        Notify($"Exported {table.Rows.Count:N0} record(s) to {path}.", BannerKind.Success);
    }

    public sealed class ExportRow
    {
        public ExportRow(object?[] cells) => Cells = cells;
        [Browsable(false)] public object?[] Cells { get; }
    }
}

// ====================================================================== Catalog (subjects, categories, difficulty levels, departments, classes)

public sealed class CatalogPage : AdminPage
{
    private static readonly string[] Kinds = { "Subjects", "Categories", "Difficulty levels", "Departments", "Classes" };
    private readonly ThemedComboBox kind = DataUi.Combo(200, Kinds);
    private readonly ThemedTextBox search;
    private readonly DataGridView grid;
    private readonly ThemedButton btnRename;
    private readonly ThemedButton btnOpen;
    private readonly ThemedButton btnDifficulty;
    private CatalogData? data;

    public CatalogPage() : base("Catalog", "Subjects, categories, difficulty levels, departments and classes used by your records")
    {
        btnRename = AddToolbarButton("Rename / merge", DataIcons.Rename, RenameAsync, ButtonVariant.Primary);
        btnDifficulty = AddToolbarButton("Set difficulty", DataIcons.Tag, SetDifficultyAsync);
        btnOpen = AddToolbarButton("View records", DataIcons.View, () => { OpenPage(KindIndex is 3 or 4 ? "Students" : "Question bank"); return Task.CompletedTask; });
        AddToolbarButton("Export", Icons.Export, ExportAsync);
        AddToolbarButton("Add questions", Icons.Add, () => { OpenPage("Question bank"); return Task.CompletedTask; });

        kind.SelectedIndexChanged += (_, _) => ShowItems();
        ToolbarRight.Controls.Add(kind);
        search = AddSearchBox("Search names", ShowItems, 240);

        grid = AddGrid();
        grid.MultiSelect = true;
        grid.Columns.AddRange(
            GridStyler.Column("Name", nameof(CatalogView.Name), 200),
            GridStyler.Column("Subject", nameof(CatalogView.Parent), 160),
            GridStyler.Column("Records", nameof(CatalogView.Total), 60, right: true),
            GridStyler.Column("Active", nameof(CatalogView.Active), 60, right: true),
            GridStyler.Column("Used by exams", nameof(CatalogView.Exams), 70, right: true));
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && btnRename.Enabled) btnRename.PerformClick(); };
    }

    private int KindIndex => Math.Max(0, kind.SelectedIndex);

    protected override async Task LoadAsync()
    {
        data = await ApiClient.Get<CatalogData>("api/data/catalog");
        ShowItems();
    }

    private void ShowItems()
    {
        if (data == null) return;
        var items = KindIndex switch
        {
            0 => data.Subjects,
            1 => data.Categories,
            2 => data.Difficulties,
            3 => data.Departments,
            _ => data.Classes
        };
        var term = search.Text.Trim();
        var rows = items.Where(i => term.Length == 0 || i.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || i.Parent.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(i => new CatalogView(i)).ToList();
        grid.DataSource = rows;
        grid.Columns[nameof(CatalogView.Parent)]!.Visible = KindIndex == 1;
        grid.Columns[nameof(CatalogView.Exams)]!.Visible = KindIndex is 0 or 2;
        ReportStatus(KindIndex == 2
            ? "Difficulty levels are fixed (Basic, Intermediate, Advanced); imports also accept Easy, Normal and Hard."
            : $"{rows.Count:N0} {Kinds[KindIndex].ToLowerInvariant()} · {rows.Sum(r => r.Total):N0} record(s)");
        UpdateCommands();
    }

    protected override void UpdateCommands()
    {
        var selection = DataUi.SelectedItems<CatalogView>(grid);
        btnRename.Enabled = Selected<CatalogView>(grid) != null && selection.Count <= 1 && KindIndex != 2;
        btnOpen.Enabled = true;
        // Difficulty is set per category (all questions in the selected categories).
        btnDifficulty.Visible = KindIndex == 1;
        btnDifficulty.Enabled = KindIndex == 1 && selection.Count > 0;
        btnDifficulty.Text = selection.Count > 1 ? $"Set difficulty ({selection.Count})" : "Set difficulty";
        btnDifficulty.Size = btnDifficulty.GetPreferredSize(Size.Empty);
    }

    /// <summary>Sets the difficulty of every question in the selected categories (through the API, one transaction per subject).</summary>
    private async Task SetDifficultyAsync()
    {
        var selection = DataUi.SelectedItems<CatalogView>(grid);
        if (KindIndex != 1 || selection.Count == 0) return;
        int total = selection.Sum(c => c.Total);
        using var dialog = new DifficultyDialog(selection.Count, total, string.Join(", ", selection.Take(4).Select(c => c.Name)) + (selection.Count > 4 ? ", …" : ""));
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || dialog.Level == null) return;

        int changed = 0, matched = 0;
        foreach (var group in selection.GroupBy(c => c.Parent))
        {
            var r = await ApiClient.Post<BulkResult>("api/questions/bulk/difficulty",
                new { difficulty = dialog.Level, subject = group.Key, categories = group.Select(c => c.Name).ToList() });
            changed += r?.Updated ?? 0;
            matched += r?.Requested ?? 0;
        }
        Notify($"{DataUi.Plural(changed, "question", "questions")} set to {dialog.Level} ({matched - changed:N0} already were).", BannerKind.Success);
        await ReloadAsync();
    }

    private async Task RenameAsync()
    {
        var item = Selected<CatalogView>(grid);
        if (item == null || KindIndex == 2) return;
        var k = KindIndex switch { 0 => "Subject", 1 => "Category", 3 => "Department", _ => "Class" };
        var existing = (KindIndex switch { 0 => data!.Subjects, 1 => data!.Categories.Where(c => c.Parent == item.Item.Parent).ToList(), 3 => data!.Departments, _ => data!.Classes })
            .Select(i => i.Name).Where(n => n != item.Name && n != "(none)");
        using var dialog = new CatalogRenameDialog(k, item.Item, existing);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || dialog.Result == null) return;
        var r = dialog.Result;
        Notify($"Renamed \"{item.Name}\" to \"{dialog.NewName}\": {DataUi.Plural(r.RecordsUpdated, "record", "records")} updated" +
               (r.ExamsUpdated > 0 ? $", {DataUi.Plural(r.ExamsUpdated, "exam", "exams")} now draw from the new name." : "."), BannerKind.Success);
        await ReloadAsync();
    }

    private async Task ExportAsync()
    {
        var path = DataUi.AskSavePath(FindForm(), $"examcore-catalog-{DateTime.Now:yyyyMMdd}.xlsx", "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv|PDF report (*.pdf)|*.pdf");
        if (path == null) return;
        var table = await ExportClient.BuildAsync(ExportClient.Catalog, new ExportClient.Filters());
        DataFile.Write(path, ExportCenterPage.FormatFromPath(path), table);
        Notify($"Exported the catalog to {path}.", BannerKind.Success);
    }

    private sealed class CatalogView
    {
        public CatalogView(CatalogItem item) => Item = item;
        [Browsable(false)] public CatalogItem Item { get; }
        public string Name => Item.Name;
        public string Parent => Item.Parent;
        public int Total => Item.Total;
        public int Active => Item.Active;
        public int Exams => Item.UsedByExams;
    }
}

public sealed class CatalogRenameDialog : EditorDialog
{
    private readonly string kind;
    private readonly CatalogItem item;
    private readonly ThemedTextBox name;
    public CatalogRenameResult? Result { get; private set; }
    public string NewName => name.Text.Trim();

    public CatalogRenameDialog(string kind, CatalogItem item, IEnumerable<string> existing)
        : base($"Rename {kind.ToLowerInvariant()}",
               $"\"{item.Name}\" is used by {DataUi.Plural(item.Total, "record", "records")}" + (item.UsedByExams > 0 ? $" and {DataUi.Plural(item.UsedByExams, "exam", "exams")}" : "") +
               ". Every one of them is updated. Choosing a name that already exists merges the two.")
    {
        this.kind = kind;
        this.item = item;
        name = AddField("New name *", new ThemedTextBox { Text = item.Name == "(none)" ? "" : item.Name, MaxLength = 100 },
            "Suggestions show the names already in use (pick one to merge).");
        name.TextBox.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        name.TextBox.AutoCompleteSource = AutoCompleteSource.CustomSource;
        name.TextBox.AutoCompleteCustomSource.AddRange(existing.ToArray());
        SaveButton.Text = "Rename";
    }

    protected override string? ValidateInput()
    {
        var error = Required((name, "New name"));
        if (error != null) return error;
        if (NewName == item.Name) return "Enter a different name.";
        return null;
    }

    protected override async Task SaveAsync()
    {
        Result = await ApiClient.Post<CatalogRenameResult>("api/data/catalog/rename",
            new { kind, from = item.Name, to = NewName, subject = kind == "Category" ? item.Parent : null });
    }
}

/// <summary>Choose Basic / Intermediate / Advanced for the questions in the selected categories.</summary>
public sealed class DifficultyDialog : EditorDialog
{
    private readonly ThemedComboBox level;
    public string? Level { get; private set; }

    public DifficultyDialog(int categories, int questions, string names)
        : base("Set difficulty",
               $"{DataUi.Plural(questions, "question", "questions")} in {DataUi.Plural(categories, "category", "categories")} ({names}) will get this difficulty. " +
               "Attempts already started are not affected; exams that filter by difficulty use the new level for students who start afterwards.", 460)
    {
        level = AddField("Difficulty *", new ThemedComboBox());
        level.Items.AddRange(new object[] { "Basic", "Intermediate", "Advanced" });
        level.SelectedIndex = 0;
        SaveButton.Text = "Apply";
    }

    protected override string? ValidateInput() => level.SelectedItem == null ? "Choose a difficulty." : null;

    protected override Task SaveAsync()
    {
        Level = level.SelectedItem as string;
        return Task.CompletedTask;
    }
}
