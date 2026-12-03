using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Diagnostics.CodeAnalysis;
using System.Windows.Forms;

namespace ExamPro.WinForms.Ui;

/// <summary>DangerOutline: shaped like Secondary (white, 1px border) with red icon/text and a red hover, for destructive toolbar actions.</summary>
public enum ButtonVariant { Primary, Secondary, Success, Danger, Ghost, DangerOutline }

/// <summary>Flat, rounded button with hover/pressed/disabled/focus states. Still a real Button (Click, AcceptButton, PerformClick).</summary>
public class ThemedButton : Button
{
    private bool hover;
    private bool pressed;
    private ButtonVariant variant;

    /// <summary>Optional Segoe MDL2 / Fluent icon glyph drawn before the text, e.g. "" (Add).</summary>
    public string IconGlyph { get; set; } = "";

    public ThemedButton(string text = "", ButtonVariant variant = ButtonVariant.Primary)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.SupportsTransparentBackColor, true);
        Text = text;
        this.variant = variant;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Font = Theme.Button;
        Height = Theme.S(Theme.ControlHeight);
        MinimumSize = new Size(Theme.S(88), Theme.S(Theme.ControlHeight));
        Margin = new Padding(0, 0, Theme.S(Theme.Space2), 0);
        UseVisualStyleBackColor = false;
    }

    [DefaultValue(ButtonVariant.Primary)]
    public ButtonVariant Variant
    {
        get => variant;
        set { variant = value; Invalidate(); }
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font);
        int icon = string.IsNullOrEmpty(IconGlyph) ? 0 : Theme.S(24);
        return new Size(Math.Max(MinimumSize.Width, text.Width + icon + Theme.S(36)), Theme.S(Theme.ControlHeight));
    }

    private float hoverT;
    private Tween? hoverTween;
    private bool busy;
    private float spinPhase;
    private Tween? spinTween;

    /// <summary>Shows a small spinner in place of the icon while an operation runs.</summary>
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Busy
    {
        get => busy;
        set
        {
            if (busy == value) return;
            busy = value;
            spinTween?.Cancel();
            spinTween = busy ? Animator.Loop(900, p => { spinPhase = p; Invalidate(); }, this) : null;
            Invalidate();
        }
    }

    private void AnimateHover(bool on)
    {
        hover = on;
        hoverTween?.Cancel();
        float start = hoverT, end = on ? 1f : 0f;
        hoverTween = Animator.Animate(on ? 110 : 160, v => { hoverT = start + (end - start) * v; Invalidate(); }, null, Easing.OutCubic, this);
    }

    protected override void OnMouseEnter(EventArgs e) { AnimateHover(true); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { pressed = false; AnimateHover(false); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.EffectiveBackColor(Parent, Theme.Background));

        var (fill, border, fore) = Colors();
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundedRect(rect, Theme.S(6f)))
        {
            if (fill.A > 0) { using var b = new SolidBrush(fill); g.FillPath(b, path); }
            if (border.A > 0) { using var p = new Pen(border, 1f); g.DrawPath(p, path); }
        }

        if (Focused && ShowFocusCues && Enabled)
        {
            var focus = RectangleF.Inflate(rect, -2.5f, -2.5f);
            using var fp = Theme.RoundedRect(focus, Theme.S(5f));
            using var pen = new Pen(Color.FromArgb(150, variant is ButtonVariant.DangerOutline ? Theme.Danger : variant is ButtonVariant.Secondary or ButtonVariant.Ghost ? Theme.Primary : Color.White), 1.5f);
            g.DrawPath(pen, fp);
        }

        var content = TextRenderer.MeasureText(Text, Font);
        int iconWidth = string.IsNullOrEmpty(IconGlyph) && !busy ? 0 : Theme.S(22);
        int x = (Width - content.Width - iconWidth) / 2;

        if (busy)
        {
            float size = Theme.S(14f);
            var arc = new RectangleF(x + Theme.S(1f), (Height - size) / 2f, size, size);
            using var track = new Pen(Color.FromArgb(60, fore), Theme.S(2f));
            using var spin = new Pen(fore, Theme.S(2f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawEllipse(track, arc);
            g.DrawArc(spin, arc, spinPhase * 360f, 100f);
        }
        else if (iconWidth > 0)
        {
            var iconRect = new Rectangle(x, 0, iconWidth, Height);
            TextRenderer.DrawText(g, IconGlyph, Icons.Font, iconRect, fore,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }

        var textRect = new Rectangle(x + iconWidth, 0, content.Width + 2, Height);
        TextRenderer.DrawText(g, Text, Font, textRect, fore,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    private (Color Fill, Color Border, Color Fore) Colors()
    {
        if (!Enabled)
        {
            return variant is ButtonVariant.Ghost
                ? (Color.Transparent, Color.Transparent, Theme.BorderStrong)
                : (Theme.Border, Color.Transparent, Theme.TextMuted);
        }

        // Hover colours fade in and out; the pressed colour is immediate so clicks feel instant.
        Color H(Color normal, Color hovered) => Theme.Blend(normal, hovered, hoverT);
        return variant switch
        {
            ButtonVariant.Primary => (pressed ? Theme.PrimaryPressed : H(Theme.Primary, Theme.PrimaryHover), Color.Transparent, Theme.TextOnPrimary),
            ButtonVariant.Success => (pressed ? Theme.Blend(Theme.SuccessHover, Color.Black, 0.1f) : H(Theme.Success, Theme.SuccessHover), Color.Transparent, Color.White),
            ButtonVariant.Danger => (pressed ? Theme.Blend(Theme.DangerHover, Color.Black, 0.1f) : H(Theme.Danger, Theme.DangerHover), Color.Transparent, Color.White),
            ButtonVariant.Ghost => (pressed ? Theme.Border : H(Color.FromArgb(0, Theme.PrimarySoft), Theme.PrimarySoft), Color.Transparent, Theme.Primary),
            ButtonVariant.DangerOutline => (pressed ? Theme.Blend(Theme.DangerSoft, Theme.Danger, 0.15f) : H(Theme.Surface, Theme.DangerSoft), H(Theme.BorderStrong, Theme.Danger), Theme.Danger),
            _ => (pressed ? Theme.Border : H(Theme.Surface, Theme.SurfaceAlt), H(Theme.BorderStrong, Theme.PrimarySoftBorder), Theme.Text),
        };
    }
}

/// <summary>Icon font (Segoe Fluent Icons on Windows 11, Segoe MDL2 Assets on Windows 10).</summary>
public static class Icons
{
    public static readonly Font Font = CreateFont(11f);
    public static readonly Font Large = CreateFont(16f);

    public const string Home = "";
    public const string People = "";
    public const string Library = "";
    public const string Exam = "";
    public const string Chart = "";
    public const string History = "";
    public const string Shield = "";
    public const string Add = "";
    public const string Edit = "";
    public const string Refresh = "";
    public const string Import = "";
    public const string Export = "";
    public const string Block = "";
    public const string Accept = "";
    public const string Key = "";
    public const string SignOut = "";
    public const string Clock = "";
    public const string Send = "";
    public const string Back = "";
    public const string Forward = "";
    public const string Copy = "";
    public const string Undo = "";
    public const string Search = "";
    public const string Contact = "";

    public const string Flag = "";

    private static Font CreateFont(float size)
    {
        foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
        {
            using var probe = new Font(name, size);
            if (probe.Name == name) return new Font(name, size);
        }
        return new Font("Segoe UI Symbol", size);
    }
}

/// <summary>White rounded card with a 1px border. Children inherit the card's white background.</summary>
public class CardPanel : Panel
{
    public CardPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Theme.Surface;
        Padding = Theme.S(20, 18, 20, 18);
    }

    public Color BorderColor { get; set; } = Theme.Border;
    public int CornerRadius { get; set; } = Theme.Radius;

    // Non-docked children start inside the padding (Panel only applies Padding to docked children).
    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (e.Control is { Dock: DockStyle.None } child)
            child.Location = new Point(Padding.Left, Padding.Top);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.EffectiveBackColor(Parent, Theme.Background));
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.RoundedRect(rect, Theme.S((float)CornerRadius));
        using var brush = new SolidBrush(BackColor);
        using var pen = new Pen(BorderColor, 1f);
        g.FillPath(brush, path);
        g.DrawPath(pen, path);
    }
}

/// <summary>Bordered input container; draws the focus/error border around a borderless inner control.</summary>
public class InputShell : Panel
{
    private bool focused;
    private bool hasError;
    protected readonly Control Inner;
    private readonly bool multiline;

    protected InputShell(Control inner, bool multiline = false)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Inner = inner;
        this.multiline = multiline;
        BackColor = Theme.Surface;
        Height = Theme.S(Theme.ControlHeight);
        Margin = new Padding(0, 0, 0, Theme.S(Theme.Space3));
        Cursor = Cursors.IBeam;

        inner.BackColor = Theme.Surface;
        inner.ForeColor = Theme.Text;
        inner.Font = Theme.Body;
        inner.GotFocus += (_, _) => { focused = true; Invalidate(); };
        inner.LostFocus += (_, _) => { focused = false; Invalidate(); };
        Controls.Add(inner);
        Click += (_, _) => inner.Focus();
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HasError
    {
        get => hasError;
        set { hasError = value; Invalidate(); }
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int padX = Theme.S(11);
        int width = Math.Max(1, ClientSize.Width - padX * 2);
        if (multiline)
        {
            int padY = Theme.S(8);
            Inner.SetBounds(padX, padY, width, Math.Max(1, ClientSize.Height - padY * 2));
        }
        else
        {
            int h = Inner.PreferredSize.Height;
            Inner.SetBounds(padX, Math.Max(0, (ClientSize.Height - h) / 2), width, h);
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.EffectiveBackColor(Parent, Theme.Surface));
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var color = hasError ? Theme.Danger : focused ? Theme.Primary : Theme.BorderStrong;
        float width = focused || hasError ? 1.6f : 1f;
        var rect = new RectangleF(0.8f, 0.8f, Width - 2.2f, Height - 2.2f);
        using var path = Theme.RoundedRect(rect, Theme.S(6f));
        using var brush = new SolidBrush(Enabled ? Theme.Surface : Theme.SurfaceAlt);
        using var pen = new Pen(color, width);
        g.FillPath(brush, path);
        g.DrawPath(pen, path);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Inner.BackColor = Enabled ? Theme.Surface : Theme.SurfaceAlt;
        Invalidate();
    }

    public new bool Focus() => Inner.Focus();
}

/// <summary>Themed single- or multi-line text input. Text, PlaceholderText and password mode forward to the inner TextBox.</summary>
public class ThemedTextBox : InputShell
{
    public TextBox TextBox { get; }

    public ThemedTextBox(bool multiline = false, int lines = 1) : base(new TextBox(), multiline)
    {
        TextBox = (TextBox)Inner;
        TextBox.BorderStyle = BorderStyle.None;
        TextBox.Multiline = multiline;
        if (multiline)
        {
            TextBox.ScrollBars = ScrollBars.Vertical;
            TextBox.AcceptsReturn = true;
            Height = Theme.S(18) + lines * TextRenderer.MeasureText("Ag", Theme.Body).Height;
        }
        TextBox.TextChanged += (_, _) => { HasError = false; OnTextChanged(EventArgs.Empty); };
        TextBox.KeyDown += (_, e) => OnKeyDown(e);
    }

    [AllowNull]
    public override string Text
    {
        get => TextBox.Text;
        set => TextBox.Text = value ?? "";
    }

    public string PlaceholderText
    {
        get => TextBox.PlaceholderText;
        set => TextBox.PlaceholderText = value;
    }

    public bool UseSystemPasswordChar
    {
        get => TextBox.UseSystemPasswordChar;
        set => TextBox.UseSystemPasswordChar = value;
    }

    public int MaxLength
    {
        get => TextBox.MaxLength;
        set => TextBox.MaxLength = value;
    }

    public bool ReadOnly
    {
        get => TextBox.ReadOnly;
        set => TextBox.ReadOnly = value;
    }

    public CharacterCasing CharacterCasing
    {
        get => TextBox.CharacterCasing;
        set => TextBox.CharacterCasing = value;
    }

    public void SelectAll() => TextBox.SelectAll();
}

/// <summary>Themed numeric input.</summary>
public class ThemedNumeric : InputShell
{
    public NumericUpDown Numeric { get; }

    public ThemedNumeric(decimal min, decimal max, decimal value, int decimals = 0) : base(new NumericUpDown())
    {
        Numeric = (NumericUpDown)Inner;
        Numeric.BorderStyle = BorderStyle.None;
        Numeric.Minimum = min;
        Numeric.Maximum = max;
        Numeric.DecimalPlaces = decimals;
        Numeric.Increment = decimals > 0 ? 0.5m : 1m;
        Numeric.Value = Math.Clamp(value, min, max);
        Numeric.TextAlign = HorizontalAlignment.Left;
    }

    public decimal Value
    {
        get => Numeric.Value;
        set => Numeric.Value = Math.Clamp(value, Numeric.Minimum, Numeric.Maximum);
    }
}

/// <summary>Owner-drawn flat ComboBox with the same border, height and focus colour as the text inputs.</summary>
public class ThemedComboBox : ComboBox
{
    private const int WM_PAINT = 0x000F;

    public ThemedComboBox()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        DropDownStyle = ComboBoxStyle.DropDownList;
        Font = Theme.Body;
        ItemHeight = Theme.S(Theme.ControlHeight - 8);
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Margin = new Padding(0, 0, 0, Theme.S(Theme.Space3));
        IntegralHeight = false;
        MaxDropDownItems = 12;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        using (var bg = new SolidBrush(selected ? Theme.PrimarySoft : Theme.Surface))
            e.Graphics.FillRectangle(bg, e.Bounds);

        var rect = new Rectangle(e.Bounds.X + Theme.S(8), e.Bounds.Y, e.Bounds.Width - Theme.S(10), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, rect,
            Enabled ? Theme.Text : Theme.TextMuted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WM_PAINT) return;

        // Paint our own border and arrow over the default flat ones.
        using var g = Graphics.FromHwnd(Handle);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var color = Focused ? Theme.Primary : Theme.BorderStrong;
        using (var erase = new Pen(Theme.EffectiveBackColor(Parent, Theme.Surface), 2f))
            g.DrawRectangle(erase, 0, 0, Width - 1, Height - 1);
        using (var pen = new Pen(color, Focused ? 1.6f : 1f))
        using (var path = Theme.RoundedRect(new RectangleF(0.8f, 0.8f, Width - 2.2f, Height - 2.2f), Theme.S(6f)))
            g.DrawPath(pen, path);

        int arrowW = SystemInformation.VerticalScrollBarWidth;
        var arrowRect = new Rectangle(Width - arrowW - Theme.S(4), 2, arrowW, Height - 4);
        using (var bg = new SolidBrush(Enabled ? Theme.Surface : SystemColors.Control))
            g.FillRectangle(bg, arrowRect);
        float cx = arrowRect.X + arrowRect.Width / 2f, cy = Height / 2f;
        float s = Theme.S(4f);
        using var arrow = new Pen(Enabled ? Theme.TextSecondary : Theme.TextMuted, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLines(arrow, new[] { new PointF(cx - s, cy - s / 2), new PointF(cx, cy + s / 2), new PointF(cx + s, cy - s / 2) });
    }
}

public enum BannerKind { Info, Success, Warning, Error }

/// <summary>Inline status/notification bar. Hidden while the message is empty.</summary>
public class StatusBanner : Control
{
    private BannerKind kind;

    public StatusBanner()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Font = Theme.Small;
        Visible = false;
        Margin = new Padding(0, 0, 0, Theme.S(Theme.Space3));
    }

    private float appear = 1f;
    private Tween? appearTween;

    public void Show(string message, BannerKind kind)
    {
        bool changed = message != Text || kind != this.kind || !Visible;
        this.kind = kind;
        Text = message;
        Visible = !string.IsNullOrWhiteSpace(message);
        Height = GetPreferredSize(new Size(Width, 0)).Height;
        if (Visible && changed)
        {
            // New notification: fade the colours in from the background.
            appearTween?.Cancel();
            appearTween = Animator.Animate(240, v => { appear = v; Invalidate(); }, null, Easing.OutCubic, this);
        }
        Invalidate();
    }

    public void Clear() => Show("", BannerKind.Info);

    public override Size GetPreferredSize(Size proposedSize)
    {
        int width = proposedSize.Width > 0 ? proposedSize.Width : Width;
        int textWidth = Math.Max(10, width - Theme.S(36));
        int h = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, Font,
            new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak).Height;
        return new Size(width, h + Theme.S(18));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        int h = GetPreferredSize(new Size(Width, 0)).Height;
        if (h != Height) Height = h;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var back = Theme.EffectiveBackColor(Parent, Theme.Surface);
        g.Clear(back);

        var (soft, strong) = kind switch
        {
            BannerKind.Success => (Theme.SuccessSoft, Theme.Success),
            BannerKind.Warning => (Theme.WarningSoft, Theme.Warning),
            BannerKind.Error => (Theme.DangerSoft, Theme.Danger),
            _ => (Theme.InfoSoft, Theme.Primary)
        };
        soft = Theme.Blend(back, soft, appear);
        strong = Theme.Blend(back, strong, appear);

        var rect = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = Theme.RoundedRect(rect, Theme.S(6f)))
        using (var brush = new SolidBrush(soft))
            g.FillPath(brush, path);

        using (var bar = new SolidBrush(strong))
            g.FillRectangle(bar, 0, Theme.S(6), Theme.S(3), Height - Theme.S(12));

        var textRect = new Rectangle(Theme.S(14), Theme.S(9), Width - Theme.S(26), Height - Theme.S(14));
        TextRenderer.DrawText(g, Text, Font, textRect, Theme.Blend(strong, Color.Black, 0.25f),
            TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Dashboard statistic tile.</summary>
public class StatCard : Control
{
    private string value = "—";
    private string caption = "";

    public StatCard(string title, string glyph, Color accent)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Text = title;
        Glyph = glyph;
        Accent = accent;
        Height = Theme.S(116);
        Margin = new Padding(0, 0, Theme.S(Theme.Space4), Theme.S(Theme.Space4));
        Dock = DockStyle.Fill;
    }

    public string Glyph { get; }
    public Color Accent { get; }

    public void SetValue(string newValue, string newCaption = "")
    {
        value = newValue;
        caption = newCaption;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.Clear(Theme.EffectiveBackColor(Parent, Theme.Background));

        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundedRect(rect, Theme.S(8f)))
        using (var brush = new SolidBrush(Theme.Surface))
        using (var pen = new Pen(Theme.Border))
        {
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }

        int pad = Theme.S(18);

        // Icon chip
        int chip = Theme.S(36);
        var chipRect = new Rectangle(Width - pad - chip, pad, chip, chip);
        using (var chipPath = Theme.RoundedRect(chipRect, Theme.S(8f)))
        using (var chipBrush = new SolidBrush(Theme.Blend(Accent, Color.White, 0.88f)))
            g.FillPath(chipBrush, chipPath);
        TextRenderer.DrawText(g, Glyph, Icons.Font, chipRect, Accent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        int textWidth = Width - pad * 2 - chip - Theme.S(8);
        TextRenderer.DrawText(g, Text.ToUpperInvariant(), Theme.Caption,
            new Rectangle(pad, pad, textWidth, Theme.S(18)), Theme.TextMuted,
            TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, value, Theme.Metric,
            new Rectangle(pad - Theme.S(2), pad + Theme.S(20), Width - pad * 2, Theme.S(42)), Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, caption, Theme.Small,
            new Rectangle(pad, Height - pad - Theme.S(18), Width - pad * 2, Theme.S(20)), Theme.TextMuted,
            TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Panel with double-buffered painting to reduce flicker during layout and transitions.</summary>
public class SmoothPanel : Panel
{
    public SmoothPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        DoubleBuffered = true;
        UpdateStyles();
    }
}

/// <summary>
/// Answer option rendered as a selectable card with a letter badge. Still a RadioButton, so the
/// selected answer is the real Checked state; the animation only affects how it is drawn.
/// </summary>
public class OptionCard : RadioButton
{
    private float hoverT;
    private float selectT;
    private Tween? hoverTween;
    private Tween? selectTween;

    public OptionCard(string letter)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Letter = letter;
        Font = Theme.OptionText;
        AutoSize = false;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 0, 0, Theme.S(Theme.Space3));
        BackColor = Theme.Surface;
    }

    public string Letter { get; }

    private int TextLeft => Theme.S(16) + Theme.S(34) + Theme.S(14);
    private int TextRightPad => Theme.S(52); // room for the selected check mark

    public int GetHeightForWidth(int width)
    {
        int textWidth = Math.Max(20, width - TextLeft - TextRightPad);
        int textHeight = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, Font,
            new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
        return Math.Max(Theme.S(58), textHeight + Theme.S(30));
    }

    protected override void OnMouseEnter(EventArgs e) { AnimateHover(1f); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { AnimateHover(0f); base.OnMouseLeave(e); }
    protected override void OnCheckedChanged(EventArgs e) { AnimateSelection(); base.OnCheckedChanged(e); }
    protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

    /// <summary>Jumps to the final look for the current state (used when a different question is loaded).</summary>
    public void CompleteAnimation()
    {
        selectTween?.Cancel();
        selectT = Checked ? 1f : 0f;
        Invalidate();
    }

    private void AnimateHover(float target)
    {
        hoverTween?.Cancel();
        float start = hoverT;
        hoverTween = Animator.Animate(target > start ? 110 : 170, v => { hoverT = start + (target - start) * v; Invalidate(); }, null, Easing.OutCubic, this);
    }

    private void AnimateSelection()
    {
        selectTween?.Cancel();
        float start = selectT, target = Checked ? 1f : 0f;
        // Selecting is quick and confident; the old selection lets go slightly faster.
        selectTween = Animator.Animate(Checked ? 200 : 150, v => { selectT = start + (target - start) * v; Invalidate(); }, null, Easing.OutCubic, this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.EffectiveBackColor(Parent, Theme.Surface));

        float h = Enabled ? hoverT : 0f;
        float s = selectT;
        Color fill = Theme.Blend(Enabled ? Theme.Blend(Theme.Surface, Theme.SurfaceAlt, h) : Theme.SurfaceAlt, Theme.PrimarySoft, s);
        Color border = Theme.Blend(Enabled ? Theme.Blend(Theme.Border, Theme.PrimarySoftBorder, h) : Theme.Border, Theme.Primary, s);
        float borderWidth = 1f + s;

        var rect = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);
        using (var path = Theme.RoundedRect(rect, Theme.S(8f)))
        {
            using var b = new SolidBrush(fill);
            using var p = new Pen(border, borderWidth);
            g.FillPath(b, path);
            g.DrawPath(p, path);
        }

        // Accent bar on the left edge grows in with the selection.
        if (s > 0.01f)
        {
            float barHeight = (Height - Theme.S(24f)) * s;
            var bar = new RectangleF(Theme.S(5f), (Height - barHeight) / 2f, Theme.S(3f), barHeight);
            using var barPath = Theme.RoundedRect(bar, Theme.S(1.5f));
            using var barBrush = new SolidBrush(Color.FromArgb((int)(255 * s), Theme.Primary));
            g.FillPath(barBrush, barPath);
        }

        // Letter badge
        int badge = Theme.S(34);
        var badgeRect = new RectangleF(Theme.S(16), Theme.S(12), badge, badge);
        using (var bb = new SolidBrush(Theme.Blend(Enabled ? Theme.Surface : Theme.Border, Theme.Primary, s)))
            g.FillEllipse(bb, badgeRect);
        using (var bp = new Pen(Theme.Blend(Theme.Blend(Theme.BorderStrong, Theme.PrimarySoftBorder, h), Theme.Primary, s), 1.2f))
            g.DrawEllipse(bp, badgeRect);
        TextRenderer.DrawText(g, Letter, Theme.BodyStrong, Rectangle.Round(badgeRect),
            Theme.Blend(Enabled ? Theme.TextSecondary : Theme.TextMuted, Color.White, s),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        // Selected indicator: a check mark that scales in on the right.
        if (s > 0.01f)
        {
            float size = Theme.S(24f) * (0.6f + 0.4f * s);
            float cx = Width - Theme.S(28f), cy = badgeRect.Y + badge / 2f;
            var circle = new RectangleF(cx - size / 2f, cy - size / 2f, size, size);
            using (var cb = new SolidBrush(Color.FromArgb((int)(255 * s), Theme.Primary)))
                g.FillEllipse(cb, circle);
            float k = size / 24f;
            using var check = new Pen(Color.FromArgb((int)(255 * s), Color.White), 2f * k)
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(check, new[]
            {
                new PointF(cx - 5.5f * k, cy + 0.2f * k),
                new PointF(cx - 1.5f * k, cy + 4f * k),
                new PointF(cx + 5.5f * k, cy - 4f * k)
            });
        }

        var textRect = new Rectangle(TextLeft, Theme.S(15), Width - TextLeft - TextRightPad, Height - Theme.S(22));
        TextRenderer.DrawText(g, Text, Font, textRect,
            Enabled ? Theme.Text : Theme.TextMuted,
            TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);

        if (Focused && ShowFocusCues)
        {
            using var fp = Theme.RoundedRect(RectangleF.Inflate(rect, -3f, -3f), Theme.S(6f));
            using var pen = new Pen(Color.FromArgb(120, Theme.Primary), 1.2f) { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, fp);
        }
    }
}

/// <summary>Navigation item in the dark admin sidebar.</summary>
public class SidebarButton : Button
{
    private bool hover;
    private bool active;

    public SidebarButton(string text, string glyph)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = text;
        Glyph = glyph;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Height = Theme.S(42);
        Dock = DockStyle.Top;
        Cursor = Cursors.Hand;
        Font = Theme.BodyStrong;
        TabStop = true;
    }

    public string Glyph { get; }

    public bool Active
    {
        get => active;
        set { active = value; Invalidate(); }
    }

    private float hoverT;
    private Tween? hoverTween;

    private void AnimateHover(bool on)
    {
        hover = on;
        hoverTween?.Cancel();
        float start = hoverT, end = on ? 1f : 0f;
        hoverTween = Animator.Animate(on ? 110 : 180, v => { hoverT = start + (end - start) * v; Invalidate(); }, null, Easing.OutCubic, this);
    }

    protected override void OnMouseEnter(EventArgs e) { AnimateHover(true); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { AnimateHover(false); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Sidebar);

        var rect = new RectangleF(Theme.S(10), Theme.S(2), Width - Theme.S(20), Height - Theme.S(4));
        if (active || hoverT > 0.01f)
        {
            using var path = Theme.RoundedRect(rect, Theme.S(6f));
            using var b = new SolidBrush(active ? Theme.SidebarActive : Theme.Blend(Theme.Sidebar, Theme.SidebarHover, hoverT));
            g.FillPath(b, path);
        }

        var color = active ? Color.White : Theme.Blend(Theme.SidebarText, Color.White, hoverT);
        TextRenderer.DrawText(g, Glyph, Icons.Font, new Rectangle(Theme.S(24), 0, Theme.S(24), Height), color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(Theme.S(56), 0, Width - Theme.S(64), Height), color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (Focused && ShowFocusCues)
        {
            using var fp = Theme.RoundedRect(RectangleF.Inflate(rect, -1.5f, -1.5f), Theme.S(5f));
            using var pen = new Pen(Color.FromArgb(160, Color.White), 1f) { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, fp);
        }
    }
}

/// <summary>Circular avatar showing initials.</summary>
public class Avatar : Control
{
    public Avatar(int size = 44)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Size = new Size(Theme.S(size), Theme.S(size));
        Font = Theme.H3;
    }

    public Color Fill { get; set; } = Theme.Primary;

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.EffectiveBackColor(Parent, Theme.Surface));
        using var b = new SolidBrush(Fill);
        g.FillEllipse(b, 0, 0, Width - 1, Height - 1);
        TextRenderer.DrawText(g, Initials(Text), Font, ClientRectangle, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    public static string Initials(string name)
    {
        var parts = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[^1][..1]).ToUpperInvariant()
        };
    }
}

/// <summary>Small rounded label used for timers and status chips.</summary>
public class Pill : Control
{
    private Color fill = Theme.PrimarySoft;
    private Color fore = Theme.Primary;

    public Pill()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Font = Theme.Timer;
        Height = Theme.S(40);
        Margin = new Padding(Theme.S(Theme.Space2), 0, 0, 0);
    }

    public string Glyph { get; set; } = "";

    /// <summary>Logical height (40 for header timers, smaller for inline tags).</summary>
    public int PillHeight { get; set; } = 40;

    private Color targetFill = Theme.PrimarySoft, targetFore = Theme.Primary;
    private Tween? colorTween;

    /// <summary>Changes colours with a short cross-fade (status changes read as a transition, not a jump).</summary>
    public void SetColors(Color background, Color foreground)
    {
        if (background == targetFill && foreground == targetFore) return;
        targetFill = background;
        targetFore = foreground;
        colorTween?.Cancel();
        Color fromFill = fill, fromFore = fore;
        colorTween = Animator.Animate(IsHandleCreated ? 220 : 0, v =>
        {
            fill = Theme.Blend(fromFill, background, v);
            fore = Theme.Blend(fromFore, foreground, v);
            Invalidate();
        }, null, Easing.OutCubic, this);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        int glyph = string.IsNullOrEmpty(Glyph) ? 0 : Theme.S(24);
        int pad = PillHeight >= 36 ? Theme.S(28) : Theme.S(20);
        return new Size(TextRenderer.MeasureText(Text, Font).Width + glyph + pad, Theme.S(PillHeight));
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        var preferred = GetPreferredSize(Size.Empty);
        if (preferred.Width > Width || preferred.Width < Width - Theme.S(24)) Width = preferred.Width; // avoid jitter as digits change
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.EffectiveBackColor(Parent, Theme.Surface));
        using (var path = Theme.RoundedRect(new RectangleF(0, 0, Width - 1, Height - 1), (Height - 1) / 2f))
        using (var b = new SolidBrush(fill))
            g.FillPath(b, path);

        int x = PillHeight >= 36 ? Theme.S(14) : Theme.S(10);
        if (!string.IsNullOrEmpty(Glyph))
        {
            TextRenderer.DrawText(g, Glyph, Icons.Font, new Rectangle(x, 0, Theme.S(22), Height), fore,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            x += Theme.S(24);
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x - Theme.S(10), Height), fore,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Horizontal 1px divider.</summary>
public class Divider : Control
{
    public Divider()
    {
        Height = 1;
        Dock = DockStyle.Top;
        BackColor = Theme.Border;
    }
}
