using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace ExamPro.WinForms.Ui;

/// <summary>Easing curves. Input and output are 0..1.</summary>
public static class Easing
{
    public static float Linear(float t) => t;
    public static float OutQuad(float t) => 1f - (1f - t) * (1f - t);
    public static float OutCubic(float t) { float u = 1f - t; return 1f - u * u * u; }
    public static float InCubic(float t) => t * t * t;
    public static float InOutCubic(float t) => t < 0.5f ? 4f * t * t * t : 1f - MathF.Pow(-2f * t + 2f, 3f) / 2f;
}

/// <summary>A running animation. Cancel stops it where it is; Finish jumps to the end and runs the completion.</summary>
public sealed class Tween
{
    internal readonly double DurationMs;
    internal readonly Action<float> Update;
    internal readonly Action? Completed;
    internal readonly Func<float, float> Ease;
    internal readonly Control? Owner;
    internal readonly bool Repeat;
    internal double StartMs;

    internal Tween(double durationMs, Action<float> update, Action? completed, Func<float, float> ease, Control? owner, bool repeat)
    {
        DurationMs = Math.Max(1, durationMs);
        Update = update;
        Completed = completed;
        Ease = ease;
        Owner = owner;
        Repeat = repeat;
    }

    public bool IsRunning { get; internal set; }

    public void Cancel() => Animator.Remove(this, runToEnd: false);
    public void Finish() => Animator.Remove(this, runToEnd: true);
}

/// <summary>
/// One shared UI-thread frame clock for every animation in the app. Progress is computed from
/// elapsed time, so a slow frame skips ahead instead of making the animation (or the exam) slower.
/// The timer only runs while something is animating. Nothing here blocks or sleeps.
/// </summary>
public static class Animator
{
    private static readonly List<Tween> tweens = new();
    private static readonly Stopwatch clock = Stopwatch.StartNew();
    private static System.Windows.Forms.Timer? timer;

    /// <summary>Follows the Windows "Animation effects" setting; when off, every animation jumps to its end state.</summary>
    public static bool Enabled { get; set; } = SystemInformation.UIEffectsEnabled;

    private static double Now => clock.Elapsed.TotalMilliseconds;

    /// <summary>Calls <paramref name="update"/> with eased progress 0..1 on each frame, then <paramref name="completed"/>.
    /// Stops silently if <paramref name="owner"/> is disposed.</summary>
    public static Tween Animate(double durationMs, Action<float> update, Action? completed = null,
        Func<float, float>? easing = null, Control? owner = null)
    {
        var tween = new Tween(durationMs, update, completed, easing ?? Easing.OutCubic, owner, repeat: false);
        if (!Enabled || durationMs <= 0)
        {
            update(1f);
            completed?.Invoke();
            return tween;
        }

        tween.StartMs = Now;
        tween.IsRunning = true;
        tweens.Add(tween);
        update(tween.Ease(0f));
        EnsureTimer();
        return tween;
    }

    /// <summary>Repeats forever (until cancelled) with linear phase 0..1 per period. Used for loading spinners.</summary>
    public static Tween Loop(double periodMs, Action<float> update, Control owner)
    {
        var tween = new Tween(periodMs, update, null, Easing.Linear, owner, repeat: true);
        update(0f);
        if (!Enabled) return tween;

        tween.StartMs = Now;
        tween.IsRunning = true;
        tweens.Add(tween);
        EnsureTimer();
        return tween;
    }

    internal static void Remove(Tween tween, bool runToEnd)
    {
        if (!tween.IsRunning) return;
        tween.IsRunning = false;
        tweens.Remove(tween);
        if (runToEnd && !tween.Repeat)
        {
            tween.Update(1f);
            tween.Completed?.Invoke();
        }
    }

    private static void EnsureTimer()
    {
        if (timer == null)
        {
            // ~60 FPS; a WinForms timer ticks on the UI thread, so animations never race the exam logic.
            timer = new System.Windows.Forms.Timer { Interval = 15 };
            timer.Tick += (_, _) => Tick();
        }
        if (!timer.Enabled) timer.Start();
    }

    private static void Tick()
    {
        double now = Now;
        // Copy: callbacks may start or cancel animations.
        foreach (var tween in tweens.ToArray())
        {
            if (!tween.IsRunning) continue;
            if (tween.Owner is { IsDisposed: true } or { Disposing: true })
            {
                tween.IsRunning = false;
                tweens.Remove(tween);
                continue;
            }

            double elapsed = now - tween.StartMs;
            if (tween.Repeat)
            {
                tween.Update((float)(elapsed % tween.DurationMs / tween.DurationMs));
                continue;
            }

            float p = (float)Math.Clamp(elapsed / tween.DurationMs, 0, 1);
            if (p >= 1f)
            {
                tween.IsRunning = false;
                tweens.Remove(tween);
                tween.Update(1f);
                tween.Completed?.Invoke();
            }
            else
            {
                tween.Update(tween.Ease(p));
            }
        }

        if (tweens.Count == 0) timer!.Stop();
    }
}

/// <summary>Fades top-level windows in. Uses Form.Opacity only while fading; at 1.0 the window is a normal window again.</summary>
public static class WindowFader
{
    /// <summary>Makes the form fade in when it is first shown.</summary>
    public static void FadeInOnShow(Form form, double durationMs = 200, Action? completed = null)
    {
        if (!Animator.Enabled)
        {
            if (completed != null) form.Shown += (_, _) => completed();
            return;
        }

        form.Opacity = 0;
        form.Shown += (_, _) => FadeIn(form, durationMs, completed);
    }

    /// <summary>Fades a visible form from its current opacity to fully opaque.</summary>
    public static void FadeIn(Form form, double durationMs = 200, Action? completed = null)
    {
        double start = form.Opacity;
        Animator.Animate(durationMs,
            v => { if (!form.IsDisposed) form.Opacity = start + (1 - start) * v; },
            () =>
            {
                if (!form.IsDisposed) form.Opacity = 1;
                completed?.Invoke();
            },
            Easing.OutCubic, form);
    }

    /// <summary>Shows a hidden form with a short fade.</summary>
    public static void ShowFaded(Form form, double durationMs = 180)
    {
        if (form.Visible || form.IsDisposed) return; // already on screen: never flash it out
        if (Animator.Enabled) form.Opacity = 0;
        form.Show();
        if (Animator.Enabled) FadeIn(form, durationMs);
    }
}

public enum TransitionAxis { Horizontal, Vertical }

/// <summary>
/// Animated content change for one area of a window ("shared axis" style: the old content slides a
/// little and fades out, then the new content slides in from the other side and fades in).
///
/// The change itself is applied immediately and synchronously: real controls are updated first,
/// and only cached snapshots are animated on a lightweight overlay. Navigation and answer state are
/// therefore never delayed by the animation. Starting a new transition while one runs continues
/// from the frame currently on screen, so rapid clicking never queues up animations.
/// </summary>
public sealed class ContentTransition : IDisposable
{
    private const double RapidThresholdMs = 120;

    private readonly Control host;
    private TransitionSurface? surface;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double lastRunMs = double.MinValue;

    /// <param name="host">The area to animate. The overlay covers exactly its client area.</param>
    public ContentTransition(Control host)
    {
        this.host = host;
        host.Resize += (_, _) => Finish();
    }

    public bool IsRunning => surface?.IsRunning == true;

    /// <summary>Raised when a click lands on the overlay. The transition has already finished; the
    /// argument is the real control under the mouse. If unhandled, radio buttons and buttons get the click.</summary>
    public event EventHandler<Control>? ClickThrough;

    /// <summary>Ends a running transition immediately and shows the real controls.</summary>
    public void Finish() => surface?.Stop();

    /// <param name="change">Updates the real controls. Always runs, animated or not.</param>
    /// <param name="target">The control inside the host to snapshot (e.g. a card); null snapshots the whole host.</param>
    /// <param name="direction">+1: forward (old leaves left/up, new enters from right/below); -1: backward.</param>
    public void Run(Action change, Control? target, int direction, TransitionAxis axis = TransitionAxis.Horizontal,
        int distance = 40, double durationMs = 240)
    {
        var form = host.FindForm();
        bool animate = Animator.Enabled && form != null && form.Visible && form.WindowState != FormWindowState.Minimized &&
                       host.IsHandleCreated && host.Visible && host.ClientSize.Width > 0 && host.ClientSize.Height > 0;

        // Clicks or key repeats faster than a transition can be seen: swap instantly instead of
        // animating every step, so rapid navigation stays as cheap as possible.
        double now = clock.Elapsed.TotalMilliseconds;
        bool rapid = now - lastRunMs < RapidThresholdMs; // stays instant until the clicks slow down
        lastRunMs = now;

        if (!animate || rapid)
        {
            surface?.Stop();
            change();
            return;
        }

        if (surface == null || surface.IsDisposed)
        {
            surface = new TransitionSurface(this) { Visible = false };
            form!.Controls.Add(surface);
        }

        Bitmap? from = null;
        Point fromLocation = Point.Empty;
        if (surface.IsRunning)
            from = surface.CaptureFrame();          // continue from what is on screen right now
        else
            (from, fromLocation) = Capture(target);

        surface.Bounds = form!.RectangleToClient(host.RectangleToScreen(host.ClientRectangle));
        surface.BackColor = Theme.EffectiveBackColor(target?.Parent ?? host, Theme.Background);
        surface.ShowStatic(from, fromLocation);

        try
        {
            change();
            host.PerformLayout();
            target?.Parent?.PerformLayout();
        }
        catch
        {
            surface.Stop();
            throw;
        }

        var (to, toLocation) = Capture(target);
        if (to == null)
        {
            surface.Stop();
            return;
        }

        surface.Play(to, toLocation, direction == 0 ? 1 : Math.Sign(direction), axis, Theme.S(distance), durationMs);
    }

    private (Bitmap? Image, Point Location) Capture(Control? target)
    {
        var control = target ?? host;
        if (control.Width <= 0 || control.Height <= 0 || !control.Visible) return (null, Point.Empty);

        var bitmap = new Bitmap(control.Width, control.Height, PixelFormat.Format32bppPArgb);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        // Hosts are plain borderless panels, so their snapshot starts at the client origin.
        var location = control == host ? Point.Empty : host.PointToClient(control.PointToScreen(Point.Empty));
        return (bitmap, location);
    }

    internal void RaiseClickThrough(Point screenPoint)
    {
        Control target = host;
        while (true)
        {
            var child = target.GetChildAtPoint(target.PointToClient(screenPoint), GetChildAtPointSkip.Invisible | GetChildAtPointSkip.Disabled);
            if (child == null) break;
            target = child;
        }

        if (ClickThrough != null)
        {
            ClickThrough(this, target);
            return;
        }

        switch (target)
        {
            case RadioButton { Enabled: true } radio:
                radio.Focus();
                radio.Checked = true;
                break;
            case Button { Enabled: true } button:
                button.PerformClick();
                break;
        }
    }

    public void Dispose()
    {
        surface?.Stop();
        surface?.Dispose();
        surface = null;
    }

    /// <summary>The overlay. Paints at most two cached bitmaps per frame: cheap enough for 60 FPS at full screen.</summary>
    private sealed class TransitionSurface : Control
    {
        private const float ExitPortion = 0.38f; // share of the duration used by the outgoing content

        private readonly ContentTransition owner;
        private Bitmap? from, to;
        private Point fromLocation, toLocation;
        private int direction, distance;
        private TransitionAxis axis;
        private float progress;
        private Tween? tween;

        public TransitionSurface(ContentTransition owner)
        {
            this.owner = owner;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            TabStop = false;
        }

        public bool IsRunning => Visible && tween?.IsRunning == true;

        public void ShowStatic(Bitmap? image, Point location)
        {
            tween?.Cancel();
            ReplaceBitmaps(image, null);
            fromLocation = location;
            progress = 0f;
            Visible = true;
            BringToFront();
            Update(); // paint the old content now, before the real controls change underneath
        }

        public void Play(Bitmap image, Point location, int direction, TransitionAxis axis, int distance, double durationMs)
        {
            ReplaceBitmaps(from, image);
            toLocation = location;
            this.direction = direction;
            this.axis = axis;
            this.distance = distance;
            tween = Animator.Animate(durationMs, v => { progress = v; Invalidate(); }, Stop, Easing.Linear, this);
        }

        public void Stop()
        {
            tween?.Cancel();
            tween = null;
            if (Visible) Visible = false;
            ReplaceBitmaps(null, null);
        }

        public Bitmap CaptureFrame()
        {
            var bitmap = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bitmap);
            PaintFrame(g);
            return bitmap;
        }

        private void ReplaceBitmaps(Bitmap? newFrom, Bitmap? newTo)
        {
            if (from != null && from != newFrom && from != newTo) from.Dispose();
            if (to != null && to != newFrom && to != newTo) to.Dispose();
            from = newFrom;
            to = newTo;
        }

        protected override void OnPaint(PaintEventArgs e) => PaintFrame(e.Graphics);

        private void PaintFrame(Graphics g)
        {
            g.Clear(BackColor);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;

            if (to == null)
            {
                Draw(g, from, fromLocation, 0, 0f);
                return;
            }

            if (progress < ExitPortion)
            {
                float p = Easing.InOutCubic(progress / ExitPortion);
                Draw(g, from, fromLocation, (int)Math.Round(-direction * distance * p), p);
            }
            else
            {
                float p = Easing.OutCubic((progress - ExitPortion) / (1f - ExitPortion));
                Draw(g, to, toLocation, (int)Math.Round(direction * distance * (1f - p)), 1f - p);
            }
        }

        // Content on a plain background: fading the content is the same as washing it with the
        // background colour, which is far cheaper than per-pixel alpha blending of the bitmap.
        private void Draw(Graphics g, Bitmap? image, Point location, int offset, float fade)
        {
            if (image == null) return;
            int x = location.X + (axis == TransitionAxis.Horizontal ? offset : 0);
            int y = location.Y + (axis == TransitionAxis.Vertical ? offset : 0);
            g.DrawImageUnscaled(image, x, y);
            if (fade > 0.002f)
            {
                using var wash = new SolidBrush(Color.FromArgb((int)Math.Round(Math.Clamp(fade, 0f, 1f) * 255), BackColor));
                g.FillRectangle(wash, x, y, image.Width, image.Height);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            // Never let the animation swallow a click: finish now and pass the click to the real control.
            var screen = PointToScreen(e.Location);
            Stop();
            if (e.Button == MouseButtons.Left) owner.RaiseClickThrough(screen);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Stop();
            base.OnMouseWheel(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tween?.Cancel();
                ReplaceBitmaps(null, null);
            }
            base.Dispose(disposing);
        }
    }
}

/// <summary>Single-line status text that fades in whenever it changes. Double-buffered, no flicker.</summary>
public class StatusText : Control
{
    private Color targetColor = Theme.TextMuted;
    private float appear = 1f;
    private Tween? tween;

    public StatusText()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Theme.Body;
        TabStop = false;
    }

    public ContentAlignment TextAlign { get; set; } = ContentAlignment.MiddleCenter;

    public void Set(string text, Color color)
    {
        if (Text == text && targetColor == color) return;
        Text = text;
        targetColor = color;
        tween?.Cancel();
        tween = Animator.Animate(220, v => { appear = v; Invalidate(); }, null, Easing.OutCubic, this);
    }

    public void Clear() => Set("", targetColor);

    protected override void OnPaint(PaintEventArgs e)
    {
        var back = Theme.EffectiveBackColor(this, Theme.Surface);
        e.Graphics.Clear(back);
        if (string.IsNullOrEmpty(Text)) return;

        var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                    (TextAlign is ContentAlignment.MiddleLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
        // Rises 4px while fading in.
        var rect = new Rectangle(0, (int)Math.Round(Theme.S(4) * (1f - appear)), Width, Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, rect, Theme.Blend(back, targetColor, appear), flags);
    }
}
