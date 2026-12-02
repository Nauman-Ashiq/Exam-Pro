using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ExamPro.WinForms.Ui;

/// <summary>Small factories so every screen builds labels and layouts the same way.</summary>
public static class UiFactory
{
    public static Label Label(string text, Font font, Color color, bool autoSize = true)
    {
        return new Label
        {
            Text = text,
            Font = font,
            ForeColor = color,
            AutoSize = autoSize,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, Theme.S(Theme.Space1)),
            UseMnemonic = false
        };
    }

    /// <summary>A label that wraps within its column (use inside TableLayoutPanel/FlowLayoutPanel).</summary>
    public static Label Paragraph(string text, Font font, Color color, int maxWidth)
    {
        var label = Label(text, font, color);
        label.MaximumSize = new Size(maxWidth, 0);
        return label;
    }

    public static Label FieldLabel(string text) =>
        Label(text, Theme.SmallStrong, Theme.TextSecondary);

    public static LinkLabel Link(string text, Action onClick)
    {
        var link = new LinkLabel
        {
            Text = text,
            Font = Theme.SmallStrong,
            AutoSize = true,
            LinkColor = Theme.Primary,
            ActiveLinkColor = Theme.PrimaryPressed,
            VisitedLinkColor = Theme.Primary,
            LinkBehavior = LinkBehavior.HoverUnderline,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            TabStop = true
        };
        link.LinkClicked += (_, _) => onClick();
        return link;
    }

    /// <summary>Single-column TableLayoutPanel whose rows size to their content.</summary>
    public static TableLayoutPanel Stack(int width = 0)
    {
        var stack = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0),
            GrowStyle = TableLayoutPanelGrowStyle.AddRows
        };
        stack.ColumnStyles.Add(width > 0 ? new ColumnStyle(SizeType.Absolute, width) : new ColumnStyle(SizeType.Percent, 100));
        return stack;
    }

    /// <summary>Adds a control as a new auto-sized row, stretched across the column.</summary>
    public static T AddRow<T>(this TableLayoutPanel stack, T control, bool stretch = true) where T : Control
    {
        stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (stretch) control.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        stack.Controls.Add(control, 0, stack.RowCount++);
        return control;
    }

    public static FlowLayoutPanel Row(FlowDirection direction = FlowDirection.LeftToRight)
    {
        return new FlowLayoutPanel
        {
            FlowDirection = direction,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
    }
}

/// <summary>Consistent message boxes (always owned by the calling window).</summary>
public static class Dialogs
{
    public static void Info(IWin32Window? owner, string message, string title = Brand.AppName) =>
        MessageBox.Show(owner, message, title, MessageBoxButtons.OK, MessageBoxIcon.Information);

    public static void Error(IWin32Window? owner, string message, string title = "Something went wrong") =>
        MessageBox.Show(owner, message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);

    public static void Warning(IWin32Window? owner, string message, string title = Brand.AppName) =>
        MessageBox.Show(owner, message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    public static bool Confirm(IWin32Window? owner, string message, string title = "Please confirm", bool warning = false) =>
        MessageBox.Show(owner, message, title, MessageBoxButtons.YesNo,
            warning ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
}

/// <summary>Applies the ExamCore table style to a DataGridView.</summary>
public static class GridStyler
{
    public static DataGridView Create()
    {
        var grid = new DataGridView();
        Apply(grid);
        return grid;
    }

    public static void Apply(DataGridView grid)
    {
        grid.Dock = DockStyle.Fill;
        grid.BackgroundColor = Theme.Surface;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Theme.Border;
        grid.RowHeadersVisible = false;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.ReadOnly = true;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoGenerateColumns = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = Theme.S(40);
        grid.RowTemplate.Height = Theme.S(38);
        grid.StandardTab = true;
        typeof(DataGridView).GetProperty("DoubleBuffered",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(grid, true);

        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.SurfaceAlt,
            ForeColor = Theme.TextSecondary,
            Font = Theme.SmallStrong,
            SelectionBackColor = Theme.SurfaceAlt,
            SelectionForeColor = Theme.TextSecondary,
            Padding = new Padding(Theme.S(10), 0, Theme.S(6), 0),
            Alignment = DataGridViewContentAlignment.MiddleLeft,
            WrapMode = DataGridViewTriState.False
        };

        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            Font = Theme.Body,
            SelectionBackColor = Theme.PrimarySoft,
            SelectionForeColor = Theme.Text,
            Padding = new Padding(Theme.S(10), 0, Theme.S(6), 0),
            WrapMode = DataGridViewTriState.False
        };
        grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle { BackColor = Theme.SurfaceAlt };
    }

    public static DataGridViewTextBoxColumn Column(string header, string property, float weight = 100, int minWidth = 60, string? format = null, bool right = false)
    {
        var column = new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            DataPropertyName = property,
            Name = property,
            FillWeight = weight,
            // Never narrower than the header text, so headers are not cut off.
            MinimumWidth = Math.Max(Theme.S(minWidth), TextRenderer.MeasureText(header, Theme.SmallStrong).Width + Theme.S(28)),
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        if (format != null) column.DefaultCellStyle.Format = format;
        if (right)
        {
            column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        }
        return column;
    }
}

/// <summary>Disables a set of controls and shows a wait cursor while an async operation runs.</summary>
public sealed class BusyScope : IDisposable
{
    private readonly Control[] controls;
    private readonly bool[] previous;
    private readonly Control? cursorHost;

    public BusyScope(Control? cursorHost, params Control[] controls)
    {
        this.controls = controls;
        this.cursorHost = cursorHost;
        previous = new bool[controls.Length];
        for (int i = 0; i < controls.Length; i++)
        {
            previous[i] = controls[i].Enabled;
            controls[i].Enabled = false;
        }
        if (cursorHost != null) cursorHost.Cursor = Cursors.WaitCursor;
    }

    public void Dispose()
    {
        for (int i = 0; i < controls.Length; i++)
            if (!controls[i].IsDisposed) controls[i].Enabled = previous[i];
        if (cursorHost != null && !cursorHost.IsDisposed) cursorHost.Cursor = Cursors.Default;
    }
}

public static class AsyncUi
{
    /// <summary>Runs an async UI action from an event handler and reports failures instead of crashing.</summary>
    public static async void Run(Control owner, Func<Task> action, string errorTitle = "Something went wrong")
    {
        try
        {
            await action();
        }
        catch (ObjectDisposedException)
        {
            // The window closed while the request was running.
        }
        catch (Exception ex)
        {
            if (!owner.IsDisposed)
                Dialogs.Error(owner.FindForm(), ex.Message, errorTitle);
        }
    }
}
