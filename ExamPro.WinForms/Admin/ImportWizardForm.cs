using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Files;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms.Admin;

/// <summary>
/// Import wizard: 1 Select file → 2 Analyze → 3 Validate → 4 Preview → 5 Import → 6 Results.
/// The file is read on a background thread; the server validates every row and inserts the valid
/// ones in a single transaction. Nothing is saved before the administrator confirms the preview.
/// </summary>
public sealed class ImportWizardForm : Form
{
    private const int StepSelect = 0, StepAnalyze = 1, StepValidate = 2, StepPreview = 3, StepImport = 4, StepResults = 5;
    private const string ColIndex = "_index", ColEdited = "_edited", ColRow = "Row", ColStatus = "Status", ColProblems = "Problems";
    private const string StatusSkippedByYou = "Skipped by you";

    private readonly StepIndicator steps = new("Select file", "Analyze file", "Validate data", "Preview records", "Import records", "Results");
    private readonly Panel host = new() { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = Theme.S(28, 16, 28, 8) };
    private readonly Panel[] stages = new Panel[6];
    private readonly ThemedButton btnBack = new("Back", ButtonVariant.Secondary) { IconGlyph = Icons.Back };
    private readonly ThemedButton btnNext = new("Next") { IconGlyph = Icons.Forward };
    private readonly ThemedButton btnCancel = new("Cancel", ButtonVariant.Secondary);
    private readonly Label footerStatus = new() { AutoSize = true, Font = Theme.Small, ForeColor = Theme.TextMuted, Anchor = AnchorStyles.Left };

    // Stage 1
    private readonly RadioButton rbStudents = new() { Text = "Students", AutoSize = true, Font = Theme.H3, Cursor = Cursors.Hand };
    private readonly RadioButton rbQuestions = new() { Text = "Questions (MCQ question bank)", AutoSize = true, Font = Theme.H3, Cursor = Cursors.Hand };
    private readonly ThemedTextBox txtFile = new() { ReadOnly = true, PlaceholderText = "Choose an .xlsx, .csv or .json file" };
    private readonly Label lblColumns = new() { AutoSize = true, Font = Theme.Small, ForeColor = Theme.TextMuted, MaximumSize = new Size(Theme.S(900), 0) };

    // Busy stages
    private readonly Spinner spinner = new(44);
    private readonly Label busyTitle = new() { AutoSize = true, Font = Theme.H2, ForeColor = Theme.Text };
    private readonly Label busyDetail = new() { AutoSize = true, Font = Theme.Body, ForeColor = Theme.TextMuted, MaximumSize = new Size(Theme.S(700), 0) };
    private readonly ProgressBar busyBar = new() { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30, Width = Theme.S(420), Height = Theme.S(8) };

    // Preview
    private readonly StatCard cTotal = new("Rows detected", Icons.Library, Theme.Primary);
    private readonly StatCard cValid = new("Valid", Icons.Accept, Theme.Success);
    private readonly StatCard cInvalid = new("Invalid", DataIcons.Error, Theme.Danger);
    private readonly StatCard cDuplicate = new("Duplicates", Icons.Copy, Theme.Warning);
    private readonly StatCard cInsert = new("Will be inserted", Icons.Add, Theme.Success);
    private readonly StatCard cSkip = new("Will be skipped", Icons.Block, Theme.TextMuted);
    private readonly StatusBanner previewBanner = new() { Dock = DockStyle.Top };
    private readonly ThemedComboBox previewFilter = DataUi.Combo(200, "All rows", "Valid rows", "Invalid rows", "Duplicate rows", "Rows that will be skipped", "Edited rows");
    private readonly ThemedTextBox previewSearch = new() { PlaceholderText = "Search in rows", Width = Theme.S(220), Margin = new Padding(0, 0, Theme.S(10), Theme.S(4)) };
    private readonly DataGridView previewGrid = GridStyler.Create();
    private readonly ThemedButton btnRevalidate = new("Re-validate", ButtonVariant.Secondary) { IconGlyph = Icons.Refresh };

    // Results
    private readonly StatCard rInserted = new("Inserted", Icons.Accept, Theme.Success);
    private readonly StatCard rInvalid = new("Invalid (skipped)", DataIcons.Error, Theme.Danger);
    private readonly StatCard rDuplicate = new("Duplicates (skipped)", Icons.Copy, Theme.Warning);
    private readonly StatCard rTotal = new("Rows processed", Icons.Library, Theme.Primary);
    private readonly StatusBanner resultBanner = new() { Dock = DockStyle.Top };
    private readonly DataGridView resultGrid = GridStyler.Create();

    private string entity;
    private string? filePath;
    private TabularData? data;
    private ImportPreview? preview;
    private ImportResult? result;
    private DataTable? table;
    private readonly HashSet<int> excluded = new();
    private bool dirty;
    private bool busy;
    private int generation;

    public ImportWizardForm(string entity = ImportClient.Questions)
    {
        this.entity = entity;
        Theme.ApplyWindowDefaults(this);
        Text = "Import Center";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(Theme.S(1180), Theme.S(780));
        MinimumSize = new Size(Theme.S(940), Theme.S(640));
        ShowInTaskbar = false;
        MinimizeBox = false;
        BackColor = Theme.Surface;

        var header = new Panel { Dock = DockStyle.Top, Height = Theme.S(70), BackColor = Theme.Surface, Padding = Theme.S(28, 16, 28, 0) };
        header.Controls.Add(new Label { Text = "Bulk-import from Excel, CSV or JSON. Every row is validated and previewed before anything is saved.", Dock = DockStyle.Top, Height = Theme.S(22), Font = Theme.Small, ForeColor = Theme.TextMuted });
        header.Controls.Add(new Label { Text = "Import Center", Dock = DockStyle.Top, Height = Theme.S(30), Font = Theme.H1, ForeColor = Theme.Text });

        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = Theme.S(64), ColumnCount = 2, BackColor = Theme.SurfaceAlt, Padding = Theme.S(28, 12, 28, 12) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(footerStatus, 0, 0);
        var buttons = UiFactory.Row();
        foreach (var b in new[] { btnCancel, btnBack, btnNext })
        {
            b.Size = new Size(Math.Max(Theme.S(110), b.GetPreferredSize(Size.Empty).Width), Theme.S(Theme.ControlHeight));
            b.Margin = new Padding(Theme.S(8), 0, 0, 0);
            buttons.Controls.Add(b);
        }
        footer.Controls.Add(buttons, 1, 0);

        for (int i = 0; i < stages.Length; i++) stages[i] = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Visible = false };
        BuildSelectStage(stages[StepSelect]);
        var busyPanel = BuildBusyStage();
        stages[StepAnalyze] = stages[StepValidate] = stages[StepImport] = busyPanel;
        BuildPreviewStage(stages[StepPreview]);
        BuildResultStage(stages[StepResults]);
        foreach (var p in stages.Distinct()) host.Controls.Add(p);

        Controls.Add(host);
        Controls.Add(new Divider { Dock = DockStyle.Top });
        Controls.Add(steps);
        Controls.Add(header);
        Controls.Add(footer);

        btnCancel.Click += (_, _) => Close();
        btnBack.Click += (_, _) => GoBack();
        btnNext.Click += (_, _) => AsyncUi.Run(this, NextAsync, "Import");
        FormClosing += (_, e) =>
        {
            if (busy && steps.Current == StepImport)
            {
                Dialogs.Warning(this, "The import is being saved. Please wait for it to finish.", "Import Center");
                e.Cancel = true;
            }
        };

        ShowStage(StepSelect);
    }

    /// <summary>Developer screenshots: analyze and validate a file without the Browse dialog.</summary>
    internal Task OpenFileForTestAsync(string path)
    {
        filePath = path;
        txtFile.Text = path;
        return AnalyzeAndValidateAsync();
    }

    /// <summary>True when at least one record was inserted (callers reload their lists).</summary>
    public bool ImportedAny => result?.InsertedRows > 0;

    // ================================================================== stage builders

    private void BuildSelectStage(Panel panel)
    {
        var stack = UiFactory.Stack(Theme.S(900));
        stack.AutoScroll = true;
        stack.Dock = DockStyle.Fill;

        stack.AddRow(UiFactory.Label("1. What are you importing?", Theme.H2, Theme.Text)).Margin = new Padding(0, 0, 0, Theme.S(8));
        var kinds = UiFactory.Row();
        rbStudents.Margin = new Padding(0, 0, Theme.S(36), 0);
        kinds.Controls.Add(rbStudents);
        kinds.Controls.Add(rbQuestions);
        stack.AddRow(kinds).Margin = new Padding(0, 0, 0, Theme.S(4));
        stack.AddRow(UiFactory.Paragraph(
            "Students: roll number and full name are required; email, class, department and status are optional.\n" +
            "Questions: question text, four options and the correct answer are required; subject, category, difficulty and explanation are optional.",
            Theme.Small, Theme.TextMuted, Theme.S(880))).Margin = new Padding(0, 0, 0, Theme.S(20));

        stack.AddRow(UiFactory.Label("2. Choose the file", Theme.H2, Theme.Text)).Margin = new Padding(0, 0, 0, Theme.S(8));
        var fileRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Width = Theme.S(880), Margin = new Padding(0), BackColor = Color.Transparent };
        fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        txtFile.Dock = DockStyle.Fill;
        txtFile.Margin = new Padding(0, 0, Theme.S(8), 0);
        var browse = new ThemedButton("Browse…") { IconGlyph = DataIcons.Document };
        browse.Size = browse.GetPreferredSize(Size.Empty);
        browse.Margin = new Padding(0);
        browse.Click += (_, _) => Browse();
        fileRow.Controls.Add(txtFile, 0, 0);
        fileRow.Controls.Add(browse, 1, 0);
        stack.AddRow(fileRow);
        stack.AddRow(lblColumns).Margin = new Padding(0, Theme.S(6), 0, Theme.S(4));
        stack.AddRow(UiFactory.Paragraph(
            "Supported: Excel workbook (.xlsx, first worksheet), CSV (.csv, UTF-8 or ANSI) and JSON (.json, an array of records). " +
            "The first row must contain the column names; column order does not matter. Old .xls workbooks must be saved as .xlsx first. " +
            "SQL scripts are not accepted: running SQL from a file could damage the database, so use one of these formats instead.",
            Theme.Small, Theme.TextMuted, Theme.S(880))).Margin = new Padding(0, 0, 0, Theme.S(20));

        stack.AddRow(UiFactory.Label("Templates", Theme.H2, Theme.Text)).Margin = new Padding(0, 0, 0, Theme.S(6));
        stack.AddRow(UiFactory.Paragraph("Start from a template so the columns are named correctly. The samples contain ready-to-import example records.",
            Theme.Small, Theme.TextMuted, Theme.S(880))).Margin = new Padding(0, 0, 0, Theme.S(8));
        var templates = UiFactory.Row();
        void T(string text, FileFormat format, bool populated)
        {
            var b = new ThemedButton(text, ButtonVariant.Secondary) { IconGlyph = DataIcons.Download };
            b.Size = b.GetPreferredSize(Size.Empty);
            b.Margin = new Padding(0, 0, Theme.S(8), Theme.S(6));
            b.Click += (_, _) => SaveTemplate(format, populated);
            templates.Controls.Add(b);
        }
        T("Excel template", FileFormat.Excel, false);
        T("CSV template", FileFormat.Csv, false);
        T("Sample (Excel)", FileFormat.Excel, true);
        T("Sample (CSV)", FileFormat.Csv, true);
        T("Sample (JSON)", FileFormat.Json, true);
        stack.AddRow(templates);

        panel.Controls.Add(stack);
        rbStudents.Checked = entity == ImportClient.Students;
        rbQuestions.Checked = entity != ImportClient.Students;
        rbStudents.CheckedChanged += (_, _) => { entity = rbStudents.Checked ? ImportClient.Students : ImportClient.Questions; UpdateButtons(); };
    }

    private Panel BuildBusyStage()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Visible = false };
        var center = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, BackColor = Color.Transparent, Anchor = AnchorStyles.None };
        spinner.Anchor = AnchorStyles.None;
        busyTitle.Anchor = busyDetail.Anchor = busyBar.Anchor = AnchorStyles.None;
        busyTitle.Margin = new Padding(0, Theme.S(16), 0, Theme.S(6));
        busyDetail.Margin = new Padding(0, 0, 0, Theme.S(14));
        center.Controls.Add(spinner, 0, 0);
        center.Controls.Add(busyTitle, 0, 1);
        center.Controls.Add(busyDetail, 0, 2);
        center.Controls.Add(busyBar, 0, 3);
        var wrap = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, BackColor = Color.Transparent };
        wrap.Controls.Add(center, 0, 0);
        panel.Controls.Add(wrap);
        return panel;
    }

    private void BuildPreviewStage(Panel panel)
    {
        var cards = new TableLayoutPanel { Dock = DockStyle.Top, Height = Theme.S(112), ColumnCount = 6, RowCount = 1, BackColor = Theme.Surface };
        var all = new[] { cTotal, cValid, cInvalid, cDuplicate, cInsert, cSkip };
        for (int i = 0; i < all.Length; i++)
        {
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / all.Length));
            all[i].Margin = new Padding(0, 0, i == all.Length - 1 ? 0 : Theme.S(10), Theme.S(8));
            cards.Controls.Add(all[i], i, 0);
        }

        var tools = UiFactory.Row();
        tools.Dock = DockStyle.Top;
        tools.Height = Theme.S(46);
        tools.Padding = new Padding(0, Theme.S(6), 0, 0);
        tools.Controls.Add(previewFilter);
        tools.Controls.Add(previewSearch);
        void Tool(ThemedButton b, Action click)
        {
            b.Size = b.GetPreferredSize(Size.Empty);
            b.Margin = new Padding(0, 0, Theme.S(8), Theme.S(4));
            b.Click += (_, _) => click();
            tools.Controls.Add(b);
        }
        Tool(btnRevalidate, () => AsyncUi.Run(this, RevalidateAsync, "Import"));
        Tool(new ThemedButton("Skip selected", ButtonVariant.Secondary) { IconGlyph = Icons.Block }, SkipSelected);
        Tool(new ThemedButton("Restore skipped", ButtonVariant.Secondary) { IconGlyph = Icons.Undo }, RestoreSkipped);
        Tool(new ThemedButton("Error report", ButtonVariant.Secondary) { IconGlyph = DataIcons.Download }, () => SaveErrorReport(preview?.Rows));

        previewFilter.SelectedIndexChanged += (_, _) => ApplyPreviewFilter();
        var debounce = new System.Windows.Forms.Timer { Interval = 250 };
        debounce.Tick += (_, _) => { debounce.Stop(); ApplyPreviewFilter(); };
        previewSearch.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        Disposed += (_, _) => debounce.Dispose();

        previewGrid.ReadOnly = false;
        // Rows grow to show every validation message in full.
        previewGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells;
        previewGrid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        previewGrid.MultiSelect = true;
        previewGrid.AutoGenerateColumns = true;
        previewGrid.DataBindingComplete += (_, _) => StylePreviewColumns();
        previewGrid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || previewGrid.Columns[e.ColumnIndex].Name != ColStatus) return;
            var status = e.Value as string;
            e.CellStyle!.ForeColor = status switch
            {
                "Valid" => Theme.Success,
                "Invalid" => Theme.Danger,
                "Duplicate" => Theme.Warning,
                _ => Theme.TextMuted
            };
            e.CellStyle.Font = Theme.SmallStrong;
        };
        previewGrid.CellValueChanged += (_, e) => OnPreviewCellEdited(e.RowIndex, e.ColumnIndex);

        var card = new CardPanel { Dock = DockStyle.Fill, Padding = Theme.S(1, 1, 1, 1) };
        card.Controls.Add(previewGrid);

        panel.Controls.Add(card);
        panel.Controls.Add(tools);
        panel.Controls.Add(previewBanner);
        panel.Controls.Add(cards);
    }

    private void BuildResultStage(Panel panel)
    {
        var cards = new TableLayoutPanel { Dock = DockStyle.Top, Height = Theme.S(112), ColumnCount = 4, RowCount = 1, BackColor = Theme.Surface };
        var all = new[] { rInserted, rInvalid, rDuplicate, rTotal };
        for (int i = 0; i < all.Length; i++)
        {
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            all[i].Margin = new Padding(0, 0, i == all.Length - 1 ? 0 : Theme.S(10), Theme.S(8));
            cards.Controls.Add(all[i], i, 0);
        }

        var tools = UiFactory.Row();
        tools.Dock = DockStyle.Top;
        tools.Height = Theme.S(46);
        tools.Padding = new Padding(0, Theme.S(6), 0, 0);
        var report = new ThemedButton("Download error report", ButtonVariant.Secondary) { IconGlyph = DataIcons.Download };
        var again = new ThemedButton("Import another file", ButtonVariant.Secondary) { IconGlyph = DataIcons.Upload };
        foreach (var b in new[] { report, again })
        {
            b.Size = b.GetPreferredSize(Size.Empty);
            b.Margin = new Padding(0, 0, Theme.S(8), Theme.S(4));
            tools.Controls.Add(b);
        }
        report.Click += (_, _) => SaveErrorReport(result?.Rows);
        again.Click += (_, _) => Restart();
        tools.Controls.Add(new Label { Text = "Rows that were not imported:", AutoSize = true, Font = Theme.Small, ForeColor = Theme.TextMuted, Margin = new Padding(Theme.S(10), Theme.S(10), 0, 0) });

        resultGrid.Columns.AddRange(
            GridStyler.Column("Row", nameof(ImportRowResultItem.RowNumber), 30, 60, right: true),
            GridStyler.Column("Status", nameof(ImportRowResultItem.Status), 40, 90),
            GridStyler.Column("Record", nameof(ImportRowResultItem.Summary), 120, 160),
            new DataGridViewTextBoxColumn { HeaderText = "Problems", Name = ColProblems, FillWeight = 260, MinimumWidth = Theme.S(260), DefaultCellStyle = { WrapMode = DataGridViewTriState.True } });
        resultGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells;
        resultGrid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || resultGrid.Rows[e.RowIndex].DataBoundItem is not ImportRowResultItem r) return;
            var name = resultGrid.Columns[e.ColumnIndex].Name;
            if (name == ColProblems) { e.Value = string.Join(" ", r.Messages); e.FormattingApplied = true; }
            else if (name == nameof(ImportRowResultItem.Status))
                e.CellStyle!.ForeColor = r.Status == "Invalid" ? Theme.Danger : Theme.Warning;
        };

        var card = new CardPanel { Dock = DockStyle.Fill, Padding = Theme.S(1, 1, 1, 1) };
        card.Controls.Add(resultGrid);
        panel.Controls.Add(card);
        panel.Controls.Add(tools);
        panel.Controls.Add(resultBanner);
        panel.Controls.Add(cards);
    }

    // ================================================================== navigation

    private void ShowStage(int step)
    {
        steps.Current = step;
        foreach (var p in stages.Distinct()) p.Visible = p == stages[step];
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        int step = steps.Current;
        btnBack.Visible = step is StepPreview;
        btnBack.Enabled = !busy;
        btnCancel.Enabled = !(busy && step == StepImport);
        btnCancel.Text = step == StepResults ? "Close" : "Cancel";
        btnNext.Visible = step is StepSelect or StepPreview or StepResults;

        switch (step)
        {
            case StepSelect:
                btnNext.Text = "Analyze file";
                btnNext.Enabled = !busy && !string.IsNullOrEmpty(filePath);
                footerStatus.Text = string.IsNullOrEmpty(filePath) ? "Choose what to import and select a file." : $"Ready to analyze {Path.GetFileName(filePath)}.";
                break;
            case StepPreview:
                int insert = preview?.ToInsert ?? 0;
                btnNext.Text = dirty ? "Re-validate first" : $"Import {DataUi.Plural(insert, "valid record", "valid records")}";
                btnNext.Enabled = !busy && !dirty && insert > 0;
                footerStatus.Text = dirty
                    ? "You changed some rows. Press Re-validate so the server can check them again."
                    : insert == 0 ? "There are no valid rows to import. Fix the rows (edit cells, then Re-validate) or choose another file."
                    : $"Invalid and duplicate rows are skipped automatically. {DataUi.Plural(preview!.ToSkip + excluded.Count, "row", "rows")} will be skipped.";
                break;
            case StepResults:
                btnNext.Text = "Done";
                btnNext.Enabled = true;
                footerStatus.Text = result == null ? "" : $"Import #{result.ImportId} is recorded in Import History.";
                break;
            default:
                footerStatus.Text = "Please wait…";
                break;
        }
        btnNext.Size = new Size(Math.Max(Theme.S(110), btnNext.GetPreferredSize(Size.Empty).Width), Theme.S(Theme.ControlHeight));
    }

    private void GoBack()
    {
        if (steps.Current == StepPreview)
        {
            generation++;
            ShowStage(StepSelect);
        }
    }

    private void Restart()
    {
        data = null; preview = null; result = null; table = null; filePath = null; dirty = false;
        excluded.Clear();
        txtFile.Text = "";
        lblColumns.Text = "";
        ShowStage(StepSelect);
    }

    private async Task NextAsync()
    {
        switch (steps.Current)
        {
            case StepSelect: await AnalyzeAndValidateAsync(); break;
            case StepPreview: await ImportAsync(); break;
            case StepResults:
                DialogResult = ImportedAny ? DialogResult.OK : DialogResult.Cancel;
                Close();
                break;
        }
    }

    private void Browse()
    {
        using var dialog = new OpenFileDialog { Filter = DataFile.ImportFilter, Title = $"Import {entity.ToLowerInvariant()}" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        filePath = dialog.FileName;
        txtFile.Text = filePath;
        lblColumns.Text = "";
        UpdateButtons();
    }

    // ================================================================== work

    private void SetBusy(string title, string detail)
    {
        busyTitle.Text = title;
        busyDetail.Text = detail;
    }

    private async Task AnalyzeAndValidateAsync()
    {
        if (string.IsNullOrEmpty(filePath)) return;
        int run = ++generation;
        busy = true;
        excluded.Clear();
        dirty = false;
        try
        {
            // 2. Analyze: read the file on a background thread.
            ShowStage(StepAnalyze);
            SetBusy("Analyzing file", Path.GetFileName(filePath));
            var progress = new Progress<string>(m => { if (run == generation) busyDetail.Text = m; });
            var path = filePath;
            TabularData read;
            try
            {
                read = await Task.Run(() => DataFile.Read(path, progress));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                if (run != generation) return;
                ShowStage(StepSelect);
                Dialogs.Warning(this, ex.Message, "The file could not be read");
                return;
            }
            if (run != generation) return;
            data = read;
            lblColumns.Text = $"Detected {DataUi.Plural(read.Rows.Count, "data row", "data rows")} and {read.Headers.Count} column(s): {string.Join(", ", read.Headers)}";

            // 3. Validate on the server (nothing is saved).
            await ValidateAsync(run);
        }
        finally
        {
            if (run == generation) busy = false;
            UpdateButtons();
        }
    }

    private async Task ValidateAsync(int run)
    {
        ShowStage(StepValidate);
        SetBusy("Validating data", $"The server is checking {DataUi.Plural(data!.Rows.Count - excluded.Count, "row", "rows")}: required fields, formats, correct answers and duplicates. Nothing is saved yet.");
        ImportPreview checkedPreview;
        try
        {
            var current = data;
            var skip = new HashSet<int>(excluded);
            checkedPreview = await Task.Run(() => ImportClient.PreviewAsync(entity, current, skip));
        }
        catch (ApiException ex)
        {
            if (run != generation) return;
            ShowStage(table == null ? StepSelect : StepPreview);
            Dialogs.Warning(this, ex.Message, "Validation failed");
            return;
        }
        if (run != generation) return;

        preview = checkedPreview;
        var built = await Task.Run(() => BuildTable(data, checkedPreview));
        if (run != generation) return;
        table = built;
        dirty = false;
        ShowPreview();
    }

    private async Task RevalidateAsync()
    {
        if (data == null || busy) return;
        previewGrid.EndEdit();
        int run = ++generation;
        busy = true;
        try { await ValidateAsync(run); }
        finally
        {
            if (run == generation) busy = false;
            UpdateButtons();
        }
    }

    private async Task ImportAsync()
    {
        if (data == null || preview == null || dirty || preview.ToInsert == 0) return;
        if (!Dialogs.Confirm(this,
                $"Import {DataUi.Plural(preview.ToInsert, entity == ImportClient.Students ? "student" : "question", entity == ImportClient.Students ? "students" : "questions")} from {data.FileName}?\n\n" +
                $"{DataUi.Plural(preview.ToSkip + excluded.Count, "row", "rows")} will be skipped (invalid, duplicate or removed by you). " +
                "All valid rows are saved together in one transaction: either all of them are saved, or none are.",
                "Import records"))
            return;

        int run = ++generation;
        busy = true;
        ShowStage(StepImport);
        SetBusy("Importing records", $"Saving {DataUi.Plural(preview.ToInsert, "record", "records")} to the database in one transaction…");
        try
        {
            var current = data;
            var skip = new HashSet<int>(excluded);
            result = await Task.Run(() => ImportClient.CommitAsync(entity, current, skip));
        }
        catch (ApiException ex)
        {
            busy = false;
            ShowStage(StepPreview);
            steps.MarkFailed();
            Dialogs.Error(this, ex.Message + "\n\nNo records were saved.", "Import failed");
            return;
        }
        finally
        {
            busy = false;
        }
        ShowResults();
    }

    // ================================================================== preview grid

    // Columns before the file's own columns: _index, _edited, Row, Status, Problems.
    private const int Fixed = 5;

    private static DataTable BuildTable(TabularData data, ImportPreview preview)
    {
        var table = new DataTable();
        table.Columns.Add(ColIndex, typeof(int));
        table.Columns.Add(ColEdited, typeof(bool));
        table.Columns.Add(ColRow, typeof(int));
        table.Columns.Add(ColStatus, typeof(string));
        table.Columns.Add(ColProblems, typeof(string));
        var names = new List<string>();
        foreach (var h in data.Headers)
        {
            var name = h;
            for (int n = 2; table.Columns.Contains(name); n++) name = $"{h} ({n})";
            table.Columns.Add(name, typeof(string));
            names.Add(name);
        }

        var results = preview.Rows.ToDictionary(r => r.RowNumber);
        table.BeginLoadData();
        for (int i = 0; i < data.Rows.Count; i++)
        {
            var (rowNumber, cells) = data.Rows[i];
            var values = new object?[Fixed + names.Count];
            values[0] = i;
            values[1] = false;
            values[2] = rowNumber;
            if (results.TryGetValue(rowNumber, out var r))
            {
                values[3] = r.Status;
                values[4] = string.Join(" ", r.Messages);
            }
            else
            {
                values[3] = StatusSkippedByYou;
                values[4] = "Removed from this import.";
            }
            for (int c = 0; c < names.Count; c++) values[Fixed + c] = c < cells.Length ? cells[c] : "";
            table.Rows.Add(values);
        }
        table.EndLoadData();
        table.AcceptChanges();
        return table;
    }

    private void ShowPreview()
    {
        var p = preview!;
        cTotal.SetValue(p.TotalRows.ToString("N0"), excluded.Count > 0 ? $"plus {excluded.Count:N0} removed by you" : data!.FileName);
        cValid.SetValue(p.ValidRows.ToString("N0"), "Pass every check");
        cInvalid.SetValue(p.InvalidRows.ToString("N0"), p.InvalidRows > 0 ? "Fix or skip these" : "None");
        cDuplicate.SetValue(p.DuplicateRows.ToString("N0"), "In the file or database");
        cInsert.SetValue(p.ToInsert.ToString("N0"), "New records");
        cSkip.SetValue((p.ToSkip + excluded.Count).ToString("N0"), "Not imported");

        var lines = new List<string>();
        if (p.MissingColumns.Count > 0) lines.Add($"Missing required column(s): {string.Join(", ", p.MissingColumns)}. Download the template to see the expected column names.");
        lines.Add($"Columns used: {string.Join(", ", p.MappedColumns)}.");
        if (p.IgnoredColumns.Count > 0) lines.Add($"Ignored: {string.Join("; ", p.IgnoredColumns)}.");
        if (p.PreviouslyImportedAtUtc.HasValue) lines.Add($"This exact file was already imported on {p.PreviouslyImportedAtUtc.Value.ToLocalTime():dd MMM yyyy HH:mm}. Its rows are detected as duplicates and will not be imported twice.");
        previewBanner.Show(string.Join("\n", lines),
            p.MissingColumns.Count > 0 ? BannerKind.Error : p.PreviouslyImportedAtUtc.HasValue || p.InvalidRows > 0 ? BannerKind.Warning : BannerKind.Info);

        previewGrid.DataSource = null;
        previewGrid.Columns.Clear();
        previewGrid.DataSource = new DataView(table);
        if (p.InvalidRows > 0 && previewFilter.SelectedIndex == 0) previewFilter.SelectedIndex = 2;
        else ApplyPreviewFilter();
        ShowStage(StepPreview);
    }

    private void StylePreviewColumns()
    {
        if (!previewGrid.Columns.Contains(ColIndex)) return;
        previewGrid.Columns[ColIndex]!.Visible = false;
        previewGrid.Columns[ColEdited]!.Visible = false;
        foreach (DataGridViewColumn col in previewGrid.Columns)
        {
            col.SortMode = DataGridViewColumnSortMode.Automatic;
            col.MinimumWidth = Theme.S(70);
            col.FillWeight = col.Name switch { ColRow => 28, ColStatus => 45, ColProblems => 240, _ => 75 };
        }
        foreach (var name in new[] { ColRow, ColStatus, ColProblems })
        {
            var col = previewGrid.Columns[name]!;
            col.ReadOnly = true;
            col.DefaultCellStyle.BackColor = Theme.SurfaceAlt;
        }
        previewGrid.Columns[ColProblems]!.DefaultCellStyle.ForeColor = Theme.Danger;
        previewGrid.Columns[ColProblems]!.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        previewGrid.Columns[ColProblems]!.MinimumWidth = Theme.S(260);
        previewGrid.Columns[ColRow]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
    }

    private void ApplyPreviewFilter()
    {
        if (previewGrid.DataSource is not DataView view) return;
        var filters = new List<string>();
        switch (previewFilter.SelectedIndex)
        {
            case 1: filters.Add($"{ColStatus} = 'Valid'"); break;
            case 2: filters.Add($"{ColStatus} = 'Invalid'"); break;
            case 3: filters.Add($"{ColStatus} = 'Duplicate'"); break;
            case 4: filters.Add($"{ColStatus} <> 'Valid'"); break;
            case 5: filters.Add($"{ColEdited} = true"); break;
        }
        var term = previewSearch.Text.Trim().Replace("'", "''").Replace("[", "[[]").Replace("*", "[*]").Replace("%", "[%]");
        if (term.Length > 0)
        {
            var columns = table!.Columns.Cast<DataColumn>().Where(c => c.DataType == typeof(string)).Select(c => $"[{c.ColumnName.Replace("]", "\\]")}] LIKE '%{term}%'");
            filters.Add("(" + string.Join(" OR ", columns) + ")");
        }
        try { view.RowFilter = string.Join(" AND ", filters); }
        catch (Exception ex) when (ex is EvaluateException or SyntaxErrorException) { view.RowFilter = ""; }
        footerStatus.Text = $"Showing {view.Count:N0} of {table!.Rows.Count:N0} row(s).";
        if (!busy) UpdateButtons();
    }

    private void OnPreviewCellEdited(int rowIndex, int columnIndex)
    {
        if (rowIndex < 0 || table == null || data == null) return;
        var column = previewGrid.Columns[columnIndex];
        if (column.Name is ColIndex or ColEdited or ColRow or ColStatus or ColProblems) return;
        if (previewGrid.Rows[rowIndex].DataBoundItem is not DataRowView view) return;

        int index = (int)view[ColIndex];
        int headerIndex = table.Columns.IndexOf(column.DataPropertyName) - Fixed;
        if (headerIndex < 0) return;
        var (number, cells) = data.Rows[index];
        if (headerIndex >= cells.Length)
        {
            Array.Resize(ref cells, data.Headers.Count);
            for (int i = 0; i < cells.Length; i++) cells[i] ??= "";
            data.Rows[index] = (number, cells);
        }
        cells[headerIndex] = Convert.ToString(view[column.DataPropertyName]) ?? "";

        // Status is left as it was so the row stays visible under the current filter.
        view[ColEdited] = true;
        view[ColProblems] = "Changed — press Re-validate.";
        dirty = true;
        UpdateButtons();
    }

    private void SkipSelected()
    {
        if (table == null) return;
        var rows = previewGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.DataBoundItem).OfType<DataRowView>().ToList();
        if (rows.Count == 0)
        {
            Dialogs.Info(this, "Select one or more rows (click the row headers) first.", "Skip rows");
            return;
        }
        foreach (var r in rows)
        {
            excluded.Add((int)r[ColRow]);
            r[ColStatus] = StatusSkippedByYou;
            r[ColProblems] = "Removed from this import.";
        }
        dirty = true;
        UpdateButtons();
    }

    private void RestoreSkipped()
    {
        if (excluded.Count == 0) return;
        excluded.Clear();
        dirty = true;
        AsyncUi.Run(this, RevalidateAsync, "Import");
    }

    // ================================================================== results

    private void ShowResults()
    {
        var r = result!;
        rInserted.SetValue(r.InsertedRows.ToString("N0"), "Saved to the database");
        rInvalid.SetValue(r.FailedRows.ToString("N0"), "Rows with errors");
        rDuplicate.SetValue(r.DuplicateRows.ToString("N0"), "Already existed");
        rTotal.SetValue(r.TotalRows.ToString("N0"), excluded.Count > 0 ? $"plus {excluded.Count:N0} removed by you" : "Rows sent to the server");
        resultBanner.Show(r.Message, r.Status switch
        {
            "Completed" => BannerKind.Success,
            "CompletedWithErrors" => BannerKind.Warning,
            _ => BannerKind.Error
        });
        resultGrid.DataSource = r.Rows.Where(x => x.Status != "Valid").OrderBy(x => x.RowNumber).ToList();
        ShowStage(StepResults);
        if (r.InsertedRows > 0) steps.Current = StepResults;
        else steps.MarkFailed();
    }

    // ================================================================== files

    private void SaveTemplate(FileFormat format, bool populated)
    {
        var path = DataUi.AskSavePath(this, Templates.DefaultName(entity, format, populated), DataFile.Filter(format));
        if (path == null) return;
        try
        {
            Templates.Write(path, entity, format, populated);
            footerStatus.Text = $"Saved {Path.GetFileName(path)}.";
            if (Dialogs.Confirm(this, $"Saved {path}.\n\nUse this file for the import now?", "Template saved"))
            {
                filePath = path;
                txtFile.Text = path;
                UpdateButtons();
            }
        }
        catch (IOException ex)
        {
            Dialogs.Error(this, ex.Message, "Could not save the file");
        }
    }

    private void SaveErrorReport(IEnumerable<ImportRowResultItem>? rows)
    {
        var list = rows?.Where(r => r.Status != "Valid").ToList();
        if (list == null || list.Count == 0)
        {
            Dialogs.Info(this, "Every row is valid — there is nothing to report.", "Error report");
            return;
        }
        using var dialog = new SaveFileDialog
        {
            Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv",
            FileName = $"import-errors-{Path.GetFileNameWithoutExtension(data?.FileName ?? "file")}-{DateTime.Now:yyyyMMdd-HHmm}.xlsx"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var format = dialog.FilterIndex == 2 || dialog.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? FileFormat.Csv : FileFormat.Excel;
        try
        {
            DataFile.Write(dialog.FileName, format, ImportClient.ErrorReport("Import errors", list, data));
            footerStatus.Text = $"Error report saved to {dialog.FileName}.";
        }
        catch (IOException ex)
        {
            Dialogs.Error(this, ex.Message, "Could not save the file");
        }
    }
}
