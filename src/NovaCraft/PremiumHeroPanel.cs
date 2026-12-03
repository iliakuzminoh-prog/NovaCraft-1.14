using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NovaCraft;

internal sealed class PremiumHeroPanel : Panel
{
    private Image? bannerImage;

    public Image? BannerImage
    {
        get => bannerImage;
        set
        {
            var old = bannerImage;
            bannerImage = value;
            if (!ReferenceEquals(old, value))
                old?.Dispose();
            Invalidate();
        }
    }

    public int CornerRadius { get; set; } = 18;
    public bool MaskEmbeddedControls { get; set; } = true;

    public PremiumHeroPanel()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = Color.FromArgb(24, 34, 49);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);

        if (bannerImage is null || ClientSize.Width <= 0 || ClientSize.Height <= 0)
            return;

        var width = bannerImage.Width;
        var height = bannerImage.Height;
        var scale = Math.Max(ClientSize.Width / (float)width, ClientSize.Height / (float)height);
        var drawWidth = width * scale;
        var drawHeight = height * scale;
        var destination = new RectangleF(
            (ClientSize.Width - drawWidth) / 2f,
            (ClientSize.Height - drawHeight) / 2f,
            drawWidth,
            drawHeight);

        e.Graphics.SmoothingMode = SmoothingMode.HighQuality;
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        e.Graphics.DrawImage(bannerImage, destination);

        if (MaskEmbeddedControls)
            PaintLeftMask(e.Graphics);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        if (ClientSize.Width <= 1 || ClientSize.Height <= 1)
            return;

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = CreateRoundedPath(
            new Rectangle(0, 0, Width - 1, Height - 1),
            CornerRadius);
        using var border = new Pen(Color.FromArgb(70, 108, 132, 159), 1f);
        e.Graphics.DrawPath(border, path);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            bannerImage?.Dispose();
            bannerImage = null;
        }

        base.Dispose(disposing);
    }

    private void PaintLeftMask(Graphics graphics)
    {
        var maskWidth = Math.Max(1, (int)(ClientSize.Width * 0.66f));
        var maskBounds = new Rectangle(0, 0, maskWidth, ClientSize.Height);
        using var gradient = new LinearGradientBrush(
            maskBounds,
            Color.FromArgb(255, 7, 14, 24),
            Color.FromArgb(0, 7, 14, 24),
            LinearGradientMode.Horizontal);

        gradient.InterpolationColors = new ColorBlend
        {
            Colors = new[]
            {
                Color.FromArgb(255, 7, 14, 24),
                Color.FromArgb(255, 7, 14, 24),
                Color.FromArgb(216, 7, 14, 24),
                Color.FromArgb(96, 7, 14, 24),
                Color.FromArgb(0, 7, 14, 24)
            },
            Positions = new[] { 0f, 0.49f, 0.68f, 0.86f, 1f }
        };

        graphics.FillRectangle(gradient, maskBounds);
    }

    private static GraphicsPath CreateRoundedPath(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Clamp(radius * 2, 2, Math.Min(bounds.Width, bounds.Height));
        var arc = new Rectangle(bounds.X, bounds.Y, diameter, diameter);

        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - diameter;
        arc.X = bounds.X;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }
}