using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace NovaCraft;

/// <summary>
/// Lightweight software-rendered 3D-style Minecraft player preview.
/// It reads the supplied skin PNG only; it never uploads or modifies it.
/// Drag horizontally to turn the model.
/// </summary>
internal sealed class MinecraftSkinPreviewControl : Control
{
    private Bitmap? skin;
    private bool slim;
    private bool dragging;
    private int lastMouseX;
    private float rotation;

    public MinecraftSkinPreviewControl()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(13, 19, 31);
        ForeColor = Color.White;
        Cursor = Cursors.Hand;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.UserPaint |
            ControlStyles.ResizeRedraw,
            true);
    }

    public void SetSkin(Image image, bool useSlimArms)
    {
        ArgumentNullException.ThrowIfNull(image);
        var replacement = new Bitmap(image);
        var old = skin;
        skin = replacement;
        slim = useSlimArms;
        old?.Dispose();
        Invalidate();
    }

    public void SetSlim(bool useSlimArms)
    {
        slim = useSlimArms;
        Invalidate();
    }

    public void ClearSkin()
    {
        var old = skin;
        skin = null;
        old?.Dispose();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;

        var bounds = ClientRectangle;
        if (bounds.Width < 40 || bounds.Height < 40)
            return;

        using (var background = new LinearGradientBrush(
            bounds,
            Color.FromArgb(25, 39, 62),
            Color.FromArgb(12, 17, 29),
            90f))
        {
            graphics.FillRectangle(background, bounds);
        }

        using (var glow = new SolidBrush(Color.FromArgb(16, 135, 120, 255)))
            graphics.FillEllipse(glow, bounds.Width / 2 - 95, 14, 190, 190);

        if (skin is null)
        {
            using var emptyBrush = new SolidBrush(Color.FromArgb(170, 190, 216));
            using var emptyFont = new Font("Segoe UI", 9f, FontStyle.Regular);
            TextRenderer.DrawText(
                graphics,
                "Выбери или скачай скин",
                emptyFont,
                bounds,
                emptyBrush.Color,
                TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter |
                TextFormatFlags.WordBreak);
            return;
        }

        DrawCharacter(graphics);
        using var hintBrush = new SolidBrush(Color.FromArgb(118, 148, 181));
        using var hintFont = new Font("Segoe UI", 7.5f);
        TextRenderer.DrawText(
            graphics,
            "ПЕРЕТАЩИ, ЧТОБЫ ПОВЕРНУТЬ",
            hintFont,
            new Rectangle(4, Height - 25, Width - 8, 18),
            hintBrush.Color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void DrawCharacter(Graphics graphics)
    {
        var image = skin!;
        var height = image.Height;
        var unit = Math.Min((ClientSize.Height - 58f) / 34f, (ClientSize.Width - 54f) / 19f);
        if (unit <= 1f)
            return;

        var depthFactor = Math.Abs(MathF.Sin(rotation));
        var sideWidth = Math.Max(1f, unit * 2.2f * depthFactor);
        var perspective = 0.82f + 0.18f * MathF.Cos(rotation);
        var direction = rotation >= 0 ? 1f : -1f;
        var characterWidth = 16f * unit + sideWidth;
        var left = (ClientSize.Width - characterWidth) / 2f;
        var top = Math.Max(18f, (ClientSize.Height - 34f * unit) / 2f - 5f);

        using (var shadow = new SolidBrush(Color.FromArgb(65, 0, 0, 0)))
            graphics.FillEllipse(shadow, left - unit * 1.2f, top + 33f * unit, 18f * unit, 2.4f * unit);

        var armWidth = slim ? 3f : 4f;
        var leftArmX = left;
        var rightArmX = left + (4f + 8f) * unit;
        var torsoX = left + 4f * unit;
        var legsY = top + 20f * unit;

        // Legs are drawn first, then arms and torso, so the overlaps look like a model.
        var rightLegSource = height >= 64 ? new Rectangle(4, 20, 4, 12) : new Rectangle(4, 20, 4, 12);
        var rightLegSide = new Rectangle(0, 20, 4, 12);
        var rightLegTop = new Rectangle(4, 16, 4, 4);
        var leftLegSource = height >= 64 ? new Rectangle(20, 52, 4, 12) : rightLegSource;
        var leftLegSide = height >= 64 ? new Rectangle(16, 52, 4, 12) : rightLegSide;
        var leftLegTop = height >= 64 ? new Rectangle(20, 48, 4, 4) : rightLegTop;

        DrawCube(
            graphics, image, rightLegSource, rightLegSide, rightLegTop,
            new RectangleF(torsoX, legsY, 4f * unit, 12f * unit),
            sideWidth, perspective, direction);
        DrawCube(
            graphics, image, leftLegSource, leftLegSide, leftLegTop,
            new RectangleF(torsoX + 4f * unit, legsY, 4f * unit, 12f * unit),
            sideWidth, perspective, direction);

        var armSource = new Rectangle(44, 20, 4, 12);
        var armSide = new Rectangle(40, 20, 4, 12);
        var armTop = new Rectangle(44, 16, 4, 4);
        var leftArmSource = height >= 64 ? new Rectangle(36, 52, slim ? 3 : 4, 12) : armSource;
        var leftArmSide = height >= 64 ? new Rectangle(32, 52, 4, 12) : armSide;
        var leftArmTop = height >= 64 ? new Rectangle(36, 48, 4, 4) : armTop;
        var armThickness = armWidth * unit;

        DrawCube(
            graphics, image, leftArmSource, leftArmSide, leftArmTop,
            new RectangleF(leftArmX, top + 8f * unit, armThickness, 12f * unit),
            sideWidth * 0.72f, perspective, direction);
        DrawCube(
            graphics, image, armSource, armSide, armTop,
            new RectangleF(rightArmX, top + 8f * unit, armThickness, 12f * unit),
            sideWidth * 0.72f, perspective, direction);

        DrawCube(
            graphics, image,
            new Rectangle(20, 20, 8, 12),
            new Rectangle(16, 20, 4, 12),
            new Rectangle(20, 16, 8, 4),
            new RectangleF(torsoX, top + 8f * unit, 8f * unit, 12f * unit),
            sideWidth, perspective, direction);

        DrawCube(
            graphics, image,
            new Rectangle(8, 8, 8, 8),
            new Rectangle(0, 8, 8, 8),
            new Rectangle(8, 0, 8, 8),
            new RectangleF(torsoX, top, 8f * unit, 8f * unit),
            sideWidth * 1.15f, perspective, direction);

        if (height >= 64)
        {
            DrawOverlay(graphics, image, new Rectangle(40, 8, 8, 8),
                new RectangleF(torsoX, top, 8f * unit, 8f * unit));
            DrawOverlay(graphics, image, new Rectangle(20, 36, 8, 12),
                new RectangleF(torsoX, top + 8f * unit, 8f * unit, 12f * unit));
            DrawOverlay(graphics, image, new Rectangle(4, 36, 4, 12),
                new RectangleF(torsoX, legsY, 4f * unit, 12f * unit));
            DrawOverlay(graphics, image, new Rectangle(20, 52, 4, 12),
                new RectangleF(torsoX + 4f * unit, legsY, 4f * unit, 12f * unit));
        }
    }

    private static void DrawOverlay(
        Graphics graphics,
        Image image,
        Rectangle source,
        RectangleF destination)
    {
        if (source.Right > image.Width || source.Bottom > image.Height)
            return;
        graphics.DrawImage(image, destination, source, GraphicsUnit.Pixel);
    }

    private static void DrawCube(
        Graphics graphics,
        Image image,
        Rectangle frontSource,
        Rectangle sideSource,
        Rectangle topSource,
        RectangleF front,
        float depth,
        float perspective,
        float direction)
    {
        if (frontSource.Right > image.Width || frontSource.Bottom > image.Height)
            return;

        var dx = depth * MathF.Cos(perspective);
        var dy = depth * 0.42f;
        dx *= direction;

        var frontPath = new RectangleF(front.X, front.Y, front.Width, front.Height);
        var sidePath = new PointF[]
        {
            new(front.X + front.Width * (direction > 0 ? 1 : 0), front.Y),
            new(front.X + front.Width * (direction > 0 ? 1 : 0) + dx, front.Y - dy),
            new(front.X + front.Width * (direction > 0 ? 1 : 0) + dx, front.Y + front.Height - dy),
            new(front.X + front.Width * (direction > 0 ? 1 : 0), front.Y + front.Height)
        };
        var topPath = new PointF[]
        {
            new(front.X, front.Y),
            new(front.X + dx, front.Y - dy),
            new(front.X + front.Width + dx, front.Y - dy),
            new(front.X + front.Width, front.Y)
        };

        using (var sideBrush = new SolidBrush(SampleColor(image, sideSource, 0.62f)))
            graphics.FillPolygon(sideBrush, sidePath);
        using (var topBrush = new SolidBrush(SampleColor(image, topSource, 1.12f)))
            graphics.FillPolygon(topBrush, topPath);

        graphics.DrawImage(image, frontPath, frontSource, GraphicsUnit.Pixel);
        using var outline = new Pen(Color.FromArgb(70, 5, 9, 17), Math.Max(1f, front.Width / 48f));
        graphics.DrawPolygon(outline, topPath);
        graphics.DrawPolygon(outline, sidePath);
        graphics.DrawRectangle(outline, front.X, front.Y, front.Width, front.Height);
    }

    private static Color SampleColor(Image image, Rectangle source, float multiplier)
    {
        if (source.Width <= 0 || source.Height <= 0 ||
            source.Right > image.Width || source.Bottom > image.Height)
            return Color.FromArgb(75, 89, 113);

        var existingBitmap = image as Bitmap;
        using var ownedBitmap = existingBitmap is null ? new Bitmap(image) : null;
        var bitmap = existingBitmap ?? ownedBitmap!;
        long r = 0, g = 0, b = 0, count = 0;
        var stepX = Math.Max(1, source.Width / 4);
        var stepY = Math.Max(1, source.Height / 4);
        for (var y = source.Top; y < source.Bottom; y += stepY)
        for (var x = source.Left; x < source.Right; x += stepX)
        {
            var pixel = bitmap.GetPixel(x, y);
            if (pixel.A < 30)
                continue;
            r += pixel.R;
            g += pixel.G;
            b += pixel.B;
            count++;
        }

        if (count == 0)
            return Color.FromArgb(75, 89, 113);

        return Color.FromArgb(
            255,
            Math.Clamp((int)(r / count * multiplier), 0, 255),
            Math.Clamp((int)(g / count * multiplier), 0, 255),
            Math.Clamp((int)(b / count * multiplier), 0, 255));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
            return;
        dragging = true;
        lastMouseX = e.X;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!dragging)
            return;

        var delta = e.X - lastMouseX;
        lastMouseX = e.X;
        rotation = Math.Clamp(rotation + delta * 0.012f, -0.95f, 0.95f);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
            return;
        dragging = false;
        Capture = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            skin?.Dispose();
            skin = null;
        }
        base.Dispose(disposing);
    }
}
