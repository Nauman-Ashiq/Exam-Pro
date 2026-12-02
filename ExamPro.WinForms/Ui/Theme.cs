using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ExamPro.WinForms.Ui;

/// <summary>
/// ExamCore design system: one palette, one type scale and one spacing scale for every screen.
/// Fonts are created once and shared; never dispose them.
/// </summary>
public static class Theme
{
    // ------------------------------------------------------------------ Palette
    // Brand
    public static readonly Color Primary = Color.FromArgb(35, 75, 140);        // ExamCore blue (brand colour)
    public static readonly Color PrimaryHover = Color.FromArgb(28, 63, 120);
    public static readonly Color PrimaryPressed = Color.FromArgb(22, 51, 99);
    public static readonly Color PrimarySoft = Color.FromArgb(232, 239, 250);
    public static readonly Color PrimarySoftBorder = Color.FromArgb(185, 205, 240);

    // Surfaces
    public static readonly Color Background = Color.FromArgb(244, 246, 250);
    public static readonly Color Surface = Color.White;
    public static readonly Color SurfaceAlt = Color.FromArgb(248, 250, 252);
    public static readonly Color Border = Color.FromArgb(226, 232, 240);
    public static readonly Color BorderStrong = Color.FromArgb(203, 213, 225);

    // Text
    public static readonly Color Text = Color.FromArgb(15, 23, 42);
    public static readonly Color TextSecondary = Color.FromArgb(71, 85, 105);
    public static readonly Color TextMuted = Color.FromArgb(100, 116, 139);
    public static readonly Color TextOnPrimary = Color.White;

    // Status
    public static readonly Color Success = Color.FromArgb(22, 140, 70);
    public static readonly Color SuccessHover = Color.FromArgb(18, 118, 58);
    public static readonly Color SuccessSoft = Color.FromArgb(225, 247, 233);
    public static readonly Color Danger = Color.FromArgb(220, 38, 38);
    public static readonly Color DangerHover = Color.FromArgb(185, 28, 28);
    public static readonly Color DangerSoft = Color.FromArgb(254, 232, 232);
    public static readonly Color Warning = Color.FromArgb(180, 83, 9);
    public static readonly Color WarningSoft = Color.FromArgb(254, 243, 199);
    public static readonly Color Info = Primary;
    public static readonly Color InfoSoft = PrimarySoft;

    // Navigation sidebar
    public static readonly Color Sidebar = Color.FromArgb(15, 27, 45);
    public static readonly Color SidebarHover = Color.FromArgb(28, 43, 68);
    public static readonly Color SidebarActive = Color.FromArgb(35, 75, 140);
    public static readonly Color SidebarText = Color.FromArgb(203, 213, 225);
    public static readonly Color SidebarMuted = Color.FromArgb(122, 138, 160);

    // ------------------------------------------------------------------ Typography (Segoe UI, Windows' system face)
    private const string Face = "Segoe UI";
    private const string FaceSemibold = "Segoe UI Semibold";

    public static readonly Font Display = new(FaceSemibold, 22f);
    public static readonly Font H1 = new(FaceSemibold, 16f);
    public static readonly Font H2 = new(FaceSemibold, 12.5f);
    public static readonly Font H3 = new(FaceSemibold, 10.5f);
    public static readonly Font Body = new(Face, 10f);
    public static readonly Font BodyStrong = new(FaceSemibold, 10f);
    public static readonly Font Small = new(Face, 9f);
    public static readonly Font SmallStrong = new(FaceSemibold, 9f);
    public static readonly Font Caption = new(FaceSemibold, 8.25f);
    public static readonly Font Button = new(FaceSemibold, 10f);
    public static readonly Font Metric = new(FaceSemibold, 22f);
    public static readonly Font QuestionText = new(FaceSemibold, 14f);
    public static readonly Font OptionText = new(Face, 11.5f);
    public static readonly Font Timer = new(FaceSemibold, 13f);
    public static readonly Font Code = new("Consolas", 12f, FontStyle.Bold);

    // ------------------------------------------------------------------ Spacing & sizing (logical pixels at 96 DPI)
    public const int Space1 = 4;
    public const int Space2 = 8;
    public const int Space3 = 12;
    public const int Space4 = 16;
    public const int Space5 = 24;
    public const int Space6 = 32;
    public const int Radius = 8;
    public const int ControlHeight = 38;

    private static float scale = 1f;

    /// <summary>Call once at startup, before any window is created.</summary>
    public static void Initialize()
    {
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        scale = Math.Max(1f, g.DpiX / 96f);
    }

    /// <summary>Scales a logical pixel value to the current DPI.</summary>
    public static int S(int logicalPixels) => (int)Math.Round(logicalPixels * scale);
    public static float S(float logicalPixels) => logicalPixels * scale;
    public static Padding S(int left, int top, int right, int bottom) => new(S(left), S(top), S(right), S(bottom));
    public static Padding S(Padding p) => new(S(p.Left), S(p.Top), S(p.Right), S(p.Bottom));
    public static Size S(Size size) => new(S(size.Width), S(size.Height));

    // ------------------------------------------------------------------ Drawing helpers
    public static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2f;
        if (radius <= 0 || rect.Width < d || rect.Height < d)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color Blend(Color from, Color to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            (int)(from.A + (to.A - from.A) * t),
            (int)(from.R + (to.R - from.R) * t),
            (int)(from.G + (to.G - from.G) * t),
            (int)(from.B + (to.B - from.B) * t));
    }

    /// <summary>The first opaque background colour up the parent chain (transparent containers are skipped).</summary>
    public static Color EffectiveBackColor(Control? control, Color fallback)
    {
        for (var c = control; c != null; c = c.Parent)
            if (c.BackColor.A == 255) return c.BackColor;
        return fallback;
    }

    /// <summary>Common window defaults: background, font, no designer auto-scaling (we scale explicitly).</summary>
    public static void ApplyWindowDefaults(Form form)
    {
        form.AutoScaleMode = AutoScaleMode.None;
        form.BackColor = Background;
        form.ForeColor = Text;
        form.Font = Body;
        form.Icon = Brand.AppIcon; // UORMSSN community logo in the title bar and taskbar
    }
}
