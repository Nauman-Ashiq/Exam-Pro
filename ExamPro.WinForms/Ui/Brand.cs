using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace ExamPro.WinForms.Ui;

/// <summary>
/// Brand artwork, embedded in the executable (Assets/*). Loaded once and shared; never dispose.
///  - Community logo (UORMSSN – Students Skills Networks Society): the app's own logo and window icon.
///  - University of Rasul, Mandi Bahauddin crest (the shield; its near-white motto is dropped because
///    it is unreadable at UI sizes and invisible on light backgrounds): the institution mark.
/// </summary>
public static class Brand
{
    /// <summary>Product name shown to students and administrators.</summary>
    public const string AppName = "ExamCore";

    public const string UniversityName = "University of Rasul, Mandi Bahauddin";
    public const string CommunityName = "UORMSSN";
    public const string CommunityFullName = "Students Skills Networks Society";

    private static Image? communityLogo, universityShield;
    private static Icon? appIcon;

    public static Image CommunityLogo => communityLogo ??= Load("community-logo.png");
    public static Image UniversityShield => universityShield ??= Load("university-shield.png");

    public static Icon AppIcon
    {
        get
        {
            if (appIcon == null)
            {
                using var stream = Open("app.ico");
                appIcon = new Icon(stream);
            }
            return appIcon;
        }
    }

    private static Image Load(string name)
    {
        using var stream = Open(name);
        // Copy into a bitmap so the resource stream can be closed.
        using var image = Image.FromStream(stream);
        return new Bitmap(image);
    }

    private static Stream Open(string name) =>
        typeof(Brand).Assembly.GetManifestResourceStream("ExamPro.WinForms.Assets." + name)
        ?? throw new InvalidOperationException($"Brand asset '{name}' is missing from the build.");
}

/// <summary>
/// Draws a brand image scaled to fit, centred, with high-quality resampling. The scaled copy is
/// cached per size, so repaints (animations, hover, transitions) cost a single unscaled blit.
/// </summary>
public class BrandImage : Control
{
    private Image image;
    private Bitmap? scaled;

    public BrandImage(Image image, int width, int height)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        this.image = image;
        Size = new Size(Theme.S(width), Theme.S(height));
        TabStop = false;
    }

    public Image Image
    {
        get => image;
        set { image = value; DropCache(); Invalidate(); }
    }

    protected override void OnResize(EventArgs e)
    {
        DropCache();
        base.OnResize(e);
    }

    private void DropCache()
    {
        scaled?.Dispose();
        scaled = null;
    }

    private Bitmap Scaled()
    {
        if (scaled != null) return scaled;
        float k = Math.Min((float)Width / image.Width, (float)Height / image.Height);
        int w = Math.Max(1, (int)Math.Round(image.Width * k)), h = Math.Max(1, (int)Math.Round(image.Height * k));
        scaled = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(scaled);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY); // no dark fringe at the edges
        g.DrawImage(image, new Rectangle(0, 0, w, h), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
        return scaled;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.EffectiveBackColor(Parent, Theme.Surface));
        if (Width <= 0 || Height <= 0) return;
        var bmp = Scaled();
        e.Graphics.DrawImageUnscaled(bmp, (Width - bmp.Width) / 2, (Height - bmp.Height) / 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) DropCache();
        base.Dispose(disposing);
    }
}
