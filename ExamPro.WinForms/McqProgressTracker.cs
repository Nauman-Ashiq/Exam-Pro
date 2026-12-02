using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace ExamPro.WinForms;

public enum QuestionBoxStatus
{
    NotVisited,   // Gray
    Current,      // Blue
    Answered,     // Green
    TimeExpired,  // Red
    Locked        // Muted / Locked
}

public class QuestionBoxItem
{
    public int Index { get; set; }
    public int QuestionNumber => Index + 1;
    public int QuestionId { get; set; }
    public QuestionBoxStatus Status { get; set; } = QuestionBoxStatus.NotVisited;
    public RectangleF Bounds { get; set; }

    // Color transition animation
    public Color CurrentColor { get; set; }
    public Color TargetColor { get; set; }
    public Color PreviousColor { get; set; }
    public float ColorProgress { get; set; } = 1.0f;

    // Scale animation (pulse when marked answered)
    public float Scale { get; set; } = 1.0f;
    public float ScaleProgress { get; set; } = 1.0f;

    // Hover animation
    public bool IsHovered { get; set; }
    public float HoverProgress { get; set; } = 0.0f;

    // "Marked for review" flag (independent of answered/unanswered) and its scale-in animation
    public bool MarkedForReview { get; set; }
    public float MarkProgress { get; set; } = 0.0f;

    public QuestionBoxItem(int index, Color initialColor)
    {
        Index = index;
        CurrentColor = initialColor;
        TargetColor = initialColor;
        PreviousColor = initialColor;
    }

    public void SetTargetColor(Color newTarget)
    {
        if (TargetColor.ToArgb() == newTarget.ToArgb())
            return;

        PreviousColor = CurrentColor;
        TargetColor = newTarget;
        ColorProgress = 0.0f;
    }

    public void TriggerScalePulse()
    {
        ScaleProgress = 0.0f;
    }
}

public class McqProgressTracker : Control
{
    private readonly List<QuestionBoxItem> items = new();
    private int currentQuestionIndex = 0;
    private int answeredCount = 0;
    private int totalQuestions = 20;

    private readonly System.Windows.Forms.Timer animationTimer;
    private readonly ToolTip toolTip;
    private int hoveredIndex = -1;
    private string lastToolTipText = "";

    public event EventHandler<int>? QuestionClicked;
    public event EventHandler? PreferredHeightChanged;

    private bool isGridMode = false;

    // Current-question ring that glides from the previous question to the new one.
    private int ringIndex = 0;
    private RectangleF ringFrom;
    private float ringProgress = 1f;

    // Shared fonts: created once instead of on every paint (each paint used to allocate one per box).
    private static readonly Font SummaryFont = new("Segoe UI", 9.5f, FontStyle.Bold);
    private static readonly Font LegendFont = new("Segoe UI", 9.5f, FontStyle.Regular);
    private static readonly Font NumberFontLarge = new("Segoe UI", 11f, FontStyle.Bold);
    private static readonly Font NumberFontSmall = new("Segoe UI", 9.5f, FontStyle.Bold);

    // Color palette matching requirements
    public static readonly Color ColorAnswered = Color.FromArgb(34, 160, 80);        // Vibrant Green
    public static readonly Color ColorAnsweredBorder = Color.FromArgb(24, 130, 60);
    public static readonly Color ColorCurrent = Color.FromArgb(35, 75, 140);          // ExamCore Blue
    public static readonly Color ColorCurrentBorder = Color.FromArgb(20, 50, 105);
    public static readonly Color ColorNotVisited = Color.FromArgb(240, 243, 246);      // Clean Slate Gray
    public static readonly Color ColorNotVisitedBorder = Color.FromArgb(205, 212, 220);
    public static readonly Color ColorNotVisitedText = Color.FromArgb(70, 80, 95);
    public static readonly Color ColorExpired = Color.FromArgb(220, 38, 38);          // Alert Red
    public static readonly Color ColorExpiredBorder = Color.FromArgb(185, 28, 28);
    public static readonly Color ColorLocked = Color.FromArgb(229, 231, 235);         // Muted Gray
    public static readonly Color ColorLockedBorder = Color.FromArgb(209, 213, 219);
    public static readonly Color ColorLockedText = Color.FromArgb(156, 163, 175);
    public static readonly Color ColorReview = Color.FromArgb(245, 158, 11);          // Amber review flag

    public McqProgressTracker()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);

        DoubleBuffered = true;
        BackColor = Color.Transparent;

        toolTip = new ToolTip
        {
            InitialDelay = 150,
            ReshowDelay = 100,
            AutoPopDelay = 3000
        };

        animationTimer = new System.Windows.Forms.Timer
        {
            Interval = 16 // target ~60 FPS; WinForms timer is UI-thread driven
        };
        animationTimer.Tick += AnimationTimer_Tick;

        SetQuestionCount(20);
    }

    public void SetQuestionCount(int count)
    {
        totalQuestions = Math.Max(1, count);
        items.Clear();

        for (int i = 0; i < totalQuestions; i++)
        {
            Color initial = (i == currentQuestionIndex) ? ColorCurrent : ColorNotVisited;
            var item = new QuestionBoxItem(i, initial)
            {
                Status = (i == currentQuestionIndex) ? QuestionBoxStatus.Current : QuestionBoxStatus.NotVisited
            };
            items.Add(item);
        }

        RecalculateLayout();
        Invalidate();
    }

    public void SetCurrentIndex(int index)
    {
        if (index < 0 || index >= items.Count) return;

        currentQuestionIndex = index;
        if (index != ringIndex)
        {
            bool canAnimate = IsHandleCreated && Visible && items[index].Bounds.Width > 0;
            ringFrom = CurrentRingRect();
            ringIndex = index;
            ringProgress = canAnimate ? 0f : 1f;
        }

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];

            if (item.Status == QuestionBoxStatus.Answered)
            {
                // Stays answered (green)
                item.SetTargetColor(ColorAnswered);
            }
            else if (item.Status == QuestionBoxStatus.TimeExpired)
            {
                item.SetTargetColor(ColorExpired);
            }
            else if (item.Status == QuestionBoxStatus.Locked)
            {
                item.SetTargetColor(ColorLocked);
            }
            else if (i == currentQuestionIndex)
            {
                // Current question highlighted in blue
                item.Status = QuestionBoxStatus.Current;
                item.SetTargetColor(ColorCurrent);
            }
            else
            {
                // Not current and not answered: neutral. (SetStatus may have aimed it at the
                // current colour using the previous current index.)
                item.Status = QuestionBoxStatus.NotVisited;
                item.SetTargetColor(ColorNotVisited);
            }
        }

        StartAnimation();
        Invalidate();
    }

    public void SetStatus(int index, QuestionBoxStatus status)
    {
        if (index < 0 || index >= items.Count) return;

        var item = items[index];
        var oldStatus = item.Status;
        item.Status = status;

        Color targetColor = GetColorForStatus(status, index == currentQuestionIndex);
        item.SetTargetColor(targetColor);

        // If status changed to Answered, trigger scale bounce
        if (status == QuestionBoxStatus.Answered && oldStatus != QuestionBoxStatus.Answered)
        {
            item.TriggerScalePulse();
        }

        StartAnimation();
        Invalidate();
    }

    public void MarkAnswered(int index)
    {
        if (index < 0 || index >= items.Count) return;

        var item = items[index];
        item.Status = QuestionBoxStatus.Answered;
        item.SetTargetColor(ColorAnswered);
        item.TriggerScalePulse();

        StartAnimation();
        Invalidate();
    }

    public void MarkExpired(int index)
    {
        if (index < 0 || index >= items.Count) return;

        var item = items[index];
        item.Status = QuestionBoxStatus.TimeExpired;
        item.SetTargetColor(ColorExpired);

        StartAnimation();
        Invalidate();
    }

    public void MarkLocked(int index)
    {
        if (index < 0 || index >= items.Count) return;

        var item = items[index];
        item.Status = QuestionBoxStatus.Locked;
        item.SetTargetColor(ColorLocked);

        StartAnimation();
        Invalidate();
    }

    public void UpdateCounts(int answered, int currentQuestion)
    {
        answeredCount = answered;
        currentQuestionIndex = currentQuestion;
        Invalidate();
    }

    public void SetMarkedForReview(int index, bool marked)
    {
        if (index < 0 || index >= items.Count || items[index].MarkedForReview == marked) return;
        items[index].MarkedForReview = marked;
        if (!IsHandleCreated) items[index].MarkProgress = marked ? 1f : 0f;
        StartAnimation();
        Invalidate();
    }

    public bool IsMarkedForReview(int index) => index >= 0 && index < items.Count && items[index].MarkedForReview;

    private int MarkedCount
    {
        get { int n = 0; foreach (var i in items) if (i.MarkedForReview) n++; return n; }
    }

    private RectangleF CurrentRingRect()
    {
        if (ringIndex < 0 || ringIndex >= items.Count) return RectangleF.Empty;
        var target = items[ringIndex].Bounds;
        if (ringProgress >= 1f || ringFrom.Width <= 0) return target;
        float t = 1f - (float)Math.Pow(1f - ringProgress, 3); // ease-out cubic
        return new RectangleF(
            ringFrom.X + (target.X - ringFrom.X) * t,
            ringFrom.Y + (target.Y - ringFrom.Y) * t,
            ringFrom.Width + (target.Width - ringFrom.Width) * t,
            ringFrom.Height + (target.Height - ringFrom.Height) * t);
    }

    public QuestionBoxStatus GetStatus(int index)
    {
        if (index >= 0 && index < items.Count)
            return items[index].Status;
        return QuestionBoxStatus.NotVisited;
    }

    public bool IsQuestionAccessible(int index)
    {
        if (index < 0 || index >= items.Count) return false;
        var s = items[index].Status;
        return s != QuestionBoxStatus.TimeExpired && s != QuestionBoxStatus.Locked;
    }

    private Color GetColorForStatus(QuestionBoxStatus status, bool isCurrent)
    {
        return status switch
        {
            QuestionBoxStatus.Answered => ColorAnswered,
            QuestionBoxStatus.Current => ColorCurrent,
            QuestionBoxStatus.TimeExpired => ColorExpired,
            QuestionBoxStatus.Locked => ColorLocked,
            _ => isCurrent ? ColorCurrent : ColorNotVisited
        };
    }

    private void StartAnimation()
    {
        if (!animationTimer.Enabled)
        {
            animationTimer.Start();
        }
    }

    private void AnimationTimer_Tick(object? sender, EventArgs e)
    {
        bool stillAnimating = false;

        if (ringProgress < 1f)
        {
            ringProgress = Math.Min(1f, ringProgress + 0.09f);
            stillAnimating = true;
        }

        foreach (var item in items)
        {
            float markTarget = item.MarkedForReview ? 1f : 0f;
            if (Math.Abs(item.MarkProgress - markTarget) > 0.001f)
            {
                item.MarkProgress = markTarget > item.MarkProgress
                    ? Math.Min(1f, item.MarkProgress + 0.12f)
                    : Math.Max(0f, item.MarkProgress - 0.15f);
                stillAnimating = true;
            }

            // Color transition
            if (item.ColorProgress < 1.0f)
            {
                item.ColorProgress = Math.Min(1.0f, item.ColorProgress + 0.08f);
                float colorEase = item.ColorProgress * item.ColorProgress * (3f - 2f * item.ColorProgress); // smoothstep
                item.CurrentColor = InterpolateColor(item.PreviousColor, item.TargetColor, colorEase);
                stillAnimating = true;
            }

            // Scale pulse animation
            if (item.ScaleProgress < 1.0f)
            {
                item.ScaleProgress = Math.Min(1.0f, item.ScaleProgress + 0.08f);
                // Sine curve from 1.0 -> 1.20 -> 1.0
                item.Scale = 1.0f + 0.20f * (float)Math.Sin(item.ScaleProgress * Math.PI);
                stillAnimating = true;
            }
            else
            {
                item.Scale = 1.0f;
            }

            // Hover fade
            if (item.IsHovered && item.HoverProgress < 1.0f)
            {
                item.HoverProgress = Math.Min(1.0f, item.HoverProgress + 0.10f);
                stillAnimating = true;
            }
            else if (!item.IsHovered && item.HoverProgress > 0.0f)
            {
                item.HoverProgress = Math.Max(0.0f, item.HoverProgress - 0.10f);
                stillAnimating = true;
            }
        }

        Invalidate();

        if (!stillAnimating)
        {
            animationTimer.Stop();
        }
    }

    private static Color InterpolateColor(Color from, Color to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        int r = (int)(from.R + (to.R - from.R) * t);
        int g = (int)(from.G + (to.G - from.G) * t);
        int b = (int)(from.B + (to.B - from.B) * t);
        return Color.FromArgb(r, g, b);
    }

    public int GetPreferredHeight()
    {
        // In horizontal layout: Top Summary (32) + Gap (10) + Boxes (44) + Gap (10) + Legend (24) + padding(16) = 136px
        // In 5x4 Grid layout: Top Summary (32) + Gap (10) + 4 rows of boxes (4 * 40 + 3 * 8 = 184) + Gap (10) + Legend (24) + padding(16) = 276px
        return isGridMode ? 276 : 138;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        RecalculateLayout();
    }

    private void RecalculateLayout()
    {
        if (items.Count == 0 || ClientSize.Width <= 0 || ClientSize.Height <= 0)
            return;

        int width = ClientSize.Width;
        int count = items.Count;

        // Check if horizontal layout fits comfortably
        // 20 boxes with min size 34px and gap 6px = 20 * 34 + 19 * 6 = 794px + padding 30 = ~824px
        float minHorizontalWidth = count * 36f + (count - 1) * 6f + 32f;
        bool previousGridMode = isGridMode;
        isGridMode = width < minHorizontalWidth;

        if (previousGridMode != isGridMode)
        {
            PreferredHeightChanged?.Invoke(this, EventArgs.Empty);
        }

        ringProgress = 1f; // boxes moved: snap the ring instead of animating across a relayout

        float topSummaryHeight = 32f;
        float gapSummaryToBoxes = 10f;
        float startY = 8f + topSummaryHeight + gapSummaryToBoxes;

        if (!isGridMode)
        {
            // SINGLE HORIZONTAL ROW (1 .. 20)
            float availableWidth = width - 32f;
            float spacing = 8f;
            float totalSpacings = (count - 1) * spacing;
            float boxWidth = (availableWidth - totalSpacings) / count;

            boxWidth = Math.Clamp(boxWidth, 34f, 48f);
            float boxHeight = boxWidth;

            float totalBoxesWidth = count * boxWidth + (count - 1) * spacing;
            float startX = Math.Max(16f, (width - totalBoxesWidth) / 2f);

            for (int i = 0; i < count; i++)
            {
                float x = startX + i * (boxWidth + spacing);
                items[i].Bounds = new RectangleF(x, startY, boxWidth, boxHeight);
            }
        }
        else
        {
            // COMPACT GRID: 5 columns × 4 rows (or dynamic grid)
            int cols = 5;
            int rows = (int)Math.Ceiling((double)count / cols);

            float boxWidth = 44f;
            float boxHeight = 40f;
            float spacingX = 14f;
            float spacingY = 8f;

            float totalGridWidth = cols * boxWidth + (cols - 1) * spacingX;
            float startX = Math.Max(16f, (width - totalGridWidth) / 2f);

            for (int i = 0; i < count; i++)
            {
                int col = i % cols;
                int row = i / cols;

                float x = startX + col * (boxWidth + spacingX);
                float y = startY + row * (boxHeight + spacingY);

                items[i].Bounds = new RectangleF(x, y, boxWidth, boxHeight);
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        int width = ClientSize.Width;

        // 1. DRAW PROGRESS SUMMARY (Above Tracker)
        DrawSummaryBar(g, width);

        // 2. DRAW NUMBERED QUESTION BOXES
        foreach (var item in items)
        {
            DrawQuestionBox(g, item);
        }

        // Current question: a ring that glides between boxes when the question changes.
        var ring = CurrentRingRect();
        if (ring.Width > 0)
        {
            ring.Inflate(4f, 4f);
            using var ringPath = CreateRoundedRectanglePath(ring, 10f);
            using var ringPen = new Pen(Color.FromArgb(200, ColorCurrent), 2f);
            g.DrawPath(ringPen, ringPath);
        }

        // 3. DRAW LEGEND (Below Tracker)
        DrawLegendBar(g, width);
    }

    private void DrawSummaryBar(Graphics g, int width)
    {
        float barY = 8f;
        float barHeight = 28f;

        int unansweredCount = Math.Max(0, totalQuestions - answeredCount);
        int currentDisplayNum = currentQuestionIndex + 1;

        string answeredText = $"Answered: {answeredCount} / {totalQuestions}";
        string unansweredText = $"Unanswered: {unansweredCount}";
        string currentText = $"Current Question: {currentDisplayNum} / {totalQuestions}";
        string reviewText = $"For review: {MarkedCount}";

        var font = SummaryFont;

        // Calculate card widths
        SizeF sizeA = g.MeasureString(answeredText, font);
        SizeF sizeU = g.MeasureString(unansweredText, font);
        SizeF sizeC = g.MeasureString(currentText, font);
        SizeF sizeR = g.MeasureString(reviewText, font);

        float cardPadX = 14f;
        float cardWidthA = sizeA.Width + cardPadX * 2 + 16f;
        float cardWidthU = sizeU.Width + cardPadX * 2 + 16f;
        float cardWidthC = sizeC.Width + cardPadX * 2 + 16f;
        float cardWidthR = sizeR.Width + cardPadX * 2 + 16f;

        float gap = 12f;
        float totalCardsWidth = cardWidthA + cardWidthU + cardWidthC + cardWidthR + gap * 3;
        float startX = Math.Max(16f, (width - totalCardsWidth) / 2f);

        // Card 1: Answered
        var rectA = new RectangleF(startX, barY, cardWidthA, barHeight);
        DrawBadgeCard(g, rectA, Color.FromArgb(238, 252, 242), Color.FromArgb(170, 225, 185), Color.FromArgb(20, 110, 45), ColorAnswered, answeredText, font);

        // Card 2: Unanswered
        var rectU = new RectangleF(rectA.Right + gap, barY, cardWidthU, barHeight);
        DrawBadgeCard(g, rectU, Color.FromArgb(245, 247, 250), Color.FromArgb(215, 220, 228), Color.FromArgb(70, 80, 95), Color.FromArgb(140, 150, 165), unansweredText, font);

        // Card 3: Current Question
        var rectC = new RectangleF(rectU.Right + gap, barY, cardWidthC, barHeight);
        DrawBadgeCard(g, rectC, Color.FromArgb(238, 245, 255), Color.FromArgb(185, 210, 248), Color.FromArgb(25, 65, 130), ColorCurrent, currentText, font);

        // Card 4: Marked for review
        var rectR = new RectangleF(rectC.Right + gap, barY, cardWidthR, barHeight);
        DrawBadgeCard(g, rectR, Color.FromArgb(255, 251, 235), Color.FromArgb(252, 211, 77), Color.FromArgb(146, 64, 14), ColorReview, reviewText, font);
    }

    private static void DrawBadgeCard(Graphics g, RectangleF rect, Color bg, Color border, Color textColor, Color dotColor, string text, Font font)
    {
        using var path = CreateRoundedRectanglePath(rect, 6f);
        using var brush = new SolidBrush(bg);
        using var pen = new Pen(border, 1f);

        g.FillPath(brush, path);
        g.DrawPath(pen, path);

        // Status indicator dot
        float dotSize = 8f;
        float dotX = rect.X + 10f;
        float dotY = rect.Y + (rect.Height - dotSize) / 2f;
        using var dotBrush = new SolidBrush(dotColor);
        g.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);

        // Text
        using var textBrush = new SolidBrush(textColor);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center
        };

        var textRect = new RectangleF(dotX + dotSize + 6f, rect.Y, rect.Width - (dotSize + 20f), rect.Height);
        g.DrawString(text, font, textBrush, textRect, format);
    }

    private void DrawQuestionBox(Graphics g, QuestionBoxItem item)
    {
        var bounds = item.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        var center = new PointF(bounds.X + bounds.Width / 2f, bounds.Y + bounds.Height / 2f);

        // Save original graphics state for scaling
        var state = g.Save();

        // Apply scale pulse animation if applicable
        if (Math.Abs(item.Scale - 1.0f) > 0.001f)
        {
            g.TranslateTransform(center.X, center.Y);
            g.ScaleTransform(item.Scale, item.Scale);
            g.TranslateTransform(-center.X, -center.Y);
        }

        // Draw hover glow if hovered & accessible
        if (item.HoverProgress > 0.0f && item.Status != QuestionBoxStatus.TimeExpired && item.Status != QuestionBoxStatus.Locked)
        {
            var glowRect = RectangleF.Inflate(bounds, 3f * item.HoverProgress, 3f * item.HoverProgress);
            using var glowPath = CreateRoundedRectanglePath(glowRect, 9f);
            using var glowBrush = new SolidBrush(Color.FromArgb((int)(60 * item.HoverProgress), ColorCurrent));
            g.FillPath(glowBrush, glowPath);
        }

        // Box Path
        using var boxPath = CreateRoundedRectanglePath(bounds, 7f);

        // Determine background and border colors
        Color fillColor = item.CurrentColor;
        Color borderColor = GetBorderColor(item.Status);
        // Text follows the fill as it fades (white on dark fills, dark on light ones), so the
        // number never disappears into a half-faded background.
        Color textColor = item.Status == QuestionBoxStatus.Locked ? ColorLockedText
            : item.CurrentColor.GetBrightness() < 0.62f ? Color.White : ColorNotVisitedText;

        // Subtle hover brightness lift
        if (item.HoverProgress > 0.0f && item.Status != QuestionBoxStatus.TimeExpired && item.Status != QuestionBoxStatus.Locked)
        {
            fillColor = LightenColor(fillColor, 0.15f * item.HoverProgress);
        }

        using (var fillBrush = new SolidBrush(fillColor))
        {
            g.FillPath(fillBrush, boxPath);
        }

        // Border
        float borderWidth = (item.Index == currentQuestionIndex) ? 2.2f : 1.2f;
        using (var borderPen = new Pen(borderColor, borderWidth))
        {
            g.DrawPath(borderPen, boxPath);
        }

        // Number Text
        var font = bounds.Width > 40 ? NumberFontLarge : NumberFontSmall;
        using (var textBrush = new SolidBrush(textColor))
        using (var sf = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        })
        {
            g.DrawString(item.QuestionNumber.ToString(), font, textBrush, bounds, sf);
        }

        // Review flag: amber dot on the top-right corner, scales in/out.
        if (item.MarkProgress > 0.01f)
        {
            float r = 5.5f * item.MarkProgress;
            var dot = new RectangleF(bounds.Right - 2f - r, bounds.Top + 2f - r, r * 2f, r * 2f);
            using var dotBrush = new SolidBrush(ColorReview);
            using var dotPen = new Pen(Color.White, 1.6f);
            g.FillEllipse(dotBrush, dot);
            g.DrawEllipse(dotPen, dot);
        }

        g.Restore(state);
    }

    private void DrawLegendBar(Graphics g, int width)
    {
        // Compute bottom Y for legend
        float boxesBottom = 0f;
        foreach (var item in items)
        {
            if (item.Bounds.Bottom > boxesBottom)
                boxesBottom = item.Bounds.Bottom;
        }

        float legendY = boxesBottom + 12f;
        float dotSize = 10f;

        (Color Color, string Label)[] legendItems =
        {
            (ColorAnswered, "Answered"),
            (ColorCurrent, "Current"),
            (ColorNotVisited, "Not Visited"),
            (ColorExpired, "Time Expired"),
            (ColorLocked, "Locked"),
            (ColorReview, "Marked for review")
        };

        var font = LegendFont;
        using var textBrush = new SolidBrush(Color.FromArgb(55, 65, 81));
        using var sepBrush = new SolidBrush(Color.FromArgb(200, 205, 215));

        // Measure total width of legend
        float totalWidth = 0f;
        float[] itemWidths = new float[legendItems.Length];

        for (int i = 0; i < legendItems.Length; i++)
        {
            var size = g.MeasureString(legendItems[i].Label, font);
            itemWidths[i] = dotSize + 6f + size.Width;
            totalWidth += itemWidths[i];
            if (i < legendItems.Length - 1)
                totalWidth += 20f; // spacing between items
        }

        float startX = Math.Max(16f, (width - totalWidth) / 2f);
        float currentX = startX;

        for (int i = 0; i < legendItems.Length; i++)
        {
            var item = legendItems[i];

            // Indicator circle
            float dotY = legendY + 4f;
            using (var dotBrush = new SolidBrush(item.Color))
            {
                g.FillEllipse(dotBrush, currentX, dotY, dotSize, dotSize);
            }

            // Border around dot
            Color dotBorder = item.Color == ColorNotVisited ? ColorNotVisitedBorder : Color.FromArgb(40, 0, 0, 0);
            using (var dotPen = new Pen(dotBorder, 1f))
            {
                g.DrawEllipse(dotPen, currentX, dotY, dotSize, dotSize);
            }

            // Label text
            g.DrawString(item.Label, font, textBrush, currentX + dotSize + 6f, legendY);

            currentX += itemWidths[i];

            // Separator |
            if (i < legendItems.Length - 1)
            {
                g.DrawString("|", font, sepBrush, currentX + 6f, legendY);
                currentX += 20f;
            }
        }
    }

    private static Color GetBorderColor(QuestionBoxStatus status)
    {
        return status switch
        {
            QuestionBoxStatus.Answered => ColorAnsweredBorder,
            QuestionBoxStatus.Current => ColorCurrentBorder,
            QuestionBoxStatus.TimeExpired => ColorExpiredBorder,
            QuestionBoxStatus.Locked => ColorLockedBorder,
            _ => ColorNotVisitedBorder
        };
    }

    private static Color GetTextColor(QuestionBoxStatus status)
    {
        return status switch
        {
            QuestionBoxStatus.Answered => Color.White,
            QuestionBoxStatus.Current => Color.White,
            QuestionBoxStatus.TimeExpired => Color.White,
            QuestionBoxStatus.Locked => ColorLockedText,
            _ => ColorNotVisitedText
        };
    }

    private static Color LightenColor(Color c, float amount)
    {
        amount = Math.Clamp(amount, 0f, 1f);
        int r = (int)(c.R + (255 - c.R) * amount);
        int g = (int)(c.G + (255 - c.G) * amount);
        int b = (int)(c.B + (255 - c.B) * amount);
        return Color.FromArgb(r, g, b);
    }

    private static GraphicsPath CreateRoundedRectanglePath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float diameter = radius * 2f;

        if (rect.Width < diameter || rect.Height < diameter)
        {
            path.AddRectangle(rect);
            return path;
        }

        var arc = new RectangleF(rect.Location, new SizeF(diameter, diameter));

        // Top-left
        path.AddArc(arc, 180, 90);

        // Top-right
        arc.X = rect.Right - diameter;
        path.AddArc(arc, 270, 90);

        // Bottom-right
        arc.Y = rect.Bottom - diameter;
        path.AddArc(arc, 0, 90);

        // Bottom-left
        arc.X = rect.Left;
        path.AddArc(arc, 90, 90);

        path.CloseFigure();
        return path;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        int newHoveredIndex = -1;

        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Bounds.Contains(e.Location))
            {
                newHoveredIndex = i;
                break;
            }
        }

        if (newHoveredIndex != hoveredIndex)
        {
            if (hoveredIndex >= 0 && hoveredIndex < items.Count)
            {
                items[hoveredIndex].IsHovered = false;
            }

            hoveredIndex = newHoveredIndex;

            if (hoveredIndex >= 0 && hoveredIndex < items.Count)
            {
                var item = items[hoveredIndex];
                item.IsHovered = true;

                // Cursor & ToolTip based on accessibility
                if (item.Status == QuestionBoxStatus.TimeExpired)
                {
                    Cursor = Cursors.No;
                    ShowToolTip($"Question {item.QuestionNumber} - Time Expired (Locked)");
                }
                else if (item.Status == QuestionBoxStatus.Locked)
                {
                    Cursor = Cursors.No;
                    ShowToolTip($"Question {item.QuestionNumber} - Locked (Examination Rule)");
                }
                else if (item.Status == QuestionBoxStatus.Answered)
                {
                    Cursor = Cursors.Hand;
                    ShowToolTip($"Question {item.QuestionNumber} - Answered & Saved{(item.MarkedForReview ? ", marked for review" : "")} (Click to view)");
                }
                else if (item.Status == QuestionBoxStatus.Current)
                {
                    Cursor = Cursors.Hand;
                    ShowToolTip($"Question {item.QuestionNumber} - Current Question");
                }
                else
                {
                    Cursor = Cursors.Hand;
                    ShowToolTip($"Question {item.QuestionNumber} - Not Visited (Click to jump)");
                }
            }
            else
            {
                Cursor = Cursors.Default;
                toolTip.Hide(this);
                lastToolTipText = "";
            }

            StartAnimation();
            Invalidate();
        }
    }

    private void ShowToolTip(string text)
    {
        if (lastToolTipText != text)
        {
            lastToolTipText = text;
            toolTip.SetToolTip(this, text);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);

        if (hoveredIndex >= 0 && hoveredIndex < items.Count)
        {
            items[hoveredIndex].IsHovered = false;
            hoveredIndex = -1;
            Cursor = Cursors.Default;
            toolTip.Hide(this);
            lastToolTipText = "";

            StartAnimation();
            Invalidate();
        }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);

        if (e.Button != MouseButtons.Left)
            return;

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Bounds.Contains(e.Location))
            {
                // Requirement: "Do not allow clicking on locked or expired questions."
                if (item.Status == QuestionBoxStatus.TimeExpired || item.Status == QuestionBoxStatus.Locked)
                {
                    // Locked or expired: ignore click
                    return;
                }

                QuestionClicked?.Invoke(this, item.Index);
                break;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            animationTimer.Stop();
            animationTimer.Dispose();
            toolTip.Dispose();
        }
        base.Dispose(disposing);
    }
}
