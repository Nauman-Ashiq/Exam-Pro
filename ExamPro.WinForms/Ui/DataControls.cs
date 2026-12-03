using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace ExamPro.WinForms.Ui;

/// <summary>Extra Segoe Fluent / MDL2 glyphs used by the Data Management module.</summary>
public static class DataIcons
{
    public const string Database = "";
    public const string Upload = "";
    public const string Download = "";
    public const string Document = "";
    public const string Filter = "";
    public const string Delete = "";
    public const string Error = "";
    public const string Warning = "";
    public const string Tag = "";
    public const string Calendar = "";
    public const string Rename = "";
    public const string View = "";
    public const string Table = "";
}

/// <summary>
/// Pages a large list into a grid (200 rows at a time by default), so grids stay fast with
/// thousands of records. Docks to the bottom of the card that holds the grid.
/// </summary>
public sealed class GridPager<T> : FlowLayoutPanel where T : class
{
    private readonly DataGridView grid;
    private readonly ThemedButton prev;
    private readonly ThemedButton next;
    private readonly Label info;
    private IReadOnlyList<T> items = Array.Empty<T>();
    private int page;

    public GridPager(DataGridView grid, int pageSize = 200)
    {
        this.grid = grid;
        PageSize = pageSize;
        Dock = DockStyle.Bottom;
        Height = Theme.S(44);
        Padding = Theme.S(12, 6, 12, 0);
        FlowDirection = FlowDirection.LeftToRight;
        WrapContents = false;
        BackColor = Theme.Surface;

        prev = new ThemedButton("Previous", ButtonVariant.Secondary) { IconGlyph = Icons.Back };
        next = new ThemedButton("Next", ButtonVariant.Secondary) { IconGlyph = Icons.Forward };
        foreach (var b in new[] { prev, next })
        {
            b.Size = b.GetPreferredSize(Size.Empty);
            b.Margin = new Padding(0, 0, Theme.S(8), 0);
        }
        info = new Label { AutoSize = true, Font = Theme.Small, ForeColor = Theme.TextMuted, Margin = new Padding(Theme.S(6), Theme.S(9), 0, 0) };
        prev.Click += (_, _) => Show(page - 1);
        next.Click += (_, _) => Show(page + 1);
        Controls.AddRange(new Control[] { prev, next, info });
    }

    public int PageSize { get; }
    public IReadOnlyList<T> Items => items;

    /// <summary>Replaces the list. Keeps the current page when possible.</summary>
    public void SetItems(IReadOnlyList<T> list, bool resetPage = false)
    {
        items = list;
        Show(resetPage ? 0 : page);
    }

    private int PageCount => Math.Max(1, (items.Count + PageSize - 1) / PageSize);

    private void Show(int target)
    {
        page = Math.Clamp(target, 0, PageCount - 1);
        grid.DataSource = items.Skip(page * PageSize).Take(PageSize).ToList();
        prev.Enabled = page > 0;
        next.Enabled = page < PageCount - 1;
        int first = items.Count == 0 ? 0 : page * PageSize + 1;
        int last = Math.Min(items.Count, (page + 1) * PageSize);
        info.Text = items.Count == 0 ? "No records" : $"Showing {first:N0}–{last:N0} of {items.Count:N0}   ·   page {page + 1} of {PageCount}";
        Visible = true;
    }
}

/// <summary>Numbered stages along the top of the import wizard: done (green), current (blue), upcoming (grey).</summary>
public sealed class StepIndicator : Control
{
    private readonly string[] steps;
    private int current;
    private bool failed;

    public StepIndicator(params string[] steps)
    {
        this.steps = steps;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Height = Theme.S(64);
        Dock = DockStyle.Top;
        BackColor = Theme.Surface;
    }

    public int Current
    {
        get => current;
        set { current = Math.Clamp(value, 0, steps.Length - 1); failed = false; Invalidate(); }
    }

    public void MarkFailed() { failed = true; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        int n = steps.Length;
        float slot = (Width - Theme.S(40)) / (float)n;
        int r = Theme.S(13);
        int cy = Theme.S(22);

        for (int i = 0; i < n; i++)
        {
            float cx = Theme.S(20) + slot * i + slot / 2;
            if (i < n - 1)
            {
                using var pen = new Pen(i < current ? Theme.Success : Theme.Border, Theme.S(2f));
                g.DrawLine(pen, cx + r + Theme.S(6), cy, cx + slot - r - Theme.S(6), cy);
            }

            Color fill = i < current ? Theme.Success : i == current ? (failed ? Theme.Danger : Theme.Primary) : Theme.SurfaceAlt;
            Color text = i <= current ? Color.White : Theme.TextMuted;
            using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, cx - r, cy - r, r * 2, r * 2);
            if (i > current) using (var pen = new Pen(Theme.BorderStrong)) g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);

            var label = i < current ? "✓" : (i + 1).ToString();
            TextRenderer.DrawText(g, label, Theme.SmallStrong, new Rectangle((int)(cx - r), cy - r, r * 2, r * 2), text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, steps[i], i == current ? Theme.SmallStrong : Theme.Small,
                new Rectangle((int)(cx - slot / 2), cy + r + Theme.S(4), (int)slot, Theme.S(20)),
                i == current ? Theme.Text : Theme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}

/// <summary>Spinning arc shown while a long operation runs.</summary>
public sealed class Spinner : Control
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 30 };
    private float angle;

    public Spinner(int size = 36)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Size = new Size(Theme.S(size), Theme.S(size));
        timer.Tick += (_, _) => { angle = (angle + 9) % 360; Invalidate(); };
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        timer.Enabled = Visible;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.EffectiveBackColor(Parent, Theme.Surface));
        float w = Theme.S(4f);
        var rect = new RectangleF(w, w, Width - 2 * w, Height - 2 * w);
        using (var track = new Pen(Theme.PrimarySoft, w)) g.DrawEllipse(track, rect);
        using var pen = new Pen(Theme.Primary, w) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, rect, angle, 100);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Small helpers shared by the data management screens.</summary>
public static class DataUi
{
    public static ThemedComboBox Combo(int width, params string[] items)
    {
        var combo = new ThemedComboBox { Width = Theme.S(width), Margin = new Padding(0, 0, Theme.S(10), Theme.S(4)) };
        combo.Items.AddRange(items);
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        return combo;
    }

    /// <summary>Optional date: a checkbox enables the picker. Returns the picker's local date when ticked.</summary>
    public static (CheckBox Check, DateTimePicker Picker) DateFilter(string label, Action onChanged)
    {
        var check = new CheckBox { Text = label, AutoSize = true, Font = Theme.Small, ForeColor = Theme.TextSecondary, Margin = new Padding(0, Theme.S(10), Theme.S(4), 0), Cursor = Cursors.Hand };
        var picker = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "dd MMM yyyy", Width = Theme.S(120), Enabled = false, Font = Theme.Body, Margin = new Padding(0, Theme.S(6), Theme.S(12), Theme.S(4)) };
        check.CheckedChanged += (_, _) => { picker.Enabled = check.Checked; onChanged(); };
        picker.ValueChanged += (_, _) => { if (check.Checked) onChanged(); };
        return (check, picker);
    }

    public static DateTime? Value(this (CheckBox Check, DateTimePicker Picker) filter) =>
        filter.Check.Checked ? filter.Picker.Value.Date : null;

    public static IReadOnlyList<T> SelectedItems<T>(DataGridView grid) where T : class =>
        grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.DataBoundItem as T).Where(x => x != null).Cast<T>()
            .Reverse().ToList();

    public static string Plural(int count, string one, string many) => $"{count:N0} {(count == 1 ? one : many)}";

    /// <summary>Shows a save dialog and returns the chosen path, or null.</summary>
    public static string? AskSavePath(IWin32Window? owner, string defaultName, string filter)
    {
        using var dialog = new SaveFileDialog { FileName = defaultName, Filter = filter, OverwritePrompt = true };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }
}
