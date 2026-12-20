using System.Drawing.Drawing2D;

namespace NovaCraft.Effects;

/// <summary>
/// Прозрачный слой поверх окна: ёлка в углу и салюты на минуту. Не перехватывает мышь.
/// Таймер работает только пока есть что показывать, после окончания слой удаляется.
/// </summary>
internal sealed class NewYearOverlay : Control
{
    private const int WmNcHitTest = 0x0084;
    private const int HtTransparent = -1;

    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly Random _random = new();
    private readonly List<Burst> _bursts = new();
    private readonly bool _lowEnd;
    private readonly bool _showTree;
    private bool _showFireworks;
    private DateTime _fireworksEnd;
    private Bitmap? _treeCache;
    private Size _treeCacheSize;
    private DateTime _nextBurst;

    private sealed class Spark
    {
        public float X, Y, Vx, Vy;
        public float Life;
        public Color Color;
    }

    private sealed class Burst
    {
        public List<Spark> Sparks = new();
    }

    public NewYearOverlay(bool showTree, bool showFireworks, bool lowEnd, DateTime fireworksEnd)
    {
        _showTree = showTree;
        _showFireworks = showFireworks;
        _lowEnd = lowEnd;
        _fireworksEnd = fireworksEnd;

        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        TabStop = false;
        Dock = DockStyle.Fill;

        _timer.Interval = lowEnd ? 66 : 33;
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>Подключает оверлей к окну, если сейчас новогоднее время. Можно вызывать из любого окна.</summary>
    public static void Attach(Form form)
    {
        try
        {
            var now = DateTime.Now;
            var tree = NewYearSchedule.IsTreeSeason(now);
            var secondsLeft = NewYearSchedule.FireworksSecondsLeft(now);
            if (!tree && secondsLeft <= 0) return;

            var lowEnd = NewYearSchedule.IsLowEnd(
                GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, Environment.ProcessorCount);
            var overlay = new NewYearOverlay(
                showTree: tree,
                showFireworks: secondsLeft > 0,
                lowEnd: lowEnd,
                fireworksEnd: now.AddSeconds(secondsLeft));

            form.Controls.Add(overlay);
            overlay.BringToFront();
            overlay.Start();
        }
        catch (Exception)
        {
            // Оформление не должно мешать запуску окна.
        }
    }

    private void Start()
    {
        if (_showFireworks) _nextBurst = DateTime.UtcNow;
        if (_showFireworks) _timer.Start();
    }

    protected override void WndProc(ref Message m)
    {
        // Мышь проходит сквозь слой к элементам окна под ним.
        if (m.Msg == WmNcHitTest)
        {
            m.Result = (IntPtr)HtTransparent;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Фон не рисуем: слой прозрачный, видно окно под ним.
    }

    private void Tick()
    {
        var now = DateTime.Now;
        if (_showFireworks && now >= _fireworksEnd)
        {
            _showFireworks = false;
            _bursts.Clear();
            Invalidate();
            if (!_showTree)
            {
                _timer.Stop();
                Parent?.Controls.Remove(this);
                Dispose();
                return;
            }
            // Ёлка остаётся, но она нарисована заранее: таймер больше не нужен.
            _timer.Stop();
            return;
        }

        if (_showFireworks && DateTime.UtcNow >= _nextBurst && _bursts.Count < (_lowEnd ? 2 : 4))
        {
            SpawnBurst();
            _nextBurst = DateTime.UtcNow.AddMilliseconds(_lowEnd ? 900 : 550);
        }

        for (var i = _bursts.Count - 1; i >= 0; i--)
        {
            var burst = _bursts[i];
            foreach (var s in burst.Sparks)
            {
                s.X += s.Vx;
                s.Y += s.Vy;
                s.Vy += 0.06f;
                s.Vx *= 0.99f;
                s.Life -= 0.018f;
            }
            burst.Sparks.RemoveAll(s => s.Life <= 0);
            if (burst.Sparks.Count == 0) _bursts.RemoveAt(i);
        }

        Invalidate();
    }

    private void SpawnBurst()
    {
        if (Width <= 0 || Height <= 0) return;
        var cx = _random.Next(Width / 5, Math.Max(Width / 5 + 1, Width * 4 / 5));
        var cy = _random.Next(Height / 6, Math.Max(Height / 6 + 1, Height / 2));
        var count = _lowEnd ? 18 : 40;
        var palette = new[] { Color.Gold, Color.HotPink, Color.Aqua, Color.LimeGreen, Color.White, Color.Orange };
        var color = palette[_random.Next(palette.Length)];
        var burst = new Burst();
        for (var i = 0; i < count; i++)
        {
            var angle = _random.NextDouble() * Math.PI * 2;
            var speed = 1.5f + (float)_random.NextDouble() * 3.5f;
            burst.Sparks.Add(new Spark
            {
                X = cx,
                Y = cy,
                Vx = (float)Math.Cos(angle) * speed,
                Vy = (float)Math.Sin(angle) * speed,
                Life = 1f,
                Color = color,
            });
        }
        _bursts.Add(burst);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        if (_showTree) DrawTree(g);

        foreach (var burst in _bursts)
        {
            foreach (var s in burst.Sparks)
            {
                var alpha = (int)(Math.Clamp(s.Life, 0f, 1f) * 255);
                using var brush = new SolidBrush(Color.FromArgb(alpha, s.Color));
                g.FillEllipse(brush, s.X - 2, s.Y - 2, 4, 4);
            }
        }
    }

    private void DrawTree(Graphics g)
    {
        const int treeWidth = 120;
        const int treeHeight = 150;
        // В маленьких окнах ёлку не рисуем, чтобы не закрывать кнопки.
        if (Width < 480 || Height < 420) return;

        if (_treeCache is null || _treeCacheSize != new Size(treeWidth, treeHeight))
        {
            _treeCache?.Dispose();
            _treeCache = BuildTree(treeWidth, treeHeight);
            _treeCacheSize = new Size(treeWidth, treeHeight);
        }
        g.DrawImage(_treeCache, Width - treeWidth - 16, Height - treeHeight - 16, treeWidth, treeHeight);
    }

    private static Bitmap BuildTree(int w, int h)
    {
        var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var green = new SolidBrush(Color.FromArgb(220, 34, 139, 34));
        using var darkGreen = new SolidBrush(Color.FromArgb(230, 20, 100, 30));
        using var trunk = new SolidBrush(Color.FromArgb(230, 110, 70, 30));
        var layers = 4;
        for (var i = 0; i < layers; i++)
        {
            var top = 8 + i * (h - 50) / (layers + 0.5f) * 0.55f;
            var bottom = h - 36 - (layers - 1 - i) * 6;
            var halfWidth = (w / 2f - 8) * (0.45f + 0.18f * i);
            var points = new PointF[]
            {
                new(w / 2f, top),
                new(w / 2f - halfWidth, bottom),
                new(w / 2f + halfWidth, bottom),
            };
            g.FillPolygon(i % 2 == 0 ? green : darkGreen, points);
        }
        g.FillRectangle(trunk, w / 2f - 8, h - 36, 16, 26);

        var ornaments = new[] { Color.Red, Color.Gold, Color.Aqua, Color.HotPink, Color.White };
        var rnd = new Random(7);
        for (var i = 0; i < 14; i++)
        {
            var oy = 40 + rnd.Next(h - 90);
            var ox = w / 2f + (rnd.Next(-40, 41));
            using var ob = new SolidBrush(ornaments[i % ornaments.Length]);
            g.FillEllipse(ob, ox - 3, oy - 3, 6, 6);
        }
        using var star = new SolidBrush(Color.Gold);
        g.FillEllipse(star, w / 2f - 7, 2, 14, 14);
        return bmp;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _treeCache?.Dispose();
        }
        base.Dispose(disposing);
    }
}
