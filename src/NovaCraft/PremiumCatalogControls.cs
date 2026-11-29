using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NovaCraft;

internal sealed class PremiumSurfacePanel : Panel
{
    public Color TopColor { get; set; } = Color.FromArgb(29, 38, 59);
    public Color BottomColor { get; set; } = Color.FromArgb(18, 25, 42);
    public Color OutlineColor { get; set; } = Color.FromArgb(51, 67, 96);
    public int CornerRadius { get; set; } = 18;

    public PremiumSurfacePanel()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = BottomColor;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (ClientSize.Width <= 1 || ClientSize.Height <= 1)
            return;

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = CreateRoundedPath(ClientRectangle, CornerRadius);
        using var fill = new LinearGradientBrush(ClientRectangle, TopColor, BottomColor, 90f);
        e.Graphics.FillPath(fill, path);

        using var highlight = new Pen(Color.FromArgb(32, Color.White), 1f);
        e.Graphics.DrawLine(highlight, CornerRadius, 1, Width - CornerRadius, 1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width <= 1 || ClientSize.Height <= 1)
            return;

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = CreateRoundedPath(
            new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1)),
            CornerRadius);
        using var outline = new Pen(OutlineColor, 1f);
        e.Graphics.DrawPath(outline, path);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Width <= 1 || Height <= 1)
            return;

        using var path = CreateRoundedPath(
            new Rectangle(0, 0, Width, Height),
            CornerRadius);
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
        Invalidate();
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
        path.AddArc(arc, 0, 90);
        arc.X = bounds.X;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class PremiumActionButton : Button
{
    private bool hovered;

    public int CornerRadius { get; set; } = 10;

    public PremiumActionButton()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Cursor = Cursors.Hand;
        TextAlign = ContentAlignment.MiddleCenter;
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (ClientSize.Width <= 1 || ClientSize.Height <= 1)
            return;

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = CreateRoundedPath(bounds, CornerRadius);
        var fillColor = !Enabled
            ? Color.FromArgb(57, 62, 79)
            : hovered ? ControlPaint.Light(BackColor, 0.08f) : BackColor;
        using var fill = new SolidBrush(fillColor);
        e.Graphics.FillPath(fill, path);

        using var border = new Pen(Enabled ? Color.FromArgb(85, Color.White) : Color.FromArgb(40, Color.White));
        e.Graphics.DrawPath(border, path);

        var textColor = Enabled ? ForeColor : Color.FromArgb(135, 143, 161);
        TextRenderer.DrawText(
            e.Graphics,
            Text,
            Font,
            ClientRectangle,
            textColor,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis |
            TextFormatFlags.SingleLine);

        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -5, -5));
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        hovered = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        hovered = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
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
        path.AddArc(arc, 0, 90);
        arc.X = bounds.X;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }
}