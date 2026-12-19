using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.IO.Compression;
using System.Diagnostics;
using CmlLib.Core;
using Imazen.WebP;
using NovaCraft.Services;
using NovaCraft.Builds;
using CmlLib.Core.Auth;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.Installer.Forge;
using CmlLib.Core.Installer.NeoForge;
using CmlLib.Core.Installers;
using CmlLib.Core.ModLoaders.QuiltMC;

namespace NovaCraft;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => AppDiagnostics.Report(e.Exception, "UI");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                AppDiagnostics.Report(ex, "AppDomain");
        };
        try
        {
            if (args.Any(a => string.Equals(a, "--smoke-test", StringComparison.OrdinalIgnoreCase)))
            {
                using var smoke = new MainForm();
                smoke.CreateControl();
                smoke.PerformLayout();
                return;
            }

            Application.Run(new MainForm());
        }
        catch (Exception ex)
        {
            AppDiagnostics.Report(ex, "Main");
            MessageBox.Show(
                "Nova Craft не смог запуститься. Подробный отчёт сохранён в папке NovaCraft в LocalAppData.\n\n" + ex.Message,
                "Nova Craft — ошибка запуска",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}

internal sealed class HiddenTabControl : TabControl
{
    const int TcmAdjustRect = 0x1328;

    public HiddenTabControl()
    {
        Appearance = TabAppearance.FlatButtons;
        SizeMode = TabSizeMode.Fixed;
        ItemSize = new Size(1, 1);
        Multiline = true;
        Padding = new Point(0, 0);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == TcmAdjustRect)
        {
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }
}

internal sealed partial class MainForm : Form
{
    readonly LauncherSettings settings;
    MinecraftLauncher? launcher;
    readonly TextBox username = new();
    readonly ComboBox version = new();
    readonly ComboBox gameLoader = new();
    readonly NumericUpDown ram = new();
    readonly TextBox gameDir = new();
    readonly CheckBox boost = new();
    readonly RichTextBox log = new();
    readonly Label status = new();
    readonly HiddenTabControl pageHost = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(18, 19, 23) };
    readonly List<TabPage> navigationPages = new();
    readonly List<Button> navigationButtons = new();
    readonly List<Func<TabPage>> navigationFactories = new();
    readonly List<bool> navigationInitialized = new();
    TextBox? customMusicPath;
    NumericUpDown? widthInput;
    NumericUpDown? heightInput;
    CheckBox? fullScreenInput;
    CheckBox? closeAfterLaunchInput;
    CheckBox? autoRepairInput;
    TextBox? jvmArgsInput;
    TextBox? javaPathOverrideInput;
    LocalMusicPlayer? localMusicPlayer;
    System.Windows.Forms.Timer? musicPlaybackTimer;
    bool musicTimerInitialized;
    readonly Button play = new();
    readonly Button install = new();
    readonly FlowLayoutPanel popularFeed = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8), BackColor = Color.FromArgb(18, 19, 23) };
    readonly FlowLayoutPanel modCards = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8), BackColor = Color.FromArgb(18, 19, 23) };
    readonly ComboBox modLoader = new();
    string? selectedModProject;
    string? selectedModTitle;
    string? selectedDatapackWorldDirectory;
    string modFeedQuery = "";
    string modFeedSort = "newest";
    int modFeedOffset;
    bool modFeedLoading;
    bool modFeedHasMore = true;
    readonly List<MinecraftVersionEntry> availableVersions = new();
    Action? updateVersionCatalogUi;
    ComboBox? homeQuickVersion;
    bool versionsLoading;
    Button? profileHeaderButton;
    Action? refreshAccountProfileSelection;
    ComboBox? homeQuickLoader;
    Button? homeQuickPlay;
    readonly HttpClient http = new(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromMinutes(3) };
    // Never forward x-api-key through an automatic HTTP redirect.
    readonly HttpClient curseForgeApiHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.All
    }) { Timeout = TimeSpan.FromSeconds(30) };
    readonly CurseForgeApiKeyStore curseForgeApiKeyStore = new();
    readonly CurseForgeApiClient curseForgeApi;
    readonly HttpClient curseForgeDownloadHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.All
    }) { Timeout = TimeSpan.FromMinutes(3) };
    int curseForgeModFeedOffset;
    bool curseForgeModFeedLoading;
    bool curseForgeModFeedHasMore = true;

    readonly MinecraftVersionCatalogCache versionCatalogCache = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCraft", "cache", "minecraft-version-catalog.json"));

    public MainForm()
    {
        Load += (_, _) => NovaCraft.Effects.NewYearOverlay.Attach(this);
        settings = SettingsService.Load();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NovaCraft/1.14 (https://github.com/iliakuzminoh-prog/NovaCraft-1.14)");
        curseForgeApi = new CurseForgeApiClient(curseForgeApiHttp);
        // Не создаём MinecraftLauncher в конструкторе: старый/недоступный путь игры
        // не должен блокировать запуск самого лаунчера. Он создаётся только при
        // установке/запуске игры, когда папка уже проверена.
        try
        {
            Directory.CreateDirectory(settings.GameDirectory);
        }
        catch (Exception ex)
        {
            AppDiagnostics.Report(ex, "Settings.GameDirectory");
            settings.GameDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NovaCraft",
                "minecraft");
            Directory.CreateDirectory(settings.GameDirectory);
        }

        Text = "Nova Craft";

        // Shared controls must be initialized before the home page can launch Minecraft.
        // SaveSettings() reads them even when the Settings page has never been opened.
        gameDir.Text = settings.GameDirectory;
        ram.Minimum = 768;
        ram.Maximum = 8192;
        ram.Increment = 256;
        ram.Value = Math.Clamp(settings.MaximumRamMb, (int)ram.Minimum, (int)ram.Maximum);
        gameLoader.Items.AddRange(new object[] { "Fabric", "Forge", "NeoForge", "Quilt", "Vanilla" });
        gameLoader.SelectedItem = settings.ModLoader switch
        {
            "forge" => "Forge",
            "neoforge" => "NeoForge",
            "quilt" => "Quilt",
            "vanilla" => "Vanilla",
            _ => "Fabric"
        };
        boost.Checked = settings.FpsBoost;

        username.ReadOnly = true;
        username.TabStop = false;
        Width = 1180; Height = 760; MinimumSize = new Size(980, 650);
        try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        BackColor = Color.FromArgb(18, 19, 23); ForeColor = Color.White;
        Font = new Font("Segoe UI", 10); StartPosition = FormStartPosition.CenterScreen;

        BuildPremiumUi();
        RestoreCachedVersionCatalog();

        // Лаунчер должен открываться даже при недоступном интернете.
        // Сеть используется уже после отображения главного окна.
        if (version.Items.Count == 0 && !string.IsNullOrWhiteSpace(settings.LastVersion))
        {
            version.Items.Add(settings.LastVersion);
            version.SelectedIndex = 0;
        }

        FormClosed += (_, _) =>
        {
            musicPlaybackTimer?.Stop();
            musicPlaybackTimer?.Dispose();
            localMusicPlayer?.Dispose();
        };

        Shown += (_, _) =>
        {
            status.Text = "Готов. Проверяю список версий в фоне…";
            _ = RefreshVersionsAsync();
        };
    }

    static Bitmap LoadHeroArt()
    {
        try
        {
            var assembly = typeof(MainForm).Assembly;
            var resourceName = assembly.GetManifestResourceNames()
                .FirstOrDefault(name => name.EndsWith("novacraft-hero.webp", StringComparison.OrdinalIgnoreCase));
            if (resourceName is null)
                throw new InvalidOperationException("Встроенная иллюстрация NovaCraft WebP не найдена.");

            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException("Не удалось открыть встроенную иллюстрацию NovaCraft.");
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var imageBytes = memory.ToArray();
            if (imageBytes.Length is 0 or > 5 * 1024 * 1024)
                throw new InvalidDataException("Размер встроенной иллюстрации NovaCraft выходит за допустимые пределы.");

            using var source = new SimpleDecoder().DecodeFromBytes(imageBytes, imageBytes.LongLength);
            if (source.Width < 320 || source.Height < 90 ||
                source.Width > 4096 || source.Height > 2048)
                throw new InvalidDataException("Размер встроенной иллюстрации NovaCraft некорректен.");

            return new Bitmap(source);
        }
        catch (Exception ex)
        {
            AppDiagnostics.Report(ex, "HeroArt");
            var fallback = new Bitmap(1200, 369);
            using var graphics = Graphics.FromImage(fallback);
            using var gradient = new System.Drawing.Drawing2D.LinearGradientBrush(
                new Rectangle(0, 0, fallback.Width, fallback.Height),
                Color.FromArgb(22, 38, 53),
                Color.FromArgb(48, 66, 75),
                0f);
            graphics.FillRectangle(gradient, 0, 0, fallback.Width, fallback.Height);
            return fallback;
        }
    }

    static void RoundCorners(Control control, int radius = 14)
    {
        void Apply()
        {
            if (control.Width <= 0 || control.Height <= 0) return;
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            var d = radius * 2;
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(control.Width - d, 0, d, d, 270, 90);
            path.AddArc(control.Width - d, control.Height - d, d, d, 0, 90);
            path.AddArc(0, control.Height - d, d, d, 90, 90);
            path.CloseFigure();
            control.Region = new Region(path);
        }
        control.Resize += (_, _) => Apply();
        Apply();
    }

    static Panel ModernCard(int width, int height, string title, Color backColor)
    {
        var topColor = Color.FromArgb(
            Math.Min(255, backColor.R + 8),
            Math.Min(255, backColor.G + 9),
            Math.Min(255, backColor.B + 13));
        var card = new PremiumSurfacePanel
        {
            Width = width,
            Height = height,
            BackColor = backColor,
            TopColor = topColor,
            BottomColor = backColor,
            OutlineColor = Color.FromArgb(55, 76, 108),
            CornerRadius = 16,
            Margin = new Padding(7),
            Padding = new Padding(18)
        };

        var accent = new Panel
        {
            Location = new Point(18, 14),
            Size = new Size(4, 22),
            BackColor = Color.FromArgb(112, 92, 242)
        };
        RoundCorners(accent, 2);

        card.Controls.Add(accent);
        card.Controls.Add(new Label
        {
            Text = title,
            AutoSize = true,
            Location = new Point(32, 14),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold)
        });
        return card;
    }

    static Button ModernButton(string text, int width, int height)
    {
        var b = new Button
        {
            Text = text,
            Width = width,
            Height = height,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(92, 48, 224),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Padding = new Padding(10, 0, 10, 0)
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(111, 70, 235);
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(76, 39, 185);
        RoundCorners(b, 10);
        return b;
    }

    static Bitmap CreateNavIcon(string glyph)
    {
        var bitmap = new Bitmap(24, 24);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.Clear(Color.Transparent);
        using var brush = new SolidBrush(Color.FromArgb(214, 220, 235));
        using var font = new Font("Segoe UI Symbol", 13, FontStyle.Bold, GraphicsUnit.Point);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        graphics.DrawString(glyph, font, brush, new RectangleF(0, 0, 24, 24), format);
        return bitmap;
    }

    static Panel CreateBrandMark()
    {
        var mark = new Panel
        {
            Size = new Size(46, 48),
            BackColor = Color.Transparent
        };

        mark.Paint += (_, e) =>
        {
            var graphics = e.Graphics;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            PointF[] top =
            {
                new(23, 3), new(43, 14), new(23, 25), new(3, 14)
            };
            PointF[] left =
            {
                new(3, 14), new(23, 25), new(23, 46), new(3, 35)
            };
            PointF[] right =
            {
                new(23, 25), new(43, 14), new(43, 35), new(23, 46)
            };

            using var topBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                new Rectangle(3, 3, 40, 23),
                Color.FromArgb(177, 157, 255),
                Color.FromArgb(108, 80, 218),
                35f);
            using var leftBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                new Rectangle(3, 14, 20, 32),
                Color.FromArgb(101, 170, 255),
                Color.FromArgb(69, 92, 206),
                90f);
            using var rightBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                new Rectangle(23, 14, 20, 32),
                Color.FromArgb(132, 105, 247),
                Color.FromArgb(73, 48, 172),
                90f);
            using var edge = new Pen(Color.FromArgb(150, 220, 218, 255), 0.9f);

            graphics.FillPolygon(topBrush, top);
            graphics.FillPolygon(leftBrush, left);
            graphics.FillPolygon(rightBrush, right);
            graphics.DrawPolygon(edge, top);
            graphics.DrawPolygon(edge, left);
            graphics.DrawPolygon(edge, right);
            graphics.DrawLine(edge, 23, 25, 23, 46);
        };

        return mark;
    }

    void ShowCatalogBuilds()
    {
        ShowNavigationPage(1);
    }

    TabPage CreateTabbedHub(
        string title,
        params (string Caption, Func<TabPage> Factory)[] sections)
    {
        var root = new TabPage(title)
        {
            BackColor = Color.FromArgb(13, 15, 25),
            Padding = new Padding(0)
        };

        var tabs = new TabControl
        {
            Name = "HubTabs",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 9.2f),
            Padding = new Point(12, 5),
            BackColor = Color.FromArgb(13, 15, 25),
            DrawMode = TabDrawMode.OwnerDrawFixed,
            SizeMode = TabSizeMode.Normal
        };

        tabs.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= tabs.TabPages.Count)
                return;

            var selected = e.Index == tabs.SelectedIndex;
            var bounds = e.Bounds;
            bounds.Inflate(-3, -3);
            if (bounds.Width <= 0 || bounds.Height <= 0)
                return;

            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

            var radius = Math.Clamp(bounds.Height / 3, 6, 10);
            var diameter = radius * 2;
            using var shape = new System.Drawing.Drawing2D.GraphicsPath();
            shape.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            shape.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
            shape.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            shape.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            shape.CloseFigure();

            var top = selected ? Color.FromArgb(54, 48, 87) : Color.FromArgb(24, 31, 49);
            var bottom = selected ? Color.FromArgb(35, 35, 63) : Color.FromArgb(17, 23, 38);
            using var fill = new System.Drawing.Drawing2D.LinearGradientBrush(bounds, top, bottom, 90f);
            using var border = new Pen(selected ? Color.FromArgb(128, 105, 239) : Color.FromArgb(48, 63, 89));
            e.Graphics.FillPath(fill, shape);
            e.Graphics.DrawPath(border, shape);

            var caption = tabs.TabPages[e.Index].Text;
            var iconKey = GetHubTabIcon(caption);
            var iconColor = selected ? Color.FromArgb(213, 203, 255) : Color.FromArgb(151, 171, 204);
            var iconBounds = new Rectangle(bounds.X + 7, bounds.Y + (bounds.Height - 23) / 2, 23, 23);
            using (var iconHalo = new SolidBrush(selected
                ? Color.FromArgb(57, 120, 99, 218)
                : Color.FromArgb(28, 106, 130, 168)))
            {
                e.Graphics.FillEllipse(iconHalo, iconBounds);
            }

            using var icon = CreateShellIconBitmap(iconKey, iconColor, 17);
            e.Graphics.DrawImage(icon, new Rectangle(iconBounds.X + 3, iconBounds.Y + 3, 17, 17));

            using var textBrush = new SolidBrush(selected ? Color.White : Color.FromArgb(185, 198, 220));
            using var textFont = new Font("Segoe UI Semibold", 8.7f, FontStyle.Bold);
            var textRect = new RectangleF(bounds.X + 37, bounds.Y, Math.Max(1, bounds.Width - 42), bounds.Height);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            };
            e.Graphics.DrawString(caption, textFont, textBrush, textRect, format);

            if (selected)
            {
                using var accent = new Pen(Color.FromArgb(190, 164, 255), 2f)
                {
                    StartCap = System.Drawing.Drawing2D.LineCap.Round,
                    EndCap = System.Drawing.Drawing2D.LineCap.Round
                };
                e.Graphics.DrawLine(accent, bounds.X + radius, bounds.Bottom - 1, bounds.Right - radius, bounds.Bottom - 1);
            }
        };

        foreach (var section in sections)
        {
            var placeholder = new TabPage(section.Caption)
            {
                BackColor = Color.FromArgb(13, 15, 25),
                Tag = section.Factory,
                Padding = new Padding(0)
            };
            tabs.TabPages.Add(placeholder);
        }

        bool replacingTab = false;

        void EnsureSelectedTabLoaded()
        {
            if (replacingTab) return;

            var index = tabs.SelectedIndex;
            if (index < 0) return;

            var placeholder = tabs.TabPages[index];
            if (placeholder.Tag is not Func<TabPage> factory) return;

            var caption = placeholder.Text;
            var loaded = factory();
            loaded.Text = caption;
            loaded.Dock = DockStyle.Fill;
            ApplyDarkTheme(loaded);

            replacingTab = true;
            try
            {
                tabs.TabPages.RemoveAt(index);
                placeholder.Dispose();
                tabs.TabPages.Insert(index, loaded);
                tabs.SelectedIndex = index;
            }
            finally
            {
                replacingTab = false;
            }
        }

        tabs.SelectedIndexChanged += (_, _) => EnsureSelectedTabLoaded();
        root.Controls.Add(tabs);

        if (tabs.TabPages.Count > 0)
        {
            tabs.SelectedIndex = 0;
            EnsureSelectedTabLoaded();
        }

        return root;
    }

    TabPage CatalogHubPage() =>
        CreateTabbedHub(
            "Каталог",
            ("Версии", VersionsPage),
            ("Моды", ModsPage),
            ("Ресурспаки", () => CatalogPage("Ресурспаки Modrinth", "resourcepack")),
            ("Шейдеры", () => CatalogPage("Шейдеры Modrinth", "shader")),
            ("Датапаки", () => CatalogPage("Датапаки Modrinth", "datapack")),
            ("Модпаки", () => CatalogPage("Модпаки Modrinth", "modpack")));

    TabPage ToolsHubPage() =>
        CreateTabbedHub(
            "Инструменты",
            ("Java", JavaPage),
            ("Музыка", MusicPage),
            ("Производительность", PerformancePage),
            ("Серверы", ServersPage),
            ("Новости", NewsPage));

    

    TabPage SystemHubPage() =>
        CreateTabbedHub(
            "Настройки",
            ("Общие настройки", SettingsPage));

    TabPage DiagnosticsHubPage() =>
        CreateTabbedHub(
            "Инструменты",
            ("Проверка", DiagnosticsPage),
            ("Java runtime", JavaPage),
            ("Журнал", LogPage),
            ("Производительность", PerformancePage),
            ("Серверы", ServersPage),
            ("Музыка", MusicPage),
            ("Новости", NewsPage));

    

    void BuildUi()
    {
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 76,
            BackColor = Color.FromArgb(17, 19, 30),
            Padding = new Padding(18, 7, 18, 7)
        };

        var brand = new Panel
        {
            Location = new Point(18, 7),
            Size = new Size(250, 58),
            BackColor = Color.Transparent
        };
        var brandMark = CreateBrandMark();
        brandMark.Location = new Point(0, 5);
        var brandName = new Label
        {
            Text = "NovaCraft",
            AutoSize = true,
            Location = new Point(54, 3),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 19, FontStyle.Bold)
        };
        var brandCaption = new Label
        {
            Text = "MINECRAFT JAVA  ·  WINDOWS",
            AutoSize = true,
            Location = new Point(57, 34),
            ForeColor = Color.FromArgb(143, 158, 184),
            Font = new Font("Segoe UI Semibold", 7.7f, FontStyle.Bold)
        };
        brand.Controls.AddRange(new Control[] { brandMark, brandName, brandCaption });

        var activeProfile = settings.OfflineProfiles
            .FirstOrDefault(profile => profile.Id == settings.ActiveProfileId);
        var profileButton = ModernButton(
            "♙  " + (activeProfile?.Username ?? settings.Username),
            190,
            40);
        profileHeaderButton = profileButton;
        profileButton.Click += (_, _) => ShowNavigationPage(2);

        play.Text = "▶  Играть";
        play.Size = new Size(128, 40);
        play.FlatStyle = FlatStyle.Flat;
        play.FlatAppearance.BorderSize = 0;
        play.BackColor = Color.FromArgb(111, 79, 231);
        play.ForeColor = Color.White;
        play.Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);
        play.Cursor = Cursors.Hand;
        play.Click += async (_, _) => await LaunchAsync();

        var headerActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 334,
            Height = 48,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 7, 0, 0),
            Margin = Padding.Empty
        };
        headerActions.Controls.Add(play);
        headerActions.Controls.Add(profileButton);
        header.Controls.Add(headerActions);
        header.Controls.Add(brand);

        var sidebar = new Panel
        {
            Dock = DockStyle.Left,
            Width = 228,
            BackColor = Color.FromArgb(15, 17, 27),
            Padding = new Padding(10, 14, 10, 10)
        };

        var sidebarLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        sidebarLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
        sidebarLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sidebarLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));

        var sidebarBrand = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        sidebarBrand.Controls.Add(new Label
        {
            Text = "РАЗДЕЛЫ",
            AutoSize = true,
            Location = new Point(12, 16),
            ForeColor = Color.FromArgb(104, 114, 137),
            Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold)
        });
        var navScroll = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 3, 0, 0),
            Margin = new Padding(0)
        };

        var pages = new (string Name, string Glyph, Func<TabPage> Factory)[]
        {
            ("Главная", "⌂", HomePage),
            ("Каталог", "▦", CatalogHubPage),
            ("Профили", "♙", AccountPage),
            ("Настройки", "⚙", SystemHubPage),
            ("Диагностика", "✓", DiagnosticsHubPage)
        };

        foreach (var item in pages)
        {
            var page = new TabPage(item.Name)
            {
                BackColor = Color.FromArgb(13, 15, 25),
                Padding = new Padding(20)
            };
            navigationFactories.Add(item.Factory);
            navigationInitialized.Add(false);
            navigationPages.Add(page);
            pageHost.TabPages.Add(page);

            var button = new Button
            {
                Text = item.Name,
                Width = 204,
                Height = 50,
                Margin = new Padding(2, 3, 2, 5),
                TextAlign = ContentAlignment.MiddleLeft,
                Image = CreateNavIcon(item.Glyph),
                ImageAlign = ContentAlignment.MiddleLeft,
                TextImageRelation = TextImageRelation.ImageBeforeText,
                Padding = new Padding(13, 0, 8, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(15, 17, 27),
                ForeColor = Color.FromArgb(190, 198, 215),
                Font = new Font("Segoe UI Semibold", 10f),
                Cursor = Cursors.Hand,
                AccessibleName = item.Name
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(34, 31, 52);
            var index = navigationPages.Count - 1;
            var tooltip = new ToolTip { AutoPopDelay = 5000, InitialDelay = 350, ReshowDelay = 100 };
            tooltip.SetToolTip(button, item.Name);
            button.Click += (_, _) => ShowNavigationPage(index);
            navigationButtons.Add(button);
            navScroll.Controls.Add(button);
        }

        var sidebarFooter = new Label
        {
            Text = "NOVA CRAFT\n5 основных разделов",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(88, 97, 119),
            Font = new Font("Segoe UI Semibold", 8, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 0, 0)
        };

        sidebarLayout.Controls.Add(sidebarBrand, 0, 0);
        sidebarLayout.Controls.Add(navScroll, 0, 1);
        sidebarLayout.Controls.Add(sidebarFooter, 0, 2);
        sidebar.Controls.Add(sidebarLayout);

        status.Text = "Готов";
        status.Dock = DockStyle.Bottom;
        status.Height = 30;
        status.Padding = new Padding(14, 6, 0, 0);
        status.ForeColor = Color.FromArgb(185, 194, 210);
        status.BackColor = Color.FromArgb(24, 26, 34);

        Controls.Add(pageHost);
        Controls.Add(sidebar);
        Controls.Add(header);
        Controls.Add(status);

        ApplyDarkTheme(this);
        ShowNavigationPage(0);
    }

    void ShowNavigationPage(int index)
    {
        if (index < 0 || index >= navigationPages.Count) return;

        if (!navigationInitialized[index])
        {
            TabPage loaded;
            try
            {
                loaded = navigationFactories[index]();
            }
            catch (Exception ex)
            {
                AppDiagnostics.Report(ex, "Navigation." + navigationPages[index].Text);
                loaded = new TabPage(navigationPages[index].Text)
                {
                    BackColor = Color.FromArgb(13, 15, 25),
                    Padding = new Padding(24)
                };
                loaded.Controls.Add(new Label
                {
                    Text = "Этот раздел временно недоступен.\n\nNova Craft продолжит работать. Ошибка записана в LocalAppData\\NovaCraft\\logs\\startup-errors.log.",
                    AutoSize = false,
                    Size = new Size(820, 120),
                    ForeColor = Color.OrangeRed,
                    Font = new Font("Segoe UI", 10),
                    Location = new Point(24, 24)
                });
            }

            loaded.Dock = DockStyle.Fill;
            ApplyDarkTheme(loaded);
            var oldPage = navigationPages[index];
            var selected = pageHost.SelectedIndex == index;
            pageHost.TabPages.RemoveAt(index);
            pageHost.TabPages.Insert(index, loaded);
            navigationPages[index] = loaded;
            navigationInitialized[index] = true;
            oldPage.Dispose();
            if (selected) pageHost.SelectedIndex = index;
        }

        pageHost.SelectedIndex = index;
        for (var i = 0; i < navigationPages.Count; i++)
        {
            var selected = i == index;
            navigationButtons[i].BackColor = selected
                ? Color.FromArgb(42, 35, 69)
                : Color.FromArgb(18, 21, 32);
            navigationButtons[i].ForeColor = selected
                ? Color.White
                : Color.FromArgb(183, 193, 212);
            navigationButtons[i].FlatAppearance.BorderSize = 0;
            navigationButtons[i].FlatAppearance.MouseOverBackColor = selected
                ? Color.FromArgb(48, 40, 73)
                : Color.FromArgb(32, 36, 52);

            var iconKey = navigationButtons[i].AccessibleDescription;
            if (!string.IsNullOrWhiteSpace(iconKey))
            {
                var oldIcon = navigationButtons[i].Image;
                navigationButtons[i].Image = CreateShellIconBitmap(
                    iconKey,
                    selected
                        ? Color.FromArgb(214, 203, 255)
                        : Color.FromArgb(160, 177, 207),
                    24);
                oldIcon?.Dispose();
            }
        }

        if (index < ShellPageMetadata.Length)
        {
            if (shellPageTitle is { IsDisposed: false })
                shellPageTitle.Text = ShellPageMetadata[index].Title;
            if (shellPageSubtitle is { IsDisposed: false })
                shellPageSubtitle.Text = ShellPageMetadata[index].Subtitle;
            Text = "Nova Craft — " + ShellPageMetadata[index].Title;
        }
    }

    static void ApplyDarkTheme(Control root)
    {
        // This is deliberately safe to run more than once: pages and sub-tabs are
        // created lazily, so every newly materialized page must receive the same
        // palette as the shell without overwriting explicitly themed controls.
        foreach (Control c in root.Controls)
        {
            if (c is TabPage tabPage)
            {
                tabPage.BackColor = Color.FromArgb(13, 18, 30);
                tabPage.ForeColor = Color.FromArgb(231, 237, 248);
            }
            else if (c is TextBox textBox)
            {
                textBox.BackColor = Color.FromArgb(25, 32, 48);
                textBox.ForeColor = Color.FromArgb(239, 243, 251);
                textBox.BorderStyle = BorderStyle.FixedSingle;
            }
            else if (c is RichTextBox richTextBox)
            {
                richTextBox.BackColor = Color.FromArgb(16, 22, 35);
                richTextBox.ForeColor = Color.FromArgb(208, 219, 238);
                richTextBox.BorderStyle = BorderStyle.None;
            }
            else if (c is ComboBox combo)
            {
                combo.BackColor = Color.FromArgb(25, 32, 48);
                combo.ForeColor = Color.FromArgb(239, 243, 251);
                combo.FlatStyle = FlatStyle.Flat;
            }
            else if (c is NumericUpDown numeric)
            {
                numeric.BackColor = Color.FromArgb(25, 32, 48);
                numeric.ForeColor = Color.FromArgb(239, 243, 251);
            }
            else if (c is CheckBox checkBox)
            {
                checkBox.ForeColor = Color.FromArgb(213, 222, 239);
                if (checkBox.BackColor == SystemColors.Control)
                    checkBox.BackColor = Color.Transparent;
                checkBox.FlatStyle = FlatStyle.Flat;
            }
            else if (c is RadioButton radioButton)
            {
                radioButton.ForeColor = Color.FromArgb(213, 222, 239);
                if (radioButton.BackColor == SystemColors.Control)
                    radioButton.BackColor = Color.Transparent;
                radioButton.FlatStyle = FlatStyle.Flat;
            }
            else if (c is GroupBox groupBox)
            {
                groupBox.ForeColor = Color.FromArgb(213, 222, 239);
                if (groupBox.BackColor == SystemColors.Control)
                    groupBox.BackColor = Color.Transparent;
            }
            else if (c is Button button)
            {
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = Color.FromArgb(75, 87, 108);
                if (button.BackColor == SystemColors.Control)
                    button.BackColor = Color.FromArgb(38, 48, 68);
                button.ForeColor = Color.White;
                button.Cursor = Cursors.Hand;
            }
            else if (c is ListView list)
            {
                list.BackColor = Color.FromArgb(20, 27, 41);
                list.ForeColor = Color.FromArgb(232, 238, 248);
            }
            else if (c is ListBox box)
            {
                box.BackColor = Color.FromArgb(20, 27, 41);
                box.ForeColor = Color.FromArgb(232, 238, 248);
            }
            else if (c is TreeView tree)
            {
                tree.BackColor = Color.FromArgb(20, 27, 41);
                tree.ForeColor = Color.FromArgb(232, 238, 248);
                tree.BorderStyle = BorderStyle.None;
            }
            else if (c is DataGridView grid)
            {
                grid.BackgroundColor = Color.FromArgb(16, 22, 35);
                grid.GridColor = Color.FromArgb(44, 56, 79);
                grid.EnableHeadersVisualStyles = false;
                grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(26, 35, 53);
                grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(225, 233, 247);
                grid.DefaultCellStyle.BackColor = Color.FromArgb(20, 27, 41);
                grid.DefaultCellStyle.ForeColor = Color.FromArgb(232, 238, 248);
                grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(63, 55, 101);
                grid.DefaultCellStyle.SelectionForeColor = Color.White;
                grid.RowHeadersDefaultCellStyle.BackColor = Color.FromArgb(26, 35, 53);
                grid.RowHeadersDefaultCellStyle.ForeColor = Color.FromArgb(225, 233, 247);
            }
            else if (c is Label label &&
                     (label.ForeColor == SystemColors.ControlText || label.ForeColor == Color.Black))
            {
                label.ForeColor = Color.FromArgb(211, 221, 239);
            }
            else if (c is Panel panel && panel.BackColor == SystemColors.Control)
            {
                panel.BackColor = Color.FromArgb(13, 18, 30);
            }

            if (c.HasChildren)
                ApplyDarkTheme(c);
        }
    }

    

    Panel CreateHomeCard(string heading, Control content)
    {
        var card = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(23, 29, 44),
            TopColor = Color.FromArgb(30, 39, 59),
            BottomColor = Color.FromArgb(20, 27, 43),
            OutlineColor = Color.FromArgb(50, 65, 94),
            CornerRadius = 16,
            Padding = new Padding(16),
            Margin = new Padding(0, 0, 12, 12)
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.Transparent
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = heading,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(158, 176, 207),
            Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        }, 0, 0);
        content.Dock = DockStyle.Fill;
        layout.Controls.Add(content, 0, 1);
        card.Controls.Add(layout);
        return card;
    }

    void RefreshActiveAccountProfileUi()
    {
        RefreshShellProfileSummary();
        refreshAccountProfileSelection?.Invoke();
    }

    TabPage BuildsPage() =>
        BuildsPageFactory.Create(
            settings,
            version,
            gameLoader,
            ram,
            boost,
            gameDir,
            widthInput,
            heightInput,
            fullScreenInput,
            jvmArgsInput,
            javaPathOverrideInput,
            homeQuickVersion,
            homeQuickLoader,
            SaveSettings,
            message => status.Text = message,
            LaunchAsync,
            ChooseAndImportMrpackAsync,
            ChooseAndImportCurseForgePackAsync,
            ExportBuildMrpackAsync,
            RefreshActiveAccountProfileUi);

    

    

    

    static string OfflineUuid(string username) => OfflineProfileRules.OfflineUuid(username);

    async Task InstallCustomSkinLoaderAsync(Label result)
    {
        try
        {
            SaveSettings();
            var game = version.SelectedItem?.ToString() ?? settings.LastVersion;
            if (string.IsNullOrWhiteSpace(game))
                throw new InvalidOperationException("Сначала выбери версию Minecraft.");

            var loader = LoaderIds.Normalize(settings.ModLoader);
            if (loader == "vanilla")
                throw new InvalidOperationException(
                    "CustomSkinLoader требует Fabric, Forge или Quilt. Для Vanilla этот мод не подходит.");

            ResolveActiveInstance();
            var modsDirectory = Path.Combine(settings.GameDirectory, "mods");
            SetBusy(true, "Проверяю совместимость CustomSkinLoader…");
            result.Text = "Запрашиваю стабильную версию CustomSkinLoader в Modrinth…";

            var installResult = await ModrinthModInstallWorkflow.InstallAsync(
                this,
                http,
                "customskinloader",
                "CustomSkinLoader",
                game,
                loader,
                modsDirectory,
                message => result.Text = message,
                message => WriteLog(message));

            SyncActiveProfileSkinToGame();
            result.Text = installResult.InstalledFiles > 0
                ? "CustomSkinLoader установлен и добавлен в манифест обновлений. Активный скин подготовлен."
                : "CustomSkinLoader уже установлен. Активный скин подготовлен.";
            status.Text = "Skin Bridge готов";
        }
        catch (OperationCanceledException)
        {
            result.Text = "Установка Skin Bridge отменена.";
            status.Text = "Установка Skin Bridge отменена";
        }
        catch (Exception ex)
        {
            result.Text = "Не удалось установить Skin Bridge: " + ex.Message;
            Fail("Не удалось установить локальный Skin Bridge", ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    string GetProfileSkinPath(OfflineProfile profile) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft", "skins", profile.Id + ".png");

    void SyncActiveProfileSkinToGame()
    {
        var profile = settings.OfflineProfiles?.FirstOrDefault(x =>
            string.Equals(x.Id, settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        if (profile is null || string.IsNullOrWhiteSpace(profile.SkinPath))
            return;

        var nickname = NickValidator.Validate(profile.Username);
        if (!nickname.ok)
            throw new InvalidDataException("Для локального скина указан некорректный ник: " + nickname.error);

        var source = Path.GetFullPath(profile.SkinPath);
        if (!File.Exists(source))
            throw new FileNotFoundException("Сохранённый скин выбранного профиля не найден.", source);

        var sourceInfo = new FileInfo(source);
        if (sourceInfo.Length is < 1 or > 2_000_000)
            throw new InvalidDataException("Размер локального скина недопустим.");

        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Синхронизация скина остановлена: исходный PNG является символической ссылкой.");

        var bytes = File.ReadAllBytes(source);
        MinecraftSkinService.ValidateSkinPng(bytes);

        var targetDir = Path.Combine(
            Path.GetFullPath(settings.GameDirectory),
            "CustomSkinLoader",
            "LocalSkin",
            "skins");
        Directory.CreateDirectory(targetDir);
        var target = Path.Combine(targetDir, profile.Username + ".png");
        MinecraftSkinService.SavePngAtomically(bytes, target);
        WriteLog("Скин профиля " + profile.Username + " синхронизирован с активной сборкой: " + target);
    }

    static void CreatePresetSkin(string path, string preset)
    {
        var accent = preset switch
        {
            "Cyber Blue" => Color.FromArgb(48, 132, 232),
            "Emerald Scout" => Color.FromArgb(48, 174, 118),
            "Purple Neon" => Color.FromArgb(151, 77, 232),
            _ => Color.FromArgb(72, 88, 128)
        };
        var dark = Color.FromArgb(24, 27, 38);
        var skin = Color.FromArgb(224, 170, 128);
        var skinShadow = Color.FromArgb(186, 128, 94);
        var white = Color.FromArgb(225, 232, 242);
        var shoe = Color.FromArgb(16, 18, 25);

        using var bitmap = new Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;

        void Box(int x, int y, int w, int h, int d, Color front, Color side, Color top)
        {
            using var f = new SolidBrush(front);
            using var s = new SolidBrush(side);
            using var t = new SolidBrush(top);
            g.FillRectangle(t, x + d, y, w, d);
            g.FillRectangle(s, x, y + d, d, h);
            g.FillRectangle(f, x + d, y + d, w, h);
            g.FillRectangle(s, x + d + w, y + d, d, h);
            g.FillRectangle(s, x + d + w + d, y + d, w, h);
            g.FillRectangle(t, x + d + w, y, w, d);
        }

        Box(0, 0, 8, 8, 8, skin, skinShadow, Color.FromArgb(244, 194, 151));
        Box(16, 16, 8, 12, 4, accent, dark, Color.FromArgb(90, 105, 132));
        Box(40, 16, 4, 12, 4, accent, dark, Color.FromArgb(90, 105, 132));
        Box(32, 48, 4, 12, 4, accent, dark, Color.FromArgb(90, 105, 132));
        Box(0, 16, 4, 12, 4, shoe, dark, Color.FromArgb(45, 49, 59));
        Box(16, 48, 4, 12, 4, shoe, dark, Color.FromArgb(45, 49, 59));

        using var hair = new SolidBrush(dark);
        using var eye = new SolidBrush(white);
        using var pupil = new SolidBrush(Color.FromArgb(30, 39, 55));
        using var mouth = new SolidBrush(skinShadow);
        g.FillRectangle(hair, 8, 8, 8, 3);
        g.FillRectangle(hair, 8, 8, 2, 5);
        g.FillRectangle(eye, 10, 11, 1, 1);
        g.FillRectangle(eye, 13, 11, 1, 1);
        g.FillRectangle(pupil, 10, 11, 1, 1);
        g.FillRectangle(pupil, 13, 11, 1, 1);
        g.FillRectangle(mouth, 11, 13, 4, 1);

        Box(16, 32, 8, 12, 4, Color.FromArgb(
            Math.Min(255, accent.R + 10),
            Math.Min(255, accent.G + 10),
            Math.Min(255, accent.B + 10)), accent, Color.FromArgb(115, 125, 150));
        using var stripe = new SolidBrush(white);
        g.FillRectangle(stripe, 20, 36, 8, 2);

        // Outer hat layer: a simple dark cap with an accent stripe.
        using var cap = new SolidBrush(dark);
        g.FillRectangle(cap, 40, 8, 8, 3);
        g.FillRectangle(cap, 40, 8, 2, 8);
        using var capAccent = new SolidBrush(accent);
        g.FillRectangle(capAccent, 40, 10, 8, 1);

        using var accentBrush = new SolidBrush(accent);
        g.FillRectangle(accentBrush, 44, 44, 4, 4);
        g.FillRectangle(accentBrush, 52, 60, 4, 2);
        g.FillRectangle(accentBrush, 20, 60, 4, 2);

        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    static void GenOpenSkinStudio()
    {
        try { Process.Start(new ProcessStartInfo("https://skinsrestorer.net/skin-upload") { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show("Не удалось открыть Skin Studio: " + ex.Message); }
    }

    async Task InstallPerformanceModAsync()
    {
        try
        {
            SaveSettings();
            var game = version.SelectedItem?.ToString() ?? settings.LastVersion;
            if (string.IsNullOrWhiteSpace(game))
                throw new InvalidOperationException("Сначала выбери версию Minecraft.");

            var loader = settings.ModLoader?.Trim().ToLowerInvariant() ?? "";
            ResolveActiveInstance();
            var modsDirectory = Path.Combine(settings.GameDirectory, "mods");

            var hardware = HardwareDiagnosticsService.Detect();
            var compatibilityIssue = HardwareDiagnosticsService.GetModernRendererCompatibilityIssue(hardware);
            if (compatibilityIssue is not null)
            {
                var recommendations = PerformanceModCatalog.ForLegacyOpenGl(loader);
                var preview = string.Join(
                    Environment.NewLine,
                    recommendations.Select(item => "• " + item.Name + " — " + item.Benefit));

                var approval = MessageBox.Show(
                    this,
                    "Nova Craft не будет устанавливать Sodium или Embeddium на неподтверждённой графике.\n\n" +
                    compatibilityIssue + "\n\n" +
                    "Вместо замены рендерера доступен набор более осторожных оптимизаций для старых видеокарт:\n" +
                    preview + "\n\n" +
                    "Каждый проект будет отдельно проверен Modrinth на точную версию Minecraft и загрузчик. " +
                    "Modrinth не проверяет совместимость конкретной модели GPU или драйвера. " +
                    "Устанавливаются только стабильные релизы с официального CDN и проверкой SHA-512. " +
                    "Моды будут записаны в манифест Nova Craft и попадут в дальнейшую проверку обновлений.\n\n" +
                    "Это может уменьшить задержки, расход памяти и лишнюю отрисовку, но не гарантирует прирост FPS, " +
                    "особенно если упор именно в мощность видеокарты. Продолжить?",
                    "Профиль старой видеокарты",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (approval != DialogResult.Yes)
                    return;

                var installedFiles = 0;
                var alreadyInstalled = 0;
                var failures = new List<string>();
                var cancelled = false;
                SetBusy(true, "Готовлю совместимый набор оптимизаций…");

                foreach (var recommendation in recommendations)
                {
                    status.Text = "Проверяю " + recommendation.Name + " для Minecraft " + game + "…";
                    try
                    {
                        var installResult = await ModrinthModInstallWorkflow.InstallAsync(
                            this,
                            http,
                            recommendation.ProjectId,
                            recommendation.Name,
                            game,
                            loader,
                            modsDirectory,
                            message => status.Text = message,
                            message => WriteLog(message));

                        installedFiles += installResult.InstalledFiles;
                        alreadyInstalled += installResult.AlreadyInstalledFiles;
                        if (!string.IsNullOrWhiteSpace(installResult.CleanupWarning))
                            failures.Add(recommendation.Name + ": " + installResult.CleanupWarning);
                    }
                    catch (OperationCanceledException)
                    {
                        cancelled = true;
                        break;
                    }
                    catch (Exception installError)
                    {
                        failures.Add(recommendation.Name + ": " + installError.Message);
                        WriteLog("Не удалось установить оптимизацию " + recommendation.Name + ": " + installError);
                    }
                }

                var summary = "Новых файлов установлено: " + installedFiles +
                    "\nУже присутствовали: " + alreadyInstalled;
                if (cancelled)
                    summary += "\nУстановка остановлена пользователем.";
                if (failures.Count > 0)
                    summary += "\n\nНе установлено или требуется внимание:\n" +
                        string.Join(Environment.NewLine, failures.Take(10));

                status.Text = cancelled
                    ? "Установка набора оптимизаций остановлена."
                    : "Проверка набора оптимизаций завершена.";
                MessageBox.Show(
                    this,
                    summary,
                    "Результат оптимизаций",
                    MessageBoxButtons.OK,
                    failures.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                return;
            }

            var (projectId, projectName, _) = PerformanceModCatalog.ForLoader(loader);
            SetBusy(true, "Проверяю стабильную версию " + projectName + " в Modrinth…");
            var result = await ModrinthModInstallWorkflow.InstallAsync(
                this,
                http,
                projectId,
                projectName,
                game,
                loader,
                modsDirectory,
                message => status.Text = message,
                message => WriteLog(message));

            status.Text = result.InstalledFiles > 0
                ? projectName + " установлен и добавлен в список обновлений."
                : projectName + " уже установлен.";
            MessageBox.Show(
                this,
                "Новых файлов: " + result.InstalledFiles +
                "\nУже присутствовали: " + result.AlreadyInstalledFiles +
                "\n\nФайлы проверены по SHA-512 и записаны в манифест Nova Craft. " +
                "Их можно обновлять через раздел «Проверить обновления».",
                "Результат установки",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            status.Text = "Установка оптимизации отменена; незавершённые файлы очищены.";
        }
        catch (Exception ex)
        {
            Fail("Не удалось установить оптимизации производительности", ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

        async Task<string> QueryMinecraftServerAsync(string host, int port)
    {
        using var tcp = new System.Net.Sockets.TcpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await tcp.ConnectAsync(host, port, cts.Token);
        using var stream = tcp.GetStream();

        static void WriteVarInt(Stream stream, int value)
        {
            uint v = unchecked((uint)value);
            do
            {
                var b = (byte)(v & 0x7F);
                v >>= 7;
                if (v != 0) b |= 0x80;
                stream.WriteByte(b);
            } while (v != 0);
        }

        static async Task<int> ReadVarIntAsync(Stream stream, CancellationToken token)
        {
            var result = 0; var shift = 0;
            while (shift < 35)
            {
                var b = new byte[1];
                var n = await stream.ReadAsync(b.AsMemory(0,1), token);
                if (n == 0) throw new EndOfStreamException("Сервер закрыл соединение.");
                result |= (b[0] & 0x7F) << shift;
                if ((b[0] & 0x80) == 0) return result;
                shift += 7;
            }
            throw new InvalidDataException("Некорректный VarInt.");
        }

        var hostBytes = Encoding.UTF8.GetBytes(host);
        using var payload = new MemoryStream();
        WriteVarInt(payload, 0);
        WriteVarInt(payload, 765);
        WriteVarInt(payload, hostBytes.Length); payload.Write(hostBytes);
        payload.WriteByte((byte)(port >> 8)); payload.WriteByte((byte)port);
        WriteVarInt(payload, 1);
        WriteVarInt(stream, (int)payload.Length + 1); stream.WriteByte(0); payload.Position = 0; payload.CopyTo(stream);
        WriteVarInt(stream, 1); stream.WriteByte(0);

        await stream.FlushAsync(cts.Token);
        _ = await ReadVarIntAsync(stream, cts.Token);
        _ = await ReadVarIntAsync(stream, cts.Token);
        var length = await ReadVarIntAsync(stream, cts.Token);
        if (length <= 0 || length > 2_000_000) throw new InvalidDataException("Слишком большой ответ сервера.");
        var data = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await stream.ReadAsync(data.AsMemory(read, length-read), cts.Token);
            if (n == 0) throw new EndOfStreamException("Неполный ответ сервера.");
            read += n;
        }
        var json = Encoding.UTF8.GetString(data);
        var node = JsonNode.Parse(json);
        var description = node?["description"]?.ToString()?.Replace("\n"," ") ?? "Minecraft server";
        var online = node?["players"]?["online"]?.ToString() ?? "?";
        var max = node?["players"]?["max"]?.ToString() ?? "?";
        return "Онлайн: " + online + "/" + max + " · " + description;
    }

    

    

    async Task<string> CheckJavaAsync()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "java",
                Arguments = "-version",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Java не найдена.");
            var stderr = await process.StandardError.ReadToEndAsync();
            var stdout = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            var text = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            if (process.ExitCode != 0) throw new InvalidOperationException(text.Trim());
            var selected = version.SelectedItem?.ToString() ?? settings.LastVersion;
            var required = selected.StartsWith("1.20.5", StringComparison.OrdinalIgnoreCase) ||
                           selected.StartsWith("1.20.6", StringComparison.OrdinalIgnoreCase) ||
                           selected.StartsWith("1.21", StringComparison.OrdinalIgnoreCase)
                ? "Java 21"
                : selected.StartsWith("1.18", StringComparison.OrdinalIgnoreCase) ||
                  selected.StartsWith("1.19", StringComparison.OrdinalIgnoreCase) ||
                  selected.StartsWith("1.20.", StringComparison.OrdinalIgnoreCase)
                    ? "Java 17"
                    : "Java 8+";
            WriteLog("Java: " + text.Trim());
            return "Java найдена. Для " + selected + " рекомендуется " + required + ".\n\n" + text.Trim();
        }
        catch (Exception ex)
        {
            WriteLog("Проверка Java: " + ex);
            return "Java не удалось проверить автоматически.\n\n" + ex.Message;
        }
    }

    Control Labeled(string text, Control control, int x, int y, int width)
    {
        var panel=new Panel{Bounds=new Rectangle(x,y,width,62)};
        panel.Controls.Add(new Label{Text=text,AutoSize=true,Location=new Point(0,0),ForeColor=Color.Silver});
        control.SetBounds(0,25,width,34); panel.Controls.Add(control); return panel;
    }

    void RestoreCachedVersionCatalog()
    {
        if (!versionCatalogCache.TryLoad(out var catalog, out var cachedAtUtc, out var cacheError))
        {
            if (!string.IsNullOrWhiteSpace(cacheError))
                WriteLog("Кэш каталога версий недоступен: " + cacheError);
            return;
        }

        var previousSelection = version.SelectedItem?.ToString() ?? settings.LastVersion;
        ApplyVersionCatalog(catalog, previousSelection, persistSettings: false);
        var age = DateTimeOffset.UtcNow - cachedAtUtc;
        var ageText = age.TotalDays >= 1
            ? $"{Math.Floor(age.TotalDays):N0} дн. назад"
            : age.TotalHours >= 1
                ? $"{Math.Floor(age.TotalHours):N0} ч. назад"
                : $"{Math.Max(1, (int)age.TotalMinutes):N0} мин. назад";
        status.Text = $"Загружен сохранённый каталог версий ({availableVersions.Count:N0}), обновлён {ageText}. Проверяю сеть…";
        WriteLog($"Локальный кэш каталога Minecraft загружен: {availableVersions.Count} версий; дата кэша {cachedAtUtc:u}.");
    }

    string ApplyVersionCatalog(
        MinecraftVersionCatalog catalog,
        string previousSelection,
        bool persistSettings)
    {
        if (catalog.Versions.Count == 0)
            throw new InvalidDataException("Каталог Minecraft не содержит версий.");

        availableVersions.Clear();
        availableVersions.AddRange(catalog.Versions);

        version.BeginUpdate();
        try
        {
            version.Items.Clear();
            foreach (var entry in availableVersions)
                version.Items.Add(entry.Id);
        }
        finally
        {
            version.EndUpdate();
        }

        var preferred = availableVersions.Any(entry =>
            string.Equals(entry.Id, previousSelection, StringComparison.OrdinalIgnoreCase))
            ? previousSelection
            : availableVersions.FirstOrDefault(entry =>
                string.Equals(entry.Id, catalog.LatestRelease, StringComparison.OrdinalIgnoreCase))?.Id
              ?? availableVersions.FirstOrDefault(entry => entry.Type == "release")?.Id
              ?? availableVersions[0].Id;

        version.SelectedItem = preferred;
        if (homeQuickVersion is { IsDisposed: false })
        {
            var quickSelection = homeQuickVersion.SelectedItem?.ToString() ?? previousSelection;
            homeQuickVersion.BeginUpdate();
            try
            {
                homeQuickVersion.Items.Clear();
                foreach (var entry in availableVersions)
                    homeQuickVersion.Items.Add(entry.Id);
            }
            finally
            {
                homeQuickVersion.EndUpdate();
            }

            homeQuickVersion.SelectedItem = homeQuickVersion.Items.Contains(quickSelection)
                ? quickSelection
                : preferred;
        }

        if (persistSettings)
        {
            settings.LastVersion = preferred;
            SettingsService.Save(settings);
        }

        updateVersionCatalogUi?.Invoke();
        return preferred;
    }

    async Task RefreshVersionsAsync()
    {
        if (versionsLoading)
            return;

        versionsLoading = true;
        try
        {
            status.Text = "Получение полного списка версий Mojang…";
            var previousSelection = version.SelectedItem?.ToString() ?? settings.LastVersion;
            MinecraftVersionCatalog catalog;
            var loadedFromCache = false;
            DateTimeOffset cachedAtUtc = default;

            try
            {
                // A tiny manifest should not leave the launcher frozen for minutes on blocked
                // or unstable connections. A usable local cache remains available offline.
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
                catalog = await MinecraftVersionCatalogService.FetchAsync(http, timeout.Token);

                try
                {
                    versionCatalogCache.Save(catalog);
                }
                catch (Exception cacheWriteException) when (
                    cacheWriteException is IOException or UnauthorizedAccessException)
                {
                    WriteLog("Каталог обновлён, но не удалось записать кэш: " + cacheWriteException);
                }
            }
            catch (Exception networkException) when (
                networkException is HttpRequestException or OperationCanceledException or
                IOException or JsonException or InvalidDataException)
            {
                if (!versionCatalogCache.TryLoad(out catalog, out cachedAtUtc, out var cacheError))
                    throw new InvalidOperationException(
                        "Не удалось получить каталог Mojang, а пригодный локальный кэш отсутствует. " +
                        (cacheError ?? "Причина кэша не указана."),
                        networkException);

                loadedFromCache = true;
                WriteLog("Сеть недоступна; используется локальный каталог Minecraft. " +
                         "Ошибка сети: " + networkException.Message);
            }

            ApplyVersionCatalog(catalog, previousSelection, persistSettings: true);

            if (loadedFromCache)
            {
                status.Text = $"Офлайн-каталог: {availableVersions.Count:N0} версий. Кэш сохранён {cachedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}.";
            }
            else
            {
                WriteLog($"Каталог Mojang обновлён: {availableVersions.Count} версий, включая релизы, снапшоты и архивные версии.");
                status.Text = $"Каталог версий обновлён: {availableVersions.Count:N0} записей.";
            }
        }
        catch (Exception ex)
        {
            WriteLog("Не удалось обновить каталог версий: " + ex);
            Fail("Не удалось получить официальный список версий", ex);
        }
        finally
        {
            versionsLoading = false;
        }
    }

    

    

    

    

    

    

    

    static void DisposeChildControls(Control parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        var children = parent.Controls.Cast<Control>().ToArray();
        parent.SuspendLayout();
        try
        {
            foreach (var child in children)
            {
                parent.Controls.Remove(child);
                child.Dispose();
            }
        }
        finally
        {
            parent.ResumeLayout();
        }
    }

    static void DrawProjectFallbackIcon(
        Graphics graphics,
        Rectangle bounds,
        string title,
        string projectIdentity,
        Color providerAccent)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        var identity = string.IsNullOrWhiteSpace(projectIdentity) ? title : projectIdentity;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity ?? "unknown"));
        var first = Color.FromArgb(
            255,
            30 + hash[0] % 42,
            34 + hash[1] % 48,
            56 + hash[2] % 60);
        var second = Color.FromArgb(
            255,
            22 + hash[3] % 28,
            28 + hash[4] % 34,
            46 + hash[5] % 46);

        using (var background = new System.Drawing.Drawing2D.LinearGradientBrush(
            bounds, first, second, 42f))
        {
            graphics.FillRectangle(background, bounds);
        }

        var diameter = Math.Max(12, Math.Min(bounds.Width, bounds.Height) * 3 / 4);
        var ornament = new Rectangle(
            bounds.Left + (bounds.Width - diameter) / 2,
            bounds.Top + (bounds.Height - diameter) / 2,
            diameter,
            diameter);
        using (var ring = new Pen(Color.FromArgb(70, providerAccent), Math.Max(1f, bounds.Width / 36f)))
            graphics.DrawEllipse(ring, ornament);

        var initials = string.Concat(
            (title ?? string.Empty)
                .Split(new[] { ' ', '-', '_', '.', ':', '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Take(2)
                .Select(part => part[0]))
            .ToUpperInvariant();
        if (initials.Length == 0)
            initials = "MC";

        using var font = new Font(
            "Segoe UI Semibold",
            Math.Max(12f, bounds.Width * 0.30f),
            FontStyle.Bold,
            GraphicsUnit.Point);
        TextRenderer.DrawText(
            graphics,
            initials,
            font,
            Rectangle.Inflate(bounds, -3, -3),
            Color.FromArgb(239, 244, 255),
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis);
    }

    void LayoutProjectCards(FlowLayoutPanel container)
    {
        if (container.IsDisposed || container.ClientSize.Width <= 1)
            return;

        const int spacing = 14;
        const int outerMargin = 16;
        var availableWidth = Math.Max(360,
            container.ClientSize.Width - container.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 4);
        var columns = Math.Clamp((availableWidth + spacing) / (450 + spacing), 1, 3);
        var cardWidth = (availableWidth - spacing * (columns - 1)) / columns - outerMargin;
        cardWidth = columns == 1
            ? Math.Clamp(cardWidth, 380, 720)
            : Math.Clamp(cardWidth, 420, 560);

        foreach (Control child in container.Controls)
        {
            if (child is PremiumSurfacePanel card && card.Width != cardWidth)
                card.Width = cardWidth;
        }
    }

    Panel CreateProjectCard(JsonNode hit, out PictureBox icon, string projectType = "mod")
    {
        var projectId = hit?["project_id"]?.ToString() ?? "";
        var slug = hit?["slug"]?.ToString() ?? projectId;
        var title = hit?["title"]?.ToString() ?? "Без названия";
        var description = hit?["description"]?.ToString() ?? "Описание отсутствует";
        var author = hit?["author"]?.ToString() ?? "Автор не указан";
        var downloads = long.TryParse(hit?["downloads"]?.ToString(), out var count) ? count.ToString("N0") : "—";
        var follows = long.TryParse(hit?["follows"]?.ToString(), out var followCount) ? followCount.ToString("N0") : "—";
        var accent = Color.FromArgb(76, 205, 145);

        var card = new PremiumSurfacePanel
        {
            Width = 420,
            Height = 232,
            Margin = new Padding(8),
            Padding = Padding.Empty,
            TopColor = Color.FromArgb(29, 38, 59),
            BottomColor = Color.FromArgb(18, 25, 42),
            OutlineColor = Color.FromArgb(51, 67, 96),
            CornerRadius = 18,
            Tag = "modrinth:" + projectId
        };

        var iconTile = new PictureBox
        {
            Location = new Point(17, 18),
            Size = new Size(72, 72),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.FromArgb(34, 46, 67),
            Padding = new Padding(3),
            AccessibleName = "Иконка проекта " + title
        };
        iconTile.Paint += (_, e) =>
        {
            if (iconTile.Image is not null) return;
            DrawProjectFallbackIcon(e.Graphics, iconTile.ClientRectangle, title, projectId, accent);
        };

        iconTile.Disposed += (_, _) =>
        {
            iconTile.Image?.Dispose();
            iconTile.Image = null;
        };
        icon = iconTile;

        var galleryImages = ProjectGalleryImageCatalog.FromModrinth(hit);
        if (galleryImages.Count > 0)
        {
            iconTile.Cursor = Cursors.Hand;
            iconTile.AccessibleDescription = "Открыть галерею изображений проекта. Изображений: " + galleryImages.Count;
            iconTile.Click += (_, _) =>
            {
                using var gallery = new ProjectGalleryDialog(
                    title,
                    "Modrinth",
                    ProjectImageProvider.Modrinth,
                    galleryImages);
                gallery.ShowDialog(this);
            };
        }

        var source = new Label
        {
            Text = "MODRINTH",
            AutoSize = true,
            Location = new Point(106, 17),
            ForeColor = accent,
            Font = new Font("Segoe UI Semibold", 8f, FontStyle.Bold)
        };
        var type = new Label
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Text = projectType.ToUpperInvariant(),
            AutoSize = true,
            Location = new Point(321, 16),
            ForeColor = Color.FromArgb(183, 197, 221),
            BackColor = Color.FromArgb(37, 48, 70),
            Font = new Font("Segoe UI Semibold", 7.3f, FontStyle.Bold),
            Padding = new Padding(7, 3, 7, 3)
        };
        var name = new Label
        {
            Text = title,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(106, 40),
            Size = new Size(292, 29),
            ForeColor = Color.FromArgb(246, 248, 253),
            Font = new Font("Segoe UI Semibold", 12.3f, FontStyle.Bold),
            AutoEllipsis = true
        };
        var by = new Label
        {
            Text = "Автор  ·  " + author,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(107, 70),
            Size = new Size(290, 19),
            ForeColor = Color.FromArgb(157, 173, 199),
            Font = new Font("Segoe UI", 8.4f),
            AutoEllipsis = true
        };
        var divider = new Panel
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(17, 105),
            Size = new Size(386, 1),
            BackColor = Color.FromArgb(48, 63, 91)
        };
        var desc = new Label
        {
            Text = description,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(18, 118),
            Size = new Size(384, 43),
            ForeColor = Color.FromArgb(207, 216, 232),
            Font = new Font("Segoe UI", 8.8f),
            AutoEllipsis = true
        };
        var stats = new Label
        {
            Text = "↓  " + downloads + " загрузок     ·     ★  " + follows,
            Location = new Point(18, 183),
            Size = new Size(235, 24),
            ForeColor = Color.FromArgb(151, 168, 194),
            Font = new Font("Segoe UI", 8.2f)
        };

        var canInstallHere = projectType is "mod" or "resourcepack" or "shader" or "datapack" or "modpack";
        var action = new PremiumActionButton
        {
            Text = projectType == "modpack" ? "Установить сборку" : canInstallHere ? "Установить" : "Открыть",
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
            Location = new Point(264, 176),
            Size = new Size(138, 39),
            Tag = projectId,
            BackColor = Color.FromArgb(117, 89, 237),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 8.9f, FontStyle.Bold),
            CornerRadius = 10,
            AccessibleName = (canInstallHere ? "Установить " : "Открыть ") + title
        };

        if (projectType == "mod")
            action.Click += async (_, _) => { selectedModProject = projectId; selectedModTitle = title; await DownloadSelectedModAsync(); };
        else if (projectType is "resourcepack" or "shader")
            action.Click += async (_, _) => await DownloadCatalogArchiveAsync(projectId, title, projectType);
        else if (projectType == "datapack")
            action.Click += async (_, _) => await DownloadCatalogArchiveAsync(projectId, title, projectType, selectedDatapackWorldDirectory);
        else if (projectType == "modpack")
            action.Click += async (_, _) => await DownloadAndImportModrinthPackAsync(projectId, title);
        else
            action.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("https://modrinth.com/" + projectType + "/" + Uri.EscapeDataString(slug)) { UseShellExecute = true }); }
                catch (Exception ex) { Fail("Не удалось открыть страницу проекта", ex); }
            };

        card.Controls.AddRange(new Control[] { iconTile, source, type, name, by, divider, desc, stats, action });
        return card;
    }

    Panel CreateCurseForgeProjectCard(JsonObject project, bool modpack, out PictureBox icon)
    {
        var modId = int.TryParse(project["id"]?.ToString(), out var parsedId) ? parsedId : 0;
        var title = project["name"]?.ToString() ?? "Без названия";
        var description = project["summary"]?.ToString() ?? "Описание отсутствует";
        var author = project["authors"]?.AsArray().FirstOrDefault()?["name"]?.ToString() ?? "Автор не указан";
        var downloads = long.TryParse(project["downloadCount"]?.ToString(), out var count) ? count.ToString("N0") : "—";
        var accent = Color.FromArgb(242, 164, 77);

        var card = new PremiumSurfacePanel
        {
            Width = 420,
            Height = 232,
            Margin = new Padding(8),
            Padding = Padding.Empty,
            TopColor = Color.FromArgb(35, 37, 54),
            BottomColor = Color.FromArgb(21, 25, 40),
            OutlineColor = Color.FromArgb(74, 62, 56),
            CornerRadius = 18,
            Tag = "curseforge:" + modId
        };

        var picture = new PictureBox
        {
            Location = new Point(17, 18),
            Size = new Size(72, 72),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.FromArgb(48, 45, 57),
            Padding = new Padding(3),
            AccessibleName = "Иконка проекта " + title
        };
        picture.Paint += (_, e) =>
        {
            if (picture.Image is not null) return;
            DrawProjectFallbackIcon(e.Graphics, picture.ClientRectangle, title, modId.ToString(), accent);
        };

        picture.Disposed += (_, _) =>
        {
            picture.Image?.Dispose();
            picture.Image = null;
        };
        icon = picture;

        var galleryImages = ProjectGalleryImageCatalog.FromCurseForge(project);
        if (galleryImages.Count > 0)
        {
            picture.Cursor = Cursors.Hand;
            picture.AccessibleDescription = "Открыть галерею изображений проекта. Изображений: " + galleryImages.Count;
            picture.Click += (_, _) =>
            {
                using var gallery = new ProjectGalleryDialog(
                    title,
                    "CurseForge",
                    ProjectImageProvider.CurseForge,
                    galleryImages);
                gallery.ShowDialog(this);
            };
        }

        var source = new Label
        {
            Text = "CURSEFORGE",
            AutoSize = true,
            Location = new Point(106, 17),
            ForeColor = accent,
            Font = new Font("Segoe UI Semibold", 8f, FontStyle.Bold)
        };
        var type = new Label
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Text = modpack ? "MODPACK" : "MOD",
            AutoSize = true,
            Location = new Point(333, 16),
            ForeColor = Color.FromArgb(215, 199, 178),
            BackColor = Color.FromArgb(56, 47, 43),
            Font = new Font("Segoe UI Semibold", 7.3f, FontStyle.Bold),
            Padding = new Padding(7, 3, 7, 3)
        };
        var name = new Label
        {
            Text = title,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(106, 40),
            Size = new Size(292, 29),
            ForeColor = Color.FromArgb(246, 248, 253),
            Font = new Font("Segoe UI Semibold", 12.3f, FontStyle.Bold),
            AutoEllipsis = true
        };
        var by = new Label
        {
            Text = "Автор  ·  " + author,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(107, 70),
            Size = new Size(290, 19),
            ForeColor = Color.FromArgb(167, 169, 185),
            Font = new Font("Segoe UI", 8.4f),
            AutoEllipsis = true
        };
        var divider = new Panel
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(17, 105),
            Size = new Size(386, 1),
            BackColor = Color.FromArgb(62, 57, 61)
        };
        var desc = new Label
        {
            Text = description,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(18, 118),
            Size = new Size(384, 43),
            ForeColor = Color.FromArgb(211, 214, 224),
            Font = new Font("Segoe UI", 8.8f),
            AutoEllipsis = true
        };
        var stats = new Label
        {
            Text = "↓  " + downloads + " загрузок",
            Location = new Point(18, 183),
            Size = new Size(235, 24),
            ForeColor = Color.FromArgb(169, 165, 170),
            Font = new Font("Segoe UI", 8.2f)
        };
        var action = new PremiumActionButton
        {
            Text = modpack ? "Установить сборку" : "Установить мод",
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
            Location = new Point(264, 176),
            Size = new Size(138, 39),
            Tag = modId,
            BackColor = Color.FromArgb(117, 89, 237),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 8.7f, FontStyle.Bold),
            CornerRadius = 10,
            Enabled = modId > 0,
            AccessibleName = (modpack ? "Установить сборку " : "Установить мод ") + title
        };
        if (modpack)
            action.Click += async (_, _) => await DownloadAndImportCurseForgePackAsync(modId, title);
        else
            action.Click += async (_, _) => await DownloadCurseForgeModAsync(modId, title);

        card.Controls.AddRange(new Control[] { picture, source, type, name, by, divider, desc, stats, action });
        return card;
    }

    async Task LoadCurseForgeIconAsync(
        PictureBox picture,
        string? imageUrl,
        JsonArray? screenshots,
        string projectId,
        SemaphoreSlim gate)
    {
        if (picture.IsDisposed)
            return;

        // Only use artwork returned for this exact CurseForge project.
        // Logo is preferred; if it is missing or broken, try up to three project screenshots.
        var candidates = new List<Uri>();
        void AddCandidate(string? value)
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out var candidate) &&
                candidate.Scheme == Uri.UriSchemeHttps &&
                string.IsNullOrEmpty(candidate.UserInfo) &&
                candidate.Host.Equals("media.forgecdn.net", StringComparison.OrdinalIgnoreCase) &&
                !candidates.Contains(candidate))
            {
                candidates.Add(candidate);
            }
        }

        AddCandidate(imageUrl);
        if (screenshots is not null)
        {
            foreach (var item in screenshots.Take(3))
            {
                AddCandidate(item?["thumbnailUrl"]?.ToString());
                AddCandidate(item?["url"]?.ToString());
            }
        }

        if (candidates.Count == 0)
            return;

        await gate.WaitAsync();
        try
        {
            Exception? lastError = null;
            foreach (var uri in candidates)
            {
                if (picture.IsDisposed)
                    return;

                try
                {
                    using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
                    response.EnsureSuccessStatusCode();
                    var finalUri = response.RequestMessage?.RequestUri ?? uri;
                    if (finalUri.Scheme != Uri.UriSchemeHttps ||
                        !finalUri.Host.Equals("media.forgecdn.net", StringComparison.OrdinalIgnoreCase))
                        throw new SecurityException("Изображение CurseForge перенаправлено на посторонний домен.");

                    var contentType = response.Content.Headers.ContentType?.MediaType;
                    if (contentType is null ||
                        !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (response.Content.Headers.ContentLength is long length &&
                        (length <= 0 || length > 5 * 1024 * 1024))
                        continue;

                    var bytes = await ReadBoundedContentAsync(response.Content, 5 * 1024 * 1024);
                    using var memory = new MemoryStream(bytes, writable: false);
                    using var image = Image.FromStream(memory, useEmbeddedColorManagement: true, validateImageData: true);
                    var bitmap = new Bitmap(image);
                    if (picture.IsDisposed)
                    {
                        bitmap.Dispose();
                        return;
                    }

                    picture.Image?.Dispose();
                    picture.Image = bitmap;
                    return;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }

            if (lastError is not null)
                WriteLog($"Иконка/скриншот CurseForge для проекта {projectId} не загружен: {lastError.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    static async Task<byte[]> ReadBoundedContentAsync(HttpContent content, int maxBytes)
    {
        await using var input = await content.ReadAsStreamAsync();
        using var output = new MemoryStream(Math.Min(maxBytes, 1024 * 1024));
        var buffer = new byte[81920];
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length));
            if (read == 0) break;
            if (output.Length + read > maxBytes)
                throw new InvalidDataException($"Загружаемый файл превышает лимит {maxBytes / (1024 * 1024)} МБ.");
            await output.WriteAsync(buffer.AsMemory(0, read));
        }
        return output.ToArray();
    }

    static bool IsAllowedProjectImageUrl(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               uri.Scheme == Uri.UriSchemeHttps &&
               string.IsNullOrEmpty(uri.UserInfo) &&
               (uri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.Equals("images.modrinth.com", StringComparison.OrdinalIgnoreCase));
    }

    async Task LoadProjectIconAsync(
        PictureBox picture,
        string? iconUrl,
        SemaphoreSlim gate,
        string? projectId = null)
    {
        if (picture.IsDisposed)
            return;

        await gate.WaitAsync();
        try
        {
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            async Task<bool> TryLoadUrlAsync(string? value)
            {
                if (!IsAllowedProjectImageUrl(value) || !tried.Add(value!))
                    return false;

                var cacheRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "NovaCraft", "cache", "project-icons");
                Directory.CreateDirectory(cacheRoot);
                var cacheKey = Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes((projectId ?? "unknown") + "\n" + value)));
                var cacheFile = Path.Combine(cacheRoot, cacheKey + ".img");
                byte[] bytes = Array.Empty<byte>();

                try
                {
                    if (File.Exists(cacheFile))
                    {
                        var length = new FileInfo(cacheFile).Length;
                        if (length <= 0 || length > 5 * 1024 * 1024)
                            File.Delete(cacheFile);
                        else
                            bytes = await File.ReadAllBytesAsync(cacheFile);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    WriteLog("Кэш иконки проекта недоступен: " + ex.Message);
                }

                if (bytes.Length == 0)
                {
                    using var response = await http.GetAsync(
                        new Uri(value!, UriKind.Absolute),
                        HttpCompletionOption.ResponseHeadersRead);
                    response.EnsureSuccessStatusCode();

                    var finalUri = response.RequestMessage?.RequestUri ?? new Uri(value!, UriKind.Absolute);
                    if (!IsAllowedProjectImageUrl(finalUri.AbsoluteUri))
                        throw new SecurityException("Перенаправление иконки вышло за разрешённые домены Modrinth.");

                    var mediaType = response.Content.Headers.ContentType?.MediaType;
                    if (mediaType is not null && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        return false;

                    if (response.Content.Headers.ContentLength is long length &&
                        (length <= 0 || length > 5 * 1024 * 1024))
                        return false;

                    bytes = await ReadBoundedContentAsync(response.Content, 5 * 1024 * 1024);
                    if (bytes.Length == 0)
                        return false;
                }

                try
                {
                    using var memory = new MemoryStream(bytes, writable: false);
                    using var source = Image.FromStream(memory, useEmbeddedColorManagement: true, validateImageData: true);
                    var bitmap = new Bitmap(source);
                    if (picture.IsDisposed)
                    {
                        bitmap.Dispose();
                        return false;
                    }

                    picture.Image?.Dispose();
                    picture.Image = bitmap;

                    if (!File.Exists(cacheFile))
                    {
                        var temporary = cacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            await File.WriteAllBytesAsync(temporary, bytes);
                            File.Move(temporary, cacheFile, overwrite: true);
                        }
                        finally
                        {
                            if (File.Exists(temporary))
                                File.Delete(temporary);
                        }
                    }

                    return true;
                }
                catch (ArgumentException)
                {
                    return false;
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    return false;
                }
            }

            // Prefer the actual project's icon, not a title-based or shared image.
            if (await TryLoadUrlAsync(iconUrl))
                return;

            if (string.IsNullOrWhiteSpace(projectId))
                return;

            // If icon_url is missing or undecodable, try gallery images returned for this exact project id.
            var projectEndpoint = "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(projectId);
            using var projectResponse = await http.GetAsync(
                projectEndpoint,
                HttpCompletionOption.ResponseHeadersRead);
            projectResponse.EnsureSuccessStatusCode();
            if (projectResponse.Content.Headers.ContentLength is long detailLength &&
                (detailLength <= 0 || detailLength > 2 * 1024 * 1024))
                return;

            var projectBytes = await ReadBoundedContentAsync(projectResponse.Content, 2 * 1024 * 1024);
            var projectJson = JsonNode.Parse(projectBytes);
            var gallery = projectJson?["gallery"]?.AsArray();
            if (gallery is null)
                return;

            foreach (var item in gallery)
            {
                var galleryUrl = item?["url"]?.ToString();
                if (string.IsNullOrWhiteSpace(galleryUrl))
                    galleryUrl = item?.ToString();

                if (await TryLoadUrlAsync(galleryUrl))
                    return;
            }
        }
        catch (Exception ex)
        {
            WriteLog("Иконка проекта " + (projectId ?? "unknown") + " не загружена: " + ex.Message);
        }
        finally
        {
            gate.Release();
        }
    }

    async Task LoadPopularModsAsync()
    {
        try
        {
            status.Text = "Загрузка популярных модов Modrinth…";
            var facets = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { new[] { "project_type:mod" } }));
            var url = "https://api.modrinth.com/v2/search?facets=" + facets + "&index=downloads&limit=8";
            var root = JsonNode.Parse(await http.GetStringAsync(url));
            var hits = (root?["hits"]?.AsArray() ?? new JsonArray()).ToList();
            popularFeed.SuspendLayout();
            DisposeChildControls(popularFeed);
            using var gate = new SemaphoreSlim(3);
            var iconTasks = new List<Task>();
            foreach (var hit in hits)
            {
                var card = CreateProjectCard(hit!, out var picture, "mod");
                popularFeed.Controls.Add(card);
                iconTasks.Add(LoadProjectIconAsync(picture, hit?["icon_url"]?.ToString(), gate, hit?["project_id"]?.ToString()));
            }
            popularFeed.ResumeLayout();
            await Task.WhenAll(iconTasks);
            status.Text = hits.Count == 0 ? "Популярные проекты не найдены" : "Популярные моды загружены: " + hits.Count;
        }
        catch (Exception ex)
        {
            status.Text = "Лента Modrinth временно недоступна";
            WriteLog("Лента популярных модов: " + ex.Message);
            DisposeChildControls(popularFeed);
            var errorPanel = new Panel { Width = 720, Height = 120, BackColor = Color.FromArgb(27, 30, 41), Padding = new Padding(18) };
            errorPanel.Controls.Add(new Label { Text = "Лента Modrinth сейчас недоступна", AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold), Location = new Point(18, 16) });
            errorPanel.Controls.Add(new Label { Text = "Каталог не исчез — не удалось получить данные по сети. Нажми «Повторить».", AutoSize = true, ForeColor = Color.Silver, Location = new Point(18, 46) });
            var retry = new Button { Text = "↻  Повторить", Width = 120, Height = 32, Location = new Point(18, 74), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(83, 47, 174), ForeColor = Color.White };
            retry.FlatAppearance.BorderSize = 0;
            retry.Click += async (_, _) => await LoadPopularModsAsync();
            errorPanel.Controls.Add(retry);
            popularFeed.Controls.Add(errorPanel);
        }
    }

    async Task LoadModFeedAsync(bool reset)
    {
        if (modFeedLoading) return;
        if (reset)
        {
            modFeedOffset = 0;
            modFeedHasMore = true;
            DisposeChildControls(modCards);
        }
        if (!modFeedHasMore) return;

        modFeedLoading = true;
        try
        {
            status.Text = modFeedOffset == 0 ? "Загружаю моды Modrinth…" : "Загружаю ещё моды…";
            var loaderFacet = settings.ModLoader switch
            {
                "forge" => "categories:forge",
                "neoforge" => "categories:neoforge",
                "quilt" => "categories:quilt",
                _ => "categories:fabric"
            };
            var selectedVersion = version.SelectedItem?.ToString();
            var facetGroups = new List<string[]> { new[] { "project_type:mod" }, new[] { loaderFacet } };
            if (!string.IsNullOrWhiteSpace(selectedVersion))
                facetGroups.Add(new[] { "versions:" + selectedVersion });
            var facets = Uri.EscapeDataString(JsonSerializer.Serialize(facetGroups));
            var query = string.IsNullOrWhiteSpace(modFeedQuery) ? "" : "&query=" + Uri.EscapeDataString(modFeedQuery);
            var url = "https://api.modrinth.com/v2/search?limit=24&offset=" + modFeedOffset +
                      "&index=" + Uri.EscapeDataString(modFeedSort) + query + "&facets=" + facets;
            var root = JsonNode.Parse(await http.GetStringAsync(url));
            var hits = (root?["hits"]?.AsArray() ?? new JsonArray()).ToList();

            using var gate = new SemaphoreSlim(4);
            var iconTasks = new List<Task>();
            foreach (var hit in hits)
            {
                var card = CreateProjectCard(hit!, out var picture, "mod");
                modCards.Controls.Add(card);
                iconTasks.Add(LoadProjectIconAsync(picture, hit?["icon_url"]?.ToString(), gate, hit?["project_id"]?.ToString()));
            }

            modFeedHasMore = hits.Count > 0;
            modFeedOffset += hits.Count;
            await Task.WhenAll(iconTasks);
            status.Text = hits.Count == 0
                ? "Больше проектов не найдено"
                : $"Показано модов: {modFeedOffset}";
        }
        catch (Exception ex)
        {
            Fail("Не удалось загрузить каталог модов Modrinth", ex);
        }
        finally
        {
            modFeedLoading = false;
        }
    }

    string RequireCurseForgeApiKey()
    {
        return curseForgeApiKeyStore.ReadKey()
            ?? throw new InvalidOperationException(
                "CurseForge API key не настроен. Открой Настройки → CurseForge API и добавь свой одобренный ключ.");
    }

    async Task LoadCurseForgeModFeedAsync(bool reset)
    {
        if (curseForgeModFeedLoading) return;
        if (reset)
        {
            curseForgeModFeedOffset = 0;
            curseForgeModFeedHasMore = true;
            DisposeChildControls(modCards);
        }
        if (!curseForgeModFeedHasMore) return;

        curseForgeModFeedLoading = true;
        try
        {
            var apiKey = RequireCurseForgeApiKey();
            var selectedGameVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
            status.Text = curseForgeModFeedOffset == 0
                ? "Загружаю моды CurseForge…"
                : "Загружаю следующую страницу CurseForge…";

            var hits = await curseForgeApi.SearchAsync(
                apiKey,
                modFeedQuery,
                modpacks: false,
                selectedGameVersion,
                settings.ModLoader,
                curseForgeModFeedOffset,
                24,
                modFeedSort switch { "newest" => 11, "updated" => 3, _ => 2 });

            using var gate = new SemaphoreSlim(4);
            var iconTasks = new List<Task>();
            foreach (var node in hits)
            {
                if (node is not JsonObject project) continue;
                var card = CreateCurseForgeProjectCard(project, modpack: false, out var picture);
                modCards.Controls.Add(card);
                iconTasks.Add(LoadCurseForgeIconAsync(picture, project["logo"]?["url"]?.ToString(), project["screenshots"] as JsonArray, project["id"]?.ToString() ?? "unknown", gate));
            }

            curseForgeModFeedHasMore = hits.Count > 0;
            curseForgeModFeedOffset += hits.Count;
            await Task.WhenAll(iconTasks);
            status.Text = hits.Count == 0
                ? "Больше модов CurseForge не найдено"
                : "Показано модов CurseForge: " + curseForgeModFeedOffset;
        }
        catch (Exception ex)
        {
            Fail("Не удалось загрузить каталог модов CurseForge", ex);
        }
        finally
        {
            curseForgeModFeedLoading = false;
        }
    }

    static string ReadCurseForgeSha1(JsonObject file)
    {
        var hashes = file["hashes"] as JsonArray
            ?? throw new InvalidDataException("CurseForge не вернул хеши файла.");
        foreach (var item in hashes)
        {
            if (item?["algo"]?.ToString() != "1") continue;
            var value = item["value"]?.ToString();
            if (!string.IsNullOrWhiteSpace(value) && value.Length == 40 && value.All(Uri.IsHexDigit))
                return value;
        }
        throw new InvalidDataException("У файла CurseForge отсутствует SHA-1.");
    }

    async Task<JsonObject> SelectCurseForgeFileAsync(
        string apiKey,
        int modId,
        string gameVersion,
        string loader,
        string requiredExtension)
    {
        var files = await curseForgeApi.GetModFilesAsync(
            apiKey, modId, gameVersion, loader, pageSize: 50);
        var candidates = files
            .OfType<JsonObject>()
            .Where(file => file["isAvailable"]?.ToString() == "true")
            .Where(file => string.Equals(
                Path.GetExtension(file["fileName"]?.ToString() ?? ""),
                requiredExtension,
                StringComparison.OrdinalIgnoreCase))
            .Where(file => file["isServerPack"]?.ToString() != "true")
            .OrderBy(file => file["releaseType"]?.ToString() == "1" ? 0 : 1)
            .ThenByDescending(file =>
                DateTimeOffset.TryParse(
                    file["fileDate"]?.ToString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,
                    out var date) ? date : DateTimeOffset.MinValue)
            .ToList();

        if (candidates.Count == 0)
            throw new InvalidOperationException(
                "CurseForge не опубликовал доступный " + requiredExtension +
                " для Minecraft " + gameVersion + " и загрузчика " + loader + ".");

        var fileId = int.TryParse(candidates[0]["id"]?.ToString(), out var id) ? id : 0;
        if (fileId <= 0)
            throw new InvalidDataException("CurseForge вернул некорректный file ID.");

        var detail = await curseForgeApi.GetModFileAsync(apiKey, modId, fileId);
        if (detail["isAvailable"]?.ToString() != "true")
            throw new InvalidOperationException("Выбранный файл CurseForge больше недоступен.");
        return detail;
    }

    async Task DownloadCurseForgeModAsync(int modId, string title)
    {
        if (modId <= 0) return;

        string? stagingDirectory = null;
        var operationGateAcquired = false;

        try
        {
            SaveSettings();
            ResolveActiveInstance();
            if (settings.ModLoader == "vanilla")
                throw new InvalidOperationException("Для установки модов выбери Fabric, Forge, NeoForge или Quilt.");

            var apiKey = RequireCurseForgeApiKey();
            var game = version.SelectedItem?.ToString() ?? settings.LastVersion;
            var loader = settings.ModLoader;
            var modsDirectory = Path.Combine(settings.GameDirectory, "mods");
            Directory.CreateDirectory(modsDirectory);

            // Serialize CurseForge and Modrinth changes to the same mods directory.
            await ModrinthModFileOperationGate.Gate.WaitAsync();
            operationGateAcquired = true;

            var manifest = CurseForgeModManifestStore.Load(modsDirectory, game, loader);
            await CurseForgeModManifestStore.VerifyManagedFilesAsync(modsDirectory, manifest);
            var installedByModId = CurseForgeModManifestStore.GetInstalledByModId(manifest);

            var installPlan = new List<(int ModId, JsonObject File, string Title)>();
            var pending = new Queue<(int ModId, string Title)>();
            var visited = new HashSet<int>();
            pending.Enqueue((modId, title));

            while (pending.Count > 0)
            {
                if (installPlan.Count >= 32)
                    throw new InvalidDataException("В графе зависимостей CurseForge больше 32 файлов; установка остановлена для проверки.");

                var item = pending.Dequeue();
                if (!visited.Add(item.ModId)) continue;

                var selectedFile = await SelectCurseForgeFileAsync(
                    apiKey, item.ModId, game, loader, ".jar");
                installPlan.Add((item.ModId, selectedFile, item.Title));

                var dependencies = selectedFile["dependencies"] as JsonArray ?? new JsonArray();
                foreach (var dependency in dependencies)
                {
                    if (dependency?["relationType"]?.ToString() != "3")
                        continue;

                    var dependencyModId = int.TryParse(dependency["modId"]?.ToString(), out var depId)
                        ? depId : 0;
                    if (dependencyModId > 0 && !visited.Contains(dependencyModId))
                    {
                        var dependencyName = "Обязательная зависимость #" + dependencyModId;
                        pending.Enqueue((dependencyModId, dependencyName));
                    }
                }
            }

            var plannedDownloads = new List<(CurseForgeInstalledMod Record, Uri Url)>();
            var plannedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var alreadyInstalled = 0;

            foreach (var item in installPlan)
            {
                var fileName = item.File["fileName"]?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(fileName) ||
                    fileName.Length > 180 ||
                    fileName is "." or ".." ||
                    !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
                    fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    !fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("CurseForge вернул некорректное имя JAR.");

                var length = long.TryParse(item.File["fileLength"]?.ToString(), out var size) ? size : 0;
                var sha1 = ReadCurseForgeSha1(item.File);
                var fileId = int.TryParse(item.File["id"]?.ToString(), out var parsedFileId) ? parsedFileId : 0;
                if (length is <= 0 or > 250L * 1024 * 1024 || fileId <= 0)
                    throw new InvalidDataException("У файла CurseForge некорректный размер или ID.");

                var displayName = item.File["displayName"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(displayName))
                    displayName = item.Title;

                var versionLabel = item.File["displayName"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(versionLabel))
                    versionLabel = fileName;

                DateTimeOffset? fileDateUtc = DateTimeOffset.TryParse(
                    item.File["fileDate"]?.ToString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsedFileDate)
                    ? parsedFileDate
                    : null;

                var record = new CurseForgeInstalledMod(
                    item.ModId,
                    fileId,
                    displayName,
                    versionLabel,
                    fileName,
                    length,
                    sha1.ToUpperInvariant(),
                    fileDateUtc);

                if (installedByModId.TryGetValue(item.ModId, out var installed))
                {
                    if (installed.FileId != record.FileId)
                    {
                        throw new InvalidOperationException(
                            "Мод " + displayName + " уже управляется CurseForge, но API предлагает другой file ID. " +
                            "Автоматическая замена отключена до появления отдельной проверки обновления.");
                    }

                    if (!string.Equals(installed.FileName, record.FileName, StringComparison.OrdinalIgnoreCase)
                        || installed.Size != record.Size
                        || !string.Equals(installed.Sha1, record.Sha1, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            "Метаданные уже установленного CurseForge file ID изменились: " + fileName);
                    }

                    alreadyInstalled++;
                    WriteLog("CurseForge уже установлен и проверен: " + installed.FileName + " (mod #" + item.ModId + ").");
                    continue;
                }

                // An existing JAR without our provider manifest is user data or belongs to
                // another installer. Never infer ownership from a matching filename.
                var destination = Path.Combine(modsDirectory, fileName);
                if (CurseForgeModManifestStore.EntryExists(destination))
                {
                    throw new IOException(
                        "Файл " + fileName + " уже существует, но не зарегистрирован как управляемый CurseForge-мод. " +
                        "Nova Craft не будет считать его установленным или перезаписывать его.");
                }

                if (!plannedNames.Add(fileName))
                    throw new InvalidDataException(
                        "Два файла CurseForge в этом наборе имеют одинаковое имя: " + fileName);

                var downloadUri = await curseForgeApi.GetDownloadUrlAsync(apiKey, item.ModId, fileId);
                plannedDownloads.Add((record, downloadUri));
            }

            if (plannedDownloads.Count == 0)
            {
                status.Text = "Все выбранные файлы CurseForge уже установлены и сверены по SHA-1. Всего: " + alreadyInstalled + ".";
                return;
            }

            var summary = string.Join(
                Environment.NewLine,
                plannedDownloads.Select(item =>
                    "• " + item.Record.DisplayName + " — " + item.Record.FileName +
                    " (file #" + item.Record.FileId + ")"));

            var approval = MessageBox.Show(
                "Будут установлены файлы CurseForge:" + Environment.NewLine + summary +
                Environment.NewLine + Environment.NewLine +
                "Уже установлено и проверено: " + alreadyInstalled +
                Environment.NewLine +
                "Minecraft: " + game + "\nЗагрузчик: " + loader +
                "\nПроверка файлов: SHA-1 из официального API." +
                "\nФайлы сначала загрузятся во временную папку, затем будут перемещены и записаны в манифест CurseForge." +
                "\nНезарегистрированные JAR с совпадающими именами не перезаписываются." +
                "\nПапка: активный изолированный экземпляр." +
                "\n\nПродолжить?",
                "Установка мода CurseForge",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (approval != DialogResult.Yes) return;

            stagingDirectory = Path.Combine(
                settings.GameDirectory,
                ".novacraft-curseforge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDirectory);

            SetBusy(true, "Загружаю и проверяю файлы CurseForge…");
            var completed = 0;
            foreach (var item in plannedDownloads)
            {
                status.Text = $"Проверяю CurseForge: {completed + 1}/{plannedDownloads.Count} — {item.Record.FileName}";
                await CurseForgePackService.DownloadFileAsync(
                    curseForgeDownloadHttp,
                    apiKey,
                    item.Url,
                    stagingDirectory,
                    item.Record.FileName,
                    item.Record.Size,
                    item.Record.Sha1);
                completed++;
            }

            var committedRecords = new List<CurseForgeInstalledMod>();
            try
            {
                // Commit only verified staged files. A second collision check closes the
                // gap between planning and moving if another process touched mods/.
                foreach (var item in plannedDownloads)
                {
                    var stagedPath = Path.Combine(stagingDirectory, item.Record.FileName);
                    var destination = Path.Combine(modsDirectory, item.Record.FileName);
                    if (CurseForgeModManifestStore.EntryExists(destination))
                    {
                        throw new IOException(
                            "Файл появился в mods во время загрузки; существующие данные оставлены без изменений: " +
                            item.Record.FileName);
                    }

                    File.Move(stagedPath, destination, overwrite: false);
                    committedRecords.Add(item.Record);
                }

                CurseForgeModManifestStore.Upsert(manifest, committedRecords);
                CurseForgeModManifestStore.SaveAtomic(modsDirectory, manifest);
            }
            catch
            {
                foreach (var record in committedRecords.AsEnumerable().Reverse())
                {
                    try
                    {
                        var deleted = await CurseForgeModManifestStore.DeleteIfHashMatchesAsync(
                            modsDirectory,
                            record,
                            CancellationToken.None);
                        if (!deleted)
                        {
                            WriteLog(
                                "CurseForge rollback preserved a changed file: " + record.FileName);
                        }
                    }
                    catch (Exception rollbackError)
                    {
                        WriteLog(
                            "Не удалось безопасно откатить CurseForge JAR " +
                            record.FileName + ": " + rollbackError.Message);
                    }
                }

                throw;
            }

            foreach (var item in plannedDownloads)
                WriteLog(
                    "Установлен и записан в манифест CurseForge: " +
                    item.Record.DisplayName + " / " + item.Record.FileName +
                    " (mod #" + item.Record.ModId + ", file #" + item.Record.FileId + ").");

            status.Text =
                "Установлено и проверено файлов CurseForge: " + plannedDownloads.Count +
                "; уже было установлено: " + alreadyInstalled + ".";
        }
        catch (Exception ex)
        {
            Fail("Не удалось установить мод CurseForge", ex);
        }
        finally
        {
            if (operationGateAcquired)
                ModrinthModFileOperationGate.Gate.Release();

            SetBusy(false);
            if (!string.IsNullOrWhiteSpace(stagingDirectory) && Directory.Exists(stagingDirectory))
            {
                try { Directory.Delete(stagingDirectory, recursive: true); }
                catch (Exception cleanupError)
                {
                    WriteLog("Не удалось удалить временную папку CurseForge: " + cleanupError.Message);
                }
            }
        }
    }

    async Task SearchModsAsync(string query) => await SearchProjectsAsync(query, "mod", modCards);

    async Task SearchProjectsAsync(string query, string projectType, FlowLayoutPanel target)
    {
        if (string.IsNullOrWhiteSpace(query)) return;
        try
        {
            status.Text = "Поиск в каталоге Modrinth…";
            var facetGroups = new List<string[]> { new[] { "project_type:" + projectType } };
            if (projectType == "mod")
            {
                var loaderFacet = settings.ModLoader switch
                {
                    "forge" => "categories:forge",
                    "neoforge" => "categories:neoforge",
                    "quilt" => "categories:quilt",
                    _ => "categories:fabric"
                };
                facetGroups.Add(new[] { loaderFacet });
                var selectedVersion = version.SelectedItem?.ToString();
                if (!string.IsNullOrWhiteSpace(selectedVersion))
                    facetGroups.Add(new[] { "versions:" + selectedVersion });
            }
            var facets = Uri.EscapeDataString(JsonSerializer.Serialize(facetGroups));
            var url = "https://api.modrinth.com/v2/search?query=" + Uri.EscapeDataString(query) + "&facets=" + facets + "&index=relevance&limit=30";
            var root = JsonNode.Parse(await http.GetStringAsync(url));
            var hits = (root?["hits"]?.AsArray() ?? new JsonArray()).ToList();
            target.SuspendLayout();
            DisposeChildControls(target);
            using var gate = new SemaphoreSlim(3);
            var iconTasks = new List<Task>();
            foreach (var hit in hits)
            {
                var card = CreateProjectCard(hit!, out var picture, projectType);
                target.Controls.Add(card);
                iconTasks.Add(LoadProjectIconAsync(picture, hit?["icon_url"]?.ToString(), gate, hit?["project_id"]?.ToString()));
            }
            target.ResumeLayout();
            await Task.WhenAll(iconTasks);
            status.Text = "Найдено проектов: " + hits.Count;
        }
        catch (Exception ex) { Fail("Каталог Modrinth недоступен", ex); }
    }

    async Task<BuildProfile?> ChooseAndImportCurseForgePackAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Выбери CurseForge modpack",
            Filter = "CurseForge modpack (*.zip)|*.zip",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return null;
        return await ImportCurseForgePackFileAsync(dialog.FileName);
    }

    async Task<BuildProfile?> ImportCurseForgePackFileAsync(string archivePath)
    {
        var apiKey = RequireCurseForgeApiKey();
        var metadata = CurseForgePackService.Inspect(archivePath);
        var details = "Сборка: " + metadata.Name +
                      "\nMinecraft: " + metadata.MinecraftVersion +
                      "\nЗагрузчик: " + LoaderIds.ToDisplay(metadata.Loader) +
                      (string.IsNullOrWhiteSpace(metadata.LoaderVersion) ? "" : " " + metadata.LoaderVersion) +
                      "\nОбязательные файлы: " + metadata.RequiredFiles +
                      "\nНеобязательные файлы: " + metadata.OptionalFiles;

        var includeOptional = false;
        if (metadata.OptionalFiles > 0)
        {
            var choice = MessageBox.Show(
                details + "\n\nДобавить необязательные файлы?\nДа — добавить, Нет — пропустить, Отмена — отменить импорт.",
                "Проверка CurseForge ZIP",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Information);
            if (choice == DialogResult.Cancel)
                return null;
            includeOptional = choice == DialogResult.Yes;
        }
        else
        {
            var choice = MessageBox.Show(
                details + "\n\nСоздать отдельный экземпляр и импортировать сборку?",
                "Проверка CurseForge ZIP",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (choice != DialogResult.Yes)
                return null;
        }

        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft");
        var instanceStore = new InstanceStore(root);
        var instance = instanceStore.Create(
            metadata.Name,
            metadata.MinecraftVersion,
            metadata.Loader,
            metadata.LoaderVersion);

        try
        {
            SetBusy(true, "Импортирую сборку CurseForge…");
            var progress = new Progress<CurseForgePackProgress>(item =>
            {
                status.Text = item.Total > 0
                    ? item.Stage + " — " + item.Completed + "/" + item.Total
                    : item.Stage;
            });
            var result = await CurseForgePackService.ImportAsync(
                curseForgeApi,
                curseForgeDownloadHttp,
                apiKey,
                archivePath,
                instanceStore.GameDir(instance),
                includeOptional,
                progress);

            WriteLog(
                $"CurseForge-сборка импортирована: {metadata.Name}; файлов {result.InstalledFiles}; " +
                $"optional пропущено {result.SkippedOptionalFiles}; overrides {result.CopiedOverrideFiles}.");

            return new BuildProfile
            {
                Id = instance.Id,
                Name = metadata.Name,
                MinecraftVersion = metadata.MinecraftVersion,
                Loader = metadata.Loader,
                LoaderVersion = metadata.LoaderVersion,
                GameDirectory = instanceStore.GameDir(instance),
                MaximumRamMb = settings.MaximumRamMb,
                FpsBoost = false
            };
        }
        catch
        {
            instanceStore.Delete(instance.Id);
            throw;
        }
        finally
        {
            SetBusy(false);
        }
    }

    async Task DownloadAndImportCurseForgePackAsync(int modId, string title)
    {
        string? temporaryDirectory = null;
        string? archivePath = null;
        try
        {
            SaveSettings();
            ResolveActiveInstance();
            var apiKey = RequireCurseForgeApiKey();
            var game = version.SelectedItem?.ToString() ?? settings.LastVersion;
            var file = await SelectCurseForgeFileAsync(apiKey, modId, game, settings.ModLoader, ".zip");
            var fileName = file["fileName"]?.ToString() ?? "";
            var length = long.TryParse(file["fileLength"]?.ToString(), out var size) ? size : 0;
            var sha1 = ReadCurseForgeSha1(file);
            var fileId = int.Parse(file["id"]!.ToString());
            var downloadUri = await curseForgeApi.GetDownloadUrlAsync(apiKey, modId, fileId);

            var approval = MessageBox.Show(
                "Сборка: " + title +
                "\nФайл: " + fileName +
                "\nMinecraft: " + game +
                "\nЗагрузчик: " + settings.ModLoader +
                "\nИсточник: CurseForge API + edge.forgecdn.net" +
                "\nПроверка: SHA-1." +
                "\nБудет создана отдельная папка Minecraft." +
                "\n\nСкачать и импортировать сборку?",
                "Установка сборки CurseForge",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (approval != DialogResult.Yes) return;

            temporaryDirectory = Path.Combine(Path.GetTempPath(), "NovaCraft-CurseForge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporaryDirectory);
            archivePath = Path.Combine(temporaryDirectory, "modpack.zip");
            SetBusy(true, "Загружаю CurseForge modpack…");
            await CurseForgePackService.DownloadFileAsync(
                curseForgeDownloadHttp,
                apiKey,
                downloadUri,
                temporaryDirectory,
                "modpack.zip",
                length,
                sha1);

            var imported = await ImportCurseForgePackFileAsync(archivePath);
            if (imported is null) return;
            SaveImportedBuild(imported);
            RefreshBuildsTab();
            ShowCatalogBuilds();
            status.Text = "CurseForge-сборка импортирована: " + imported.Name;
        }
        catch (Exception ex)
        {
            Fail("Не удалось установить сборку CurseForge", ex);
        }
        finally
        {
            SetBusy(false);
            if (!string.IsNullOrWhiteSpace(temporaryDirectory) && Directory.Exists(temporaryDirectory))
            {
                try { Directory.Delete(temporaryDirectory, recursive: true); }
                catch (Exception ex) { WriteLog("Не удалось удалить временный CurseForge ZIP: " + ex.Message); }
            }
        }
    }

    async Task<BuildProfile?> ChooseAndImportMrpackAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Выбери сборку Modrinth",
            Filter = "Modrinth modpack (*.mrpack)|*.mrpack",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
            return null;

        return await ImportMrpackFileAsync(dialog.FileName);
    }

    async Task<BuildProfile?> ImportMrpackFileAsync(string archivePath)
    {
        var metadata = MrpackService.Inspect(archivePath);
        var details = "Сборка: " + metadata.Name +
                      "\nMinecraft: " + metadata.MinecraftVersion +
                      "\nЗагрузчик: " + LoaderIds.ToDisplay(metadata.Loader) +
                      (string.IsNullOrWhiteSpace(metadata.LoaderVersion) ? "" : " " + metadata.LoaderVersion) +
                      "\nОбязательных файлов: " + metadata.RequiredFiles +
                      "\nНеобязательных файлов: " + metadata.OptionalFiles +
                      "\nНеподдерживаемых файлов: " + metadata.UnsupportedFiles;

        bool includeOptional = false;
        if (metadata.OptionalFiles > 0)
        {
            var choice = MessageBox.Show(
                details + "\n\nДобавить необязательные клиентские файлы?\nДа — добавить, Нет — пропустить, Отмена — отменить импорт.",
                "Проверка .mrpack",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Information);
            if (choice == DialogResult.Cancel)
                return null;
            includeOptional = choice == DialogResult.Yes;
        }
        else
        {
            var approval = MessageBox.Show(
                details + "\n\nСоздать отдельный экземпляр и импортировать эту сборку?",
                "Проверка .mrpack",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (approval != DialogResult.Yes)
                return null;
        }

        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft");
        var instanceStore = new InstanceStore(root);
        var instance = instanceStore.Create(
            metadata.Name,
            metadata.MinecraftVersion,
            metadata.Loader,
            metadata.LoaderVersion);

        try
        {
            SetBusy(true, "Создаю отдельный экземпляр для " + metadata.Name + "…");
            var progress = new Progress<MrpackProgress>(item =>
            {
                status.Text = item.Total > 0
                    ? item.Stage + " — " + item.Completed + "/" + item.Total
                    : item.Stage;
            });

            var result = await MrpackService.ImportAsync(
                http,
                archivePath,
                instanceStore.GameDir(instance),
                includeOptional,
                progress);

            WriteLog(
                $"Импорт .mrpack завершён: {metadata.Name}; файлов установлено {result.InstalledFiles}; " +
                $"необязательных пропущено {result.SkippedOptionalFiles}; неподдерживаемых {result.SkippedUnsupportedFiles}.");

            return new BuildProfile
            {
                Id = instance.Id,
                Name = metadata.Name,
                MinecraftVersion = metadata.MinecraftVersion,
                Loader = metadata.Loader,
                LoaderVersion = metadata.LoaderVersion,
                GameDirectory = instanceStore.GameDir(instance),
                MaximumRamMb = settings.MaximumRamMb,
                FpsBoost = false
            };
        }
        catch
        {
            // This instance belongs to this failed import only; existing build folders are never touched.
            instanceStore.Delete(instance.Id);
            throw;
        }
        finally
        {
            SetBusy(false);
        }
    }

    void SaveImportedBuild(BuildProfile build)
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft");
        var store = new BuildProfileStore(Path.Combine(root, "builds.json"));
        var builds = store.Load().ToList();
        store.Add(builds, build);
        store.Save(builds);
    }

    void RefreshBuildsTab()
    {
        // The current shell exposes BuildsPage as a top-level navigation page,
        // not as a "Мои сборки" tab inside a HubTabs control. Rebuild that page
        // from the persisted BuildProfileStore after an import so the new item
        // appears immediately without restarting the launcher.
        const int buildsPageIndex = 1;
        if (navigationPages.Count <= buildsPageIndex ||
            navigationFactories.Count <= buildsPageIndex ||
            navigationInitialized.Count <= buildsPageIndex ||
            !navigationInitialized[buildsPageIndex])
            return;

        var oldPage = navigationPages[buildsPageIndex];
        if (oldPage.IsDisposed)
            return;

        var hostIndex = pageHost.TabPages.IndexOf(oldPage);
        if (hostIndex < 0)
            return;

        var selectedPage = pageHost.SelectedTab;
        TabPage? replacement = null;
        try
        {
            replacement = navigationFactories[buildsPageIndex]();
            replacement.Text = oldPage.Text;
            replacement.Dock = DockStyle.Fill;
            ApplyDarkTheme(replacement);
        }
        catch (Exception ex)
        {
            replacement?.Dispose();
            AppDiagnostics.Report(ex, "Navigation.RefreshBuilds");
            status.Text = "Не удалось обновить список сборок: " + ex.Message;
            return;
        }

        pageHost.SuspendLayout();
        try
        {
            pageHost.TabPages.RemoveAt(hostIndex);
            pageHost.TabPages.Insert(hostIndex, replacement);
            navigationPages[buildsPageIndex] = replacement;
            oldPage.Dispose();

            // Keep the user's current section selected when an import refreshes
            // the build list from another page.
            if (selectedPage is not null &&
                !selectedPage.IsDisposed &&
                pageHost.TabPages.IndexOf(selectedPage) >= 0)
            {
                pageHost.SelectedTab = selectedPage;
            }
            else
            {
                pageHost.SelectedTab = replacement;
            }
        }
        finally
        {
            pageHost.ResumeLayout(true);
        }
    }

    async Task ExportBuildMrpackAsync(BuildProfile build)
    {
        ArgumentNullException.ThrowIfNull(build);

        var loaderVersion = build.LoaderVersion;
        if (string.IsNullOrWhiteSpace(loaderVersion) && build.Loader != "vanilla")
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NovaCraft");
            loaderVersion = new InstanceStore(root).Load(build.Id)?.LoaderVersion;
        }

        if (build.Loader != "vanilla" && string.IsNullOrWhiteSpace(loaderVersion))
        {
            throw new InvalidOperationException(
                "Точная версия загрузчика этой сборки не записана. Сначала установи и запусти её из Nova Craft, чтобы сохранить точную версию.");
        }

        var safeName = string.Join("-", build.Name.Split(
            Path.GetInvalidFileNameChars(),
            StringSplitOptions.RemoveEmptyEntries));
        using var dialog = new SaveFileDialog
        {
            Title = "Экспорт сборки Modrinth",
            Filter = "Modrinth modpack (*.mrpack)|*.mrpack",
            FileName = (string.IsNullOrWhiteSpace(safeName) ? "NovaCraft-Pack" : safeName) + ".mrpack",
            AddExtension = true,
            DefaultExt = "mrpack",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            SetBusy(true, "Экспортирую сборку в .mrpack…");
            var progress = new Progress<MrpackProgress>(item =>
            {
                status.Text = item.Total > 0
                    ? item.Stage + " — " + item.Completed + "/" + item.Total
                    : item.Stage;
            });
            await MrpackService.ExportAsync(
                build.GameDirectory,
                dialog.FileName,
                build.Name,
                build.MinecraftVersion,
                build.Loader,
                loaderVersion ?? "",
                progress);
            status.Text = "Сборка экспортирована: " + Path.GetFileName(dialog.FileName);
            WriteLog("Экспорт .mrpack: " + dialog.FileName);
            MessageBox.Show(
                "Сборка экспортирована.\n\n" + dialog.FileName,
                "NovaCraft",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        finally
        {
            SetBusy(false);
        }
    }

    async Task DownloadAndImportModrinthPackAsync(string projectId, string title)
    {
        string? downloadPath = null;
        try
        {
            var game = version.SelectedItem?.ToString() ?? settings.LastVersion;
            if (string.IsNullOrWhiteSpace(game))
                throw new InvalidOperationException("Сначала выбери версию Minecraft.");

            status.Text = "Ищу совместимые версии модпака Modrinth…";
            var gameFilter = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { game }));
            var endpoint = "https://api.modrinth.com/v2/project/" +
                           Uri.EscapeDataString(projectId) +
                           "/version?game_versions=" + gameFilter;

            using var response = await http.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            var jsonBytes = await ReadBoundedContentAsync(response.Content, 8 * 1024 * 1024);
            var versionNodes = JsonNode.Parse(jsonBytes)?.AsArray()
                ?? throw new InvalidDataException("Modrinth вернул некорректный список версий модпака.");

            var compatible = versionNodes
                .Where(item => item?["game_versions"]?.AsArray().Any(entry =>
                    string.Equals(entry?.ToString(), game, StringComparison.OrdinalIgnoreCase)) == true)
                .Select(item => new
                {
                    Node = item!,
                    PackFiles = (item?["files"]?.AsArray() ?? new JsonArray())
                        .Where(file => file?["filename"]?.ToString().EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) == true)
                        .ToList()
                })
                .Where(item => item.PackFiles.Count > 0)
                .ToList();

            if (compatible.Count == 0)
                throw new InvalidOperationException(
                    "Для Minecraft " + game + " Modrinth не опубликовал совместимую .mrpack-версию этого проекта.");

            var chosen = compatible
                .OrderBy(item => string.Equals(item.Node["version_type"]?.ToString(), "release", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenByDescending(item =>
                    DateTimeOffset.TryParse(
                        item.Node["date_published"]?.ToString(),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal,
                        out var date)
                        ? date
                        : DateTimeOffset.MinValue)
                .First();

            var packFile = chosen.PackFiles.FirstOrDefault(file => file?["primary"]?.GetValue<bool>() == true)
                           ?? chosen.PackFiles[0];
            var sourceUrl = packFile?["url"]?.ToString()
                ?? throw new InvalidDataException("У .mrpack-файла отсутствует ссылка.");

            if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var sourceUri) ||
                sourceUri.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(sourceUri.UserInfo) ||
                !sourceUri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
                throw new SecurityException("Ссылка .mrpack не относится к официальному CDN Modrinth.");

            var expectedSha512 = packFile?["hashes"]?["sha512"]?.ToString();
            if (string.IsNullOrWhiteSpace(expectedSha512) ||
                expectedSha512.Length != 128 ||
                !expectedSha512.All(Uri.IsHexDigit))
                throw new InvalidDataException("У .mrpack-файла отсутствует корректный SHA-512.");

            var versionType = chosen.Node["version_type"]?.ToString() ?? "unknown";
            var versionNumber = chosen.Node["version_number"]?.ToString() ?? "unknown";
            var originalFilename = packFile?["filename"]?.ToString() ?? "pack.mrpack";
            var approval = MessageBox.Show(
                "Проект: " + title +
                "\nВерсия пакета: " + versionNumber +
                "\nТип публикации: " + versionType +
                "\nMinecraft: " + game +
                "\nФайл: " + originalFilename +
                "\nИсточник: официальный Modrinth CDN" +
                "\nПроверка: SHA-512.\n\nСкачать и импортировать как отдельную сборку?",
                "Установка Modrinth-сборки",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (approval != DialogResult.Yes)
                return;

            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NovaCraft");
            var downloadDirectory = Path.Combine(root, "cache", "mrpack-downloads");
            var uniqueFilename = projectId + "-" + Guid.NewGuid().ToString("N") + ".mrpack";

            SetBusy(true, "Загружаю модпак…");
            var downloadProgress = new Progress<double>(value =>
                status.Text = "Загрузка модпака: " + Math.Round(value * 100) + "%");

            downloadPath = await DownloadService.DownloadVerifiedAsync(
                http,
                sourceUri,
                expectedSha512,
                downloadDirectory,
                uniqueFilename,
                new[] { ".mrpack" },
                1024L * 1024 * 1024,
                downloadProgress,
                CancellationToken.None,
                _ => true);

            var imported = await ImportMrpackFileAsync(downloadPath);
            if (imported is null)
                return;

            SaveImportedBuild(imported);
            RefreshBuildsTab();
            ShowCatalogBuilds();
            status.Text = "Модпак импортирован в отдельную сборку: " + imported.Name;
        }
        catch (Exception ex)
        {
            Fail("Не удалось установить модпак Modrinth", ex);
        }
        finally
        {
            SetBusy(false);
            if (downloadPath is not null && File.Exists(downloadPath))
            {
                try { File.Delete(downloadPath); }
                catch (Exception ex) { WriteLog("Не удалось удалить временный .mrpack: " + ex.Message); }
            }
        }
    }

    async Task DownloadCatalogArchiveAsync(string projectId, string title, string projectType, string? worldDirectory = null)
    {
        try
        {
            SaveSettings();
            ResolveActiveInstance();
            var game = version.SelectedItem?.ToString()
                ?? throw new InvalidOperationException("Сначала выбери версию Minecraft на главной странице.");
            status.Text = "Получение версии проекта…";
            var gameFilter = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { game }));
            var endpoint = $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(projectId)}/version?game_versions={gameFilter}";
            var versions = JsonNode.Parse(await http.GetStringAsync(endpoint))?.AsArray();
            var file = versions?.FirstOrDefault()?[ "files" ]?.AsArray()?.FirstOrDefault()
                ?? throw new InvalidOperationException("Для выбранной версии Minecraft не найден совместимый архив.");
            var download = file["url"]?.ToString()
                ?? throw new InvalidOperationException("В метаданных проекта отсутствует ссылка на файл.");
            if (!Uri.TryCreate(download, UriKind.Absolute, out var uri) ||
                uri.Scheme != "https" || uri.Host != "cdn.modrinth.com")
                throw new SecurityException("Разрешена загрузка только с официального CDN cdn.modrinth.com.");
            var filename = Path.GetFileName(file["filename"]?.ToString() ?? "");
            if (string.IsNullOrWhiteSpace(filename) || !filename.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Modrinth не предоставил ZIP-архив нужного типа.");
            var expected = file["hashes"]?["sha512"]?.ToString();
            if (string.IsNullOrWhiteSpace(expected) || expected.Length != 128 || !expected.All(Uri.IsHexDigit))
                throw new InvalidDataException("У архива отсутствует корректный SHA-512. Загрузка отменена.");
            string folderName;
            string targetDir;
            if (projectType == "resourcepack")
            {
                folderName = "resourcepacks";
                targetDir = Path.Combine(settings.GameDirectory, folderName);
            }
            else if (projectType == "shader")
            {
                folderName = "shaderpacks";
                targetDir = Path.Combine(settings.GameDirectory, folderName);
            }
            else if (projectType == "datapack")
            {
                if (string.IsNullOrWhiteSpace(worldDirectory) || !File.Exists(Path.Combine(worldDirectory, "level.dat")))
                    throw new InvalidOperationException("Сначала выбери папку мира Minecraft с файлом level.dat.");
                folderName = "datapacks";
                targetDir = Path.Combine(worldDirectory, folderName);
            }
            else throw new InvalidOperationException("Этот тип проекта нельзя установить напрямую.");
            Directory.CreateDirectory(targetDir);
            var destination = Path.Combine(targetDir, filename);
            if (File.Exists(destination))
                throw new IOException("Такой файл уже установлен: " + filename);
            var approval = MessageBox.Show(
                "Проект: " + title + "\nФайл: " + filename + "\nMinecraft: " + game +
                "\nКаталог: " + folderName + "\nИсточник: Modrinth CDN\nПроверка: SHA-512.\n\nПродолжить загрузку?",
                "Подтверждение установки", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (approval != DialogResult.Yes) return;
            await DownloadService.DownloadVerifiedAsync(
                http, uri, expected, targetDir, filename, new[] { ".zip" },
                250L * 1024 * 1024, null, CancellationToken.None, _ => true);
            WriteLog("Установлен архив Modrinth: " + destination);
            status.Text = "Архив установлен: " + filename;
        }
        catch (Exception ex) { Fail("Не удалось установить проект Modrinth", ex); }
    }

    async Task DownloadSelectedModAsync()
    {
        if (string.IsNullOrWhiteSpace(selectedModProject)) return;

        try
        {
            SaveSettings();
            ResolveActiveInstance();

            if (settings.ModLoader == "vanilla")
                throw new InvalidOperationException("Для установки модов выбери Fabric, Quilt или Forge.");

            var game = version.SelectedItem?.ToString()
                ?? throw new InvalidOperationException("Сначала выбери версию Minecraft.");
            var projectId = selectedModProject;
            var projectTitle = selectedModTitle ?? projectId;
            var loaderName = settings.ModLoader;

            SetBusy(true, "Подбираю совместимую версию и зависимости Modrinth…");
            var result = await ModrinthModInstallWorkflow.InstallAsync(
                this,
                http,
                projectId,
                projectTitle,
                game,
                loaderName,
                Path.Combine(settings.GameDirectory, "mods"),
                message => status.Text = message,
                WriteLog);

            WriteLog(
                $"Установка Modrinth завершена: новых файлов {result.InstalledFiles}, " +
                $"уже установлено {result.AlreadyInstalledFiles}.");
            if (!string.IsNullOrWhiteSpace(result.CleanupWarning))
                WriteLog("Предупреждение очистки: " + result.CleanupWarning);

            status.Text = result.InstalledFiles == 0
                ? "Все выбранные моды уже установлены."
                : $"Установлено файлов: {result.InstalledFiles}.";
        }
        catch (OperationCanceledException)
        {
            WriteLog("Установка мода отменена пользователем.");
            status.Text = "Установка отменена.";
        }
        catch (Exception ex)
        {
            Fail("Не удалось установить мод и зависимости", ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    void SaveSettings()
    {
        if (string.IsNullOrWhiteSpace(gameDir.Text))
            throw new InvalidOperationException("Выбери папку Minecraft в настройках.");

        settings.OfflineProfiles ??= new List<OfflineProfile>();
        var activeProfile = settings.OfflineProfiles.FirstOrDefault(x => x.Id == settings.ActiveProfileId);
        if (activeProfile == null)
            throw new InvalidOperationException("Активный профиль не найден.");

        var nicknameValidation = NickValidator.Validate(activeProfile.Username);
        if (!nicknameValidation.ok)
            throw new InvalidOperationException(nicknameValidation.error);

        var selectedVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
        if (string.IsNullOrWhiteSpace(selectedVersion))
            throw new InvalidOperationException("Сначала выбери версию Minecraft.");

        var selectedLoader = gameLoader.SelectedItem?.ToString() switch
        {
            "Forge" => "forge",
            "NeoForge" => "neoforge",
            "Quilt" => "quilt",
            "Vanilla" => "vanilla",
            _ => "fabric"
        };
        var requestedGameDirectory = Path.GetFullPath(gameDir.Text.Trim());

        settings.Username = activeProfile.Username;
        settings.MaximumRamMb = (int)ram.Value;
        settings.FpsBoost = boost.Checked;
        settings.GameDirectory = requestedGameDirectory;
        settings.LastVersion = selectedVersion;
        settings.ModLoader = selectedLoader;
        settings.ScreenWidth = (int)(widthInput?.Value ?? settings.ScreenWidth);
        settings.ScreenHeight = (int)(heightInput?.Value ?? settings.ScreenHeight);
        settings.FullScreen = fullScreenInput?.Checked ?? settings.FullScreen;
        settings.CloseAfterLaunch = closeAfterLaunchInput?.Checked ?? settings.CloseAfterLaunch;
        settings.AutoRepair = autoRepairInput?.Checked ?? settings.AutoRepair;
        settings.ExtraJvmArguments = jvmArgsInput?.Text.Trim() ?? settings.ExtraJvmArguments;
        settings.JavaPathOverride = javaPathOverrideInput?.Text.Trim() ?? settings.JavaPathOverride;

        if (!string.IsNullOrWhiteSpace(settings.ActiveBuildId))
        {
            var currentBuildStore = new BuildProfileStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NovaCraft", "builds.json"));
            var builds = currentBuildStore.Load().ToList();
            var currentBuild = builds.FirstOrDefault(x =>
                string.Equals(x.Id, settings.ActiveBuildId, StringComparison.OrdinalIgnoreCase));

            if (currentBuild is not null)
            {
                var sameDirectory = !string.IsNullOrWhiteSpace(currentBuild.GameDirectory) &&
                    string.Equals(
                        Path.GetFullPath(currentBuild.GameDirectory),
                        requestedGameDirectory,
                        StringComparison.OrdinalIgnoreCase);
                var sameGamePairing =
                    string.Equals(currentBuild.MinecraftVersion, selectedVersion, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(LoaderIds.Normalize(currentBuild.Loader), selectedLoader, StringComparison.Ordinal);

                if (sameDirectory && sameGamePairing)
                {
                    BuildProfileLaunch.Capture(settings, currentBuild);
                    currentBuildStore.Save(builds);
                }
                else
                {
                    // A manual folder/version/loader change detaches the old build without
                    // rewriting its identity or runtime settings.
                    settings.ActiveBuildId = "";
                }
            }
            else
            {
                settings.ActiveBuildId = "";
            }
        }

        Directory.CreateDirectory(settings.GameDirectory);
        launcher = null;
        SettingsService.Save(settings);
        status.Text = "Настройки сохранены";
    }

    InstanceInfo ResolveActiveInstance()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft");
        var instanceStore = new InstanceStore(root);
        var selectedVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
        var selectedLoader = LoaderIds.Normalize(settings.ModLoader);

        if (string.IsNullOrWhiteSpace(selectedVersion))
            throw new InvalidOperationException("Сначала выбери версию Minecraft.");

        var buildStore = new BuildProfileStore(Path.Combine(root, "builds.json"));
        var builds = buildStore.Load().ToList();
        var activeBuild = string.IsNullOrWhiteSpace(settings.ActiveBuildId)
            ? null
            : builds.FirstOrDefault(x => string.Equals(
                x.Id, settings.ActiveBuildId, StringComparison.OrdinalIgnoreCase));

        if (activeBuild is not null &&
            string.Equals(activeBuild.MinecraftVersion, selectedVersion, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(LoaderIds.Normalize(activeBuild.Loader), selectedLoader, StringComparison.Ordinal))
        {
            var instance = instanceStore.Load(activeBuild.Id);
            if (instance is null)
            {
                instance = new InstanceInfo
                {
                    Id = activeBuild.Id,
                    Name = activeBuild.Name,
                    MinecraftVersion = activeBuild.MinecraftVersion,
                    Loader = LoaderIds.Normalize(activeBuild.Loader),
                    UsesSharedStorage = true
                };
                instanceStore.Save(instance);
            }
            else if (!InstanceStore.Matches(instance, activeBuild.MinecraftVersion, activeBuild.Loader))
            {
                throw new InvalidDataException("Профиль сборки и его экземпляр Minecraft не совпадают.");
            }

            var instanceDirectory = instanceStore.GameDir(instance);
            if (!string.Equals(activeBuild.GameDirectory, instanceDirectory, StringComparison.OrdinalIgnoreCase))
            {
                activeBuild.GameDirectory = instanceDirectory;
                buildStore.Save(builds);
            }

            settings.ActiveInstanceId = instance.Id;
            settings.GameDirectory = instanceDirectory;
            gameDir.Text = instanceDirectory;
            SettingsService.Save(settings);
            return instance;
        }

        // A manual version/loader change detaches the previous build and chooses
        // a matching instance, preventing different mod loaders from sharing mods/config/saves.
        settings.ActiveBuildId = "";

        // Adopt a pre-instance non-empty folder without moving or deleting user data.
        InstanceInfo? legacy = null;
        var requestedDirectory = Path.GetFullPath(settings.GameDirectory);
        var defaultDirectory = Path.GetFullPath(Path.Combine(root, "minecraft"));
        var isDefaultEmptyDirectory =
            string.Equals(requestedDirectory, defaultDirectory, StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(requestedDirectory) &&
            !Directory.EnumerateFileSystemEntries(requestedDirectory).Any();

        // Preserve the shared-storage default for a fresh installation, but honour
        // a user-selected external folder even when it is currently empty.
        if (!isDefaultEmptyDirectory)
            legacy = instanceStore.MigrateLegacy(
                requestedDirectory, selectedVersion, selectedLoader);
        var resolved = legacy ?? instanceStore.Resolve(
            settings.ActiveInstanceId, selectedVersion, selectedLoader);
        instanceStore.EnsureSaved(resolved);

        var resolvedDirectory = instanceStore.GameDir(resolved);
        if (!string.Equals(settings.GameDirectory, resolvedDirectory, StringComparison.OrdinalIgnoreCase))
            launcher = null;

        settings.ActiveInstanceId = resolved.Id;
        settings.GameDirectory = resolvedDirectory;
        gameDir.Text = resolvedDirectory;
        SettingsService.Save(settings);
        return resolved;
    }

    

    

    void SetBusy(bool busy, string? message = null)
    {
        play.Enabled = !busy;
        install.Enabled = !busy;

        if (homeQuickPlay is { IsDisposed: false })
            homeQuickPlay.Enabled = !busy;

        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        if (message != null)
            status.Text = message;
    }
    bool IsKnownLaunchError(Exception ex)
    {
        var message = ex.ToString();
        if (message.Contains("jvm.cfg", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Java executable", StringComparison.OrdinalIgnoreCase))
            return false;
        return message.Contains("Could not create Java Virtual Machine", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Cannot find version", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("checksum", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("NoClassDefFoundError", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Could not find or load main class", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Invalid maximum heap size", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Could not reserve enough space for object heap", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("UnsupportedClassVersionError", StringComparison.OrdinalIgnoreCase);
    }

    async Task RunAutoRepairAsync(Label result)
    {
        try
        {
            SetBusy(true, "Проверяю настройки и файлы…");
            var notes = new List<string>();
            Directory.CreateDirectory(settings.GameDirectory);
            var testFile = Path.Combine(settings.GameDirectory, ".novacraft-write-test");
            await File.WriteAllTextAsync(testFile, "ok");
            File.Delete(testFile);
            notes.Add("Папка игры доступна для записи.");

            notes.Add((await CheckJavaAsync()).Replace("\n", " "));

            var memory = HardwareDiagnosticsService.GetPhysicalMemoryStatus();
            var safeLimit = memory.Available
                ? HardwareDiagnosticsService.CalculateSuggestedHeapMb(memory.TotalBytes, memory.AvailableBytes)
                : 0;
            if (safeLimit > 0 && settings.MaximumRamMb > safeLimit)
            {
                settings.MaximumRamMb = safeLimit;
                ram.Value = Math.Clamp(safeLimit, (int)ram.Minimum, (int)ram.Maximum);
                notes.Add($"Лимит памяти уменьшен до {safeLimit} МБ с резервом для Windows и лаунчера.");
            }
            else if (safeLimit > 0)
                notes.Add($"Лимит памяти допустим; расчётный предел сейчас {safeLimit} МБ.");
            else
                notes.Add("Не удалось безопасно рассчитать лимит ОЗУ: оставлено текущее значение, проверь свободную память вручную.");

            var selected = version.SelectedItem?.ToString() ?? settings.LastVersion;
            if (!string.IsNullOrWhiteSpace(selected))
            {
                await InstallSelectedLoaderAsync(selected);
                notes.Add("Официальные файлы выбранной версии проверены и недостающие компоненты восстановлены.");
            }
            settings.LastVersion = selected;
            SettingsService.Save(settings);
            result.Text = "Проверка завершена.\n\n" + string.Join("\n", notes);
            status.Text = "Проверка и восстановление завершены";
            WriteLog("Автопроверка: " + string.Join(" | ", notes));
        }
        catch (Exception ex)
        {
            WriteLog("Автоисправление: " + ex);
            result.Text = "Не все проблемы удалось исправить автоматически.\n" + FriendlyError(ex) + "\n\nПодробности доступны в техническом отчёте.";
            status.Text = "Нужна дополнительная проверка";
        }
        finally { SetBusy(false); }
    }

    string FriendlyError(Exception ex)
    {
        var message = ex.ToString();
        if (message.Contains("jvm.cfg", StringComparison.OrdinalIgnoreCase))
            return "Повреждена конфигурация Java. Повтори установку выбранной версии Minecraft; если ошибка останется, приложи технический отчёт.";
        if (message.Contains("Could not create Java Virtual Machine", StringComparison.OrdinalIgnoreCase))
            return "Java не смогла выделить память. Уменьши лимит ОЗУ и закрой другие программы перед запуском.";
        if (message.Contains("Cannot find version", StringComparison.OrdinalIgnoreCase))
            return "Файлы выбранной версии не найдены или повреждены. Запусти проверку и восстановление.";
        if (message.Contains("timed out", StringComparison.OrdinalIgnoreCase) || message.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase))
            return "Не удалось связаться с сервером загрузки. Проверь интернет-соединение и повтори попытку.";
        if (message.Contains("Access to the path", StringComparison.OrdinalIgnoreCase) || message.Contains("UnauthorizedAccess", StringComparison.OrdinalIgnoreCase))
            return "Нет доступа к папке игры. Выбери другую папку, в которую разрешена запись.";
        return "Произошла ошибка. Технические подробности сохранены во внутреннем отчёте.";
    }

    void WriteLog(string text) => log.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text + Environment.NewLine);

    void Fail(string message, Exception ex)
    {
        WriteLog(message + ": " + ex);
        status.Text = message;
        MessageBox.Show(FriendlyError(ex), "Nova Craft — проблема", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

}

static class AppDiagnostics
{
    static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NovaCraft",
        "logs");

    public static void Report(Exception ex, string source)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var file = Path.Combine(DirectoryPath, "startup-errors.log");
            File.AppendAllText(
                file,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}\n{ex}\n\n");
        }
        catch
        {
            // Ошибка журналирования не должна мешать закрытию приложения.
        }
    }
}
