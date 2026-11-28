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
                "NovaCraft не смог запуститься. Подробный отчёт сохранён в папке NovaCraft в LocalAppData.\n\n" + ex.Message,
                "NovaCraft — ошибка запуска",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}

internal sealed class OfflineProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = "NovaPlayer";
    public string Uuid { get; set; } = Guid.NewGuid().ToString();
    public string SkinPath { get; set; } = "";
    public bool Slim { get; set; }

    // Retains the old value when a migration is required, even when the canonical UUID is selected.
    public string LegacyUuid { get; set; } = "";
    public bool LegacyUuidDecisionMade { get; set; }
}

internal sealed class LauncherSettings
{
    public int SchemaVersion { get; set; } = 2;
    public string GameDirectory { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCraft", "minecraft");
    public string Username { get; set; } = "NovaPlayer";
    public string ActiveProfileId { get; set; } = "";
    public string ActiveBuildId { get; set; } = "";
    public string ActiveInstanceId { get; set; } = "";
    public List<OfflineProfile> OfflineProfiles { get; set; } = new();
    public int MaximumRamMb { get; set; } = 2048;
    public bool FpsBoost { get; set; }
    public string LastVersion { get; set; } = "1.21.1";
    public string ModLoader { get; set; } = "fabric";
    public int ScreenWidth { get; set; } = 1280;
    public int ScreenHeight { get; set; } = 720;
    public bool FullScreen { get; set; }
    public bool CloseAfterLaunch { get; set; }
    public bool AutoRepair { get; set; } = true;
    public string ExtraJvmArguments { get; set; } = "";
    public List<string> SavedBuilds { get; set; } = new();
    public List<string> FavoriteServers { get; set; } = new();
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

internal sealed class MainForm : Form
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
    readonly Button play = new();
    readonly Button install = new();
    readonly FlowLayoutPanel popularFeed = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8), BackColor = Color.FromArgb(18, 19, 23) };
    readonly FlowLayoutPanel modCards = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8), BackColor = Color.FromArgb(18, 19, 23) };
    readonly ComboBox modLoader = new();
    string? selectedModProject;
    string? selectedModTitle;
    string? selectedDatapackWorldDirectory;
    string modFeedQuery = "";
    string modFeedSort = "downloads";
    int modFeedOffset;
    bool modFeedLoading;
    readonly List<MinecraftVersionEntry> availableVersions = new();
    Action? updateVersionCatalogUi;
    ComboBox? homeQuickVersion;
    bool versionsLoading;
    Button? profileHeaderButton;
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

    readonly MinecraftVersionCatalogCache versionCatalogCache = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCraft", "cache", "minecraft-version-catalog.json"));

    public MainForm()
    {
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

        Text = "NovaCraft 1.14";

        // Shared controls must be initialized before the home page can launch Minecraft.
        // SaveSettings() reads them even when the Settings page has never been opened.
        gameDir.Text = settings.GameDirectory;
        ram.Minimum = 1024;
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

        BuildUi();
        RestoreCachedVersionCatalog();

        // Лаунчер должен открываться даже при недоступном интернете.
        // Сеть используется уже после отображения главного окна.
        if (version.Items.Count == 0 && !string.IsNullOrWhiteSpace(settings.LastVersion))
        {
            version.Items.Add(settings.LastVersion);
            version.SelectedIndex = 0;
        }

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
        var card = new Panel
        {
            Width = width,
            Height = height,
            BackColor = backColor,
            Margin = new Padding(7),
            Padding = new Padding(18)
        };
        RoundCorners(card, 16);

        var accent = new Panel
        {
            Location = new Point(18, 14),
            Size = new Size(4, 22),
            BackColor = Color.FromArgb(112, 74, 242)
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

    void ShowCatalogBuilds()
    {
        ShowNavigationPage(1);
        var innerTabs = navigationPages[1].Controls.Find("HubTabs", true)
            .OfType<TabControl>()
            .FirstOrDefault();
        if (innerTabs is not null && innerTabs.TabPages.Count > 1)
            innerTabs.SelectedIndex = 1;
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
            Font = new Font("Segoe UI Semibold", 9.5f),
            Padding = new Point(14, 5),
            BackColor = Color.FromArgb(13, 15, 25)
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
            ("Мои сборки", BuildsPage),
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

    TabPage JavaPage()
    {
        var page = new TabPage("Java")
        {
            BackColor = Color.FromArgb(13, 15, 25),
            Padding = new Padding(24),
            AutoScroll = true
        };

        page.Controls.Add(new Label
        {
            Text = "JAVA RUNTIME",
            AutoSize = true,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 25, FontStyle.Bold),
            Location = new Point(24, 20)
        });
        page.Controls.Add(new Label
        {
            Text = "NovaCraft проверяет Java, подходящую выбранной версии Minecraft, и использует runtime CmlLib.",
            AutoSize = false,
            Size = new Size(800, 42),
            ForeColor = Color.FromArgb(160, 170, 195),
            Location = new Point(27, 64)
        });

        var selected = new Label
        {
            Text = "Выбранная версия: " + (version.SelectedItem?.ToString() ?? settings.LastVersion),
            AutoSize = true,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
            Location = new Point(28, 126)
        };
        page.Controls.Add(selected);
        version.SelectedIndexChanged += (_, _) =>
        {
            if (!selected.IsDisposed)
                selected.Text = "Выбранная версия: " + (version.SelectedItem?.ToString() ?? settings.LastVersion);
        };

        var javaPath = new TextBox
        {
            ReadOnly = true,
            Width = 780,
            Height = 36,
            Location = new Point(28, 166),
            BackColor = Color.FromArgb(31, 35, 44),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        page.Controls.Add(javaPath);

        var details = new Label
        {
            Text = "Нажми «Проверить runtime». Если нужной Java ещё нет, используй подготовку выбранной версии.",
            AutoSize = false,
            Size = new Size(820, 72),
            ForeColor = Color.FromArgb(176, 188, 207),
            Location = new Point(28, 218)
        };
        page.Controls.Add(details);

        var actions = new FlowLayoutPanel
        {
            Location = new Point(24, 306),
            Width = 820,
            Height = 58,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = Color.Transparent
        };

        var inspect = ModernButton("Проверить runtime", 190, 42);
        var prepare = ModernButton("Подготовить Minecraft + Java", 250, 42);
        var open = ModernButton("Открыть папку", 150, 42);
        open.Enabled = false;

        async Task InspectJavaAsync(bool prepareVersion)
        {
            try
            {
                var selectedVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
                if (string.IsNullOrWhiteSpace(selectedVersion))
                    throw new InvalidOperationException("Сначала выбери версию Minecraft.");

                SaveSettings();
                SetBusy(true, prepareVersion
                    ? "Устанавливаю выбранную версию и её Java runtime…"
                    : "Проверяю Java runtime для выбранной версии…");

                var launchVersion = selectedVersion;
                if (prepareVersion)
                    launchVersion = await InstallSelectedLoaderAsync(selectedVersion);
                else
                    ResolveActiveInstance();

                var activeLauncher = GetLauncher();
                var metadata = await activeLauncher.GetVersionAsync(launchVersion);
                var resolvedJava = activeLauncher.GetJavaPath(metadata);

                if (string.IsNullOrWhiteSpace(resolvedJava) || !File.Exists(resolvedJava))
                    resolvedJava = activeLauncher.GetDefaultJavaPath();

                if (string.IsNullOrWhiteSpace(resolvedJava) || !File.Exists(resolvedJava))
                    throw new FileNotFoundException(
                        "CmlLib не обнаружил установленный Java runtime для выбранной версии. Подготовь версию Minecraft.");

                javaPath.Text = Path.GetFullPath(resolvedJava);
                open.Enabled = true;

                var fileVersion = FileVersionInfo.GetVersionInfo(resolvedJava);
                var versionText = string.IsNullOrWhiteSpace(fileVersion.ProductVersion)
                    ? fileVersion.FileVersion ?? "версия не указана"
                    : fileVersion.ProductVersion;

                details.Text = "Runtime найден. Версия Java: " + versionText +
                    Environment.NewLine + "Путь получен через CmlLib для версии " + launchVersion + ".";
                status.Text = "Java runtime проверен";
            }
            catch (Exception ex)
            {
                Fail("Не удалось проверить Java runtime", ex);
                details.Text = "Java runtime не подтверждён. Подробности записаны в журнал." +
                    Environment.NewLine + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
        }

        inspect.Click += async (_, _) => await InspectJavaAsync(false);
        prepare.Click += async (_, _) => await InspectJavaAsync(true);
        open.Click += (_, _) =>
        {
            var directory = Path.GetDirectoryName(javaPath.Text);
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return;
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = directory,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Fail("Не удалось открыть папку Java", ex);
            }
        };

        actions.Controls.AddRange(new Control[] { inspect, prepare, open });
        page.Controls.Add(actions);
        return page;
    }

    TabPage SystemHubPage() =>
        CreateTabbedHub(
            "Настройки",
            ("Общие настройки", SettingsPage));

    TabPage DiagnosticsHubPage() =>
        CreateTabbedHub(
            "Диагностика",
            ("Проверка", DiagnosticsPage),
            ("Java runtime", JavaPage),
            ("Журнал", LogPage),
            ("Производительность", PerformancePage),
            ("Серверы", ServersPage),
            ("Музыка", MusicPage),
            ("Новости", NewsPage));

    TabPage LogPage()
    {
        var page = new TabPage("Журнал")
        {
            BackColor = Color.FromArgb(13, 16, 25),
            Padding = new Padding(14)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var copy = ModernButton("Скопировать журнал", 176, 36);
        copy.Anchor = AnchorStyles.Left;
        copy.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(log.Text))
            {
                Clipboard.SetText(log.Text);
                status.Text = "Журнал скопирован";
            }
        };

        var view = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            DetectUrls = true,
            WordWrap = false,
            BackColor = Color.FromArgb(17, 22, 34),
            ForeColor = Color.FromArgb(204, 214, 231),
            BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 9),
            Text = log.Text
        };

        log.TextChanged += (_, _) =>
        {
            if (view.IsDisposed)
                return;

            view.Text = log.Text;
            view.SelectionStart = view.TextLength;
            view.ScrollToCaret();
        };

        layout.Controls.Add(copy, 0, 0);
        layout.Controls.Add(view, 0, 1);
        page.Controls.Add(layout);
        return page;
    }

    void BuildUi()
    {
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 72,
            BackColor = Color.FromArgb(17, 19, 30),
            Padding = new Padding(22, 8, 20, 8)
        };

        var brand = new Label
        {
            Text = "◆  NOVACRAFT",
            AutoSize = true,
            Location = new Point(22, 12),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 19, FontStyle.Bold)
        };
        var tagline = new Label
        {
            Text = "Minecraft Java Launcher  ·  без рекламы и фоновых служб",
            AutoSize = true,
            Location = new Point(230, 25),
            ForeColor = Color.FromArgb(151, 162, 185),
            Font = new Font("Segoe UI", 9.5f)
        };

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
        header.Controls.Add(tagline);

        var sidebar = new Panel
        {
            Dock = DockStyle.Left,
            Width = 220,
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
                Width = 190,
                Height = 48,
                Margin = new Padding(2, 3, 2, 5),
                TextAlign = ContentAlignment.MiddleLeft,
                Image = CreateNavIcon(item.Glyph),
                ImageAlign = ContentAlignment.MiddleLeft,
                TextImageRelation = TextImageRelation.ImageBeforeText,
                Padding = new Padding(13, 0, 8, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(15, 17, 27),
                ForeColor = Color.FromArgb(190, 198, 215),
                Font = new Font("Segoe UI Semibold", 9.5f),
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
            Text = "NOVACRAFT 1.14\n5 основных разделов",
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
                    Text = "Этот раздел временно недоступен.\n\nNovaCraft продолжит работать. Ошибка записана в LocalAppData\\NovaCraft\\logs\\startup-errors.log.",
                    AutoSize = false,
                    Size = new Size(820, 120),
                    ForeColor = Color.OrangeRed,
                    Font = new Font("Segoe UI", 10),
                    Location = new Point(24, 24)
                });
            }

            loaded.Dock = DockStyle.Fill;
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
            navigationButtons[i].BackColor = i == index ? Color.FromArgb(101, 61, 235) : Color.FromArgb(22, 24, 35);
            navigationButtons[i].ForeColor = i == index ? Color.White : Color.FromArgb(190, 198, 215);
        }
    }

    static void ApplyDarkTheme(Control root)
    {
        foreach (Control c in root.Controls)
        {
            if (c is TextBox textBox)
            {
                textBox.BackColor = Color.FromArgb(31, 35, 44);
                textBox.ForeColor = Color.White;
                textBox.BorderStyle = BorderStyle.FixedSingle;
            }
            else if (c is ComboBox combo)
            {
                combo.BackColor = Color.FromArgb(31, 35, 44);
                combo.ForeColor = Color.White;
                combo.FlatStyle = FlatStyle.Flat;
            }
            else if (c is NumericUpDown numeric)
            {
                numeric.BackColor = Color.FromArgb(31, 35, 44);
                numeric.ForeColor = Color.White;
            }
            else if (c is Button button)
            {
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = Color.FromArgb(75, 87, 108);
                if (button.BackColor == SystemColors.Control)
                    button.BackColor = Color.FromArgb(38, 44, 56);
                button.ForeColor = Color.White;
                button.Cursor = Cursors.Hand;
            }
            else if (c is ListView list)
            {
                list.BackColor = Color.FromArgb(27, 31, 39);
                list.ForeColor = Color.White;
            }
            else if (c is ListBox box)
            {
                box.BackColor = Color.FromArgb(27, 31, 39);
                box.ForeColor = Color.White;
            }
            if (c.HasChildren) ApplyDarkTheme(c);
        }
    }

    TabPage HomePage()
    {
        var page = new TabPage("Главная")
        {
            BackColor = Color.FromArgb(13, 16, 25),
            Padding = new Padding(14),
            AutoScroll = true
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.FromArgb(13, 16, 25),
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 270));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var hero = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(31, 48, 62),
            Margin = new Padding(0, 0, 0, 14),
            Padding = new Padding(20)
        };
        var artwork = new PictureBox
        {
            Dock = DockStyle.Fill,
            Image = LoadHeroArt(),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.FromArgb(31, 48, 62)
        };
        hero.Controls.Add(artwork);

        var shade = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(105, 7, 14, 24),
            Padding = new Padding(24)
        };
        hero.Controls.Add(shade);

        var heroLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        heroLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        heroLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 26));
        heroLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 26));

        heroLayout.Controls.Add(new Label
        {
            Text = "ТВОЙ МИР. ТВОЯ ВЕРСИЯ.",
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 24, FontStyle.Bold),
            TextAlign = ContentAlignment.BottomLeft,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        }, 0, 0);
        heroLayout.Controls.Add(new Label
        {
            Text = "Версии Minecraft, моды и игровые профили — в одном лаунчере.",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(221, 229, 238),
            Font = new Font("Segoe UI", 10.5f),
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        }, 0, 1);

        var heroActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 4, 0, 0),
            Margin = Padding.Empty
        };
        var openVersions = ModernButton("Выбрать версию", 156, 38);
        openVersions.Click += (_, _) => ShowNavigationPage(1);
        var openCatalog = ModernButton("Каталог Modrinth", 166, 38);
        openCatalog.BackColor = Color.FromArgb(43, 65, 83);
        openCatalog.Click += (_, _) => ShowNavigationPage(1);
        heroActions.Controls.Add(openVersions);
        heroActions.Controls.Add(openCatalog);
        heroLayout.Controls.Add(heroActions, 0, 2);
        shade.Controls.Add(heroLayout);

        var dashboard = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        dashboard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        dashboard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        dashboard.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        dashboard.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        var quickContent = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = new Padding(0, 3, 0, 0)
        };
        quickContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        quickContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        quickContent.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        quickContent.RowStyles.Add(new RowStyle(SizeType.Percent, 45));

        var quickVersion = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Color.FromArgb(31, 38, 55),
            ForeColor = Color.White,
            Margin = new Padding(0, 3, 8, 8),
            Font = new Font("Segoe UI", 9.5f)
        };
        homeQuickVersion = quickVersion;
        if (availableVersions.Count > 0)
        {
            foreach (var entry in availableVersions)
                quickVersion.Items.Add(entry.Id);
        }
        else
        {
            quickVersion.Items.Add(settings.LastVersion);
        }
        quickVersion.SelectedItem = quickVersion.Items.Contains(settings.LastVersion)
            ? settings.LastVersion
            : quickVersion.Items.Count > 0 ? quickVersion.Items[0] : null;

        var quickLoader = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Color.FromArgb(31, 38, 55),
            ForeColor = Color.White,
            Margin = new Padding(0, 3, 0, 8),
            Font = new Font("Segoe UI", 9.5f)
        };
        quickLoader.Items.AddRange(new object[] { "Fabric", "Forge", "Quilt", "Vanilla" });
        quickLoader.SelectedItem = gameLoader.SelectedItem?.ToString() ?? "Fabric";
        homeQuickLoader = quickLoader;

        var quickStatus = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Версия для следующего запуска",
            ForeColor = Color.FromArgb(153, 169, 192),
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI", 8.5f),
            Margin = new Padding(0, 0, 8, 0)
        };
        var quickPlay = ModernButton("▶  Запустить", 142, 36);
        homeQuickPlay = quickPlay;
        quickPlay.Dock = DockStyle.Right;
        quickPlay.Margin = new Padding(0, 0, 0, 2);
        quickPlay.Click += async (_, _) =>
        {
            if (quickVersion.SelectedItem is string selectedVersion)
            {
                if (!version.Items.Contains(selectedVersion))
                    version.Items.Add(selectedVersion);
                version.SelectedItem = selectedVersion;
                settings.LastVersion = selectedVersion;
            }

            if (quickLoader.SelectedItem is string loader)
            {
                gameLoader.SelectedItem = loader;
                settings.ModLoader = loader switch
                {
                    "Forge" => "forge",
                    "Quilt" => "quilt",
                    "Vanilla" => "vanilla",
                    _ => "fabric"
                };
            }

            await LaunchAsync();
        };
        quickContent.Controls.Add(quickVersion, 0, 0);
        quickContent.Controls.Add(quickLoader, 1, 0);
        quickContent.Controls.Add(quickStatus, 0, 1);
        quickContent.Controls.Add(quickPlay, 1, 1);
        dashboard.Controls.Add(CreateHomeCard("БЫСТРЫЙ ЗАПУСК", quickContent), 0, 0);

        var savedBuildCount = settings.SavedBuilds.Count;
        try
        {
            var profileStore = new BuildProfileStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NovaCraft", "builds.json"));
            savedBuildCount += profileStore.Load().Count;
        }
        catch (Exception ex)
        {
            WriteLog("Не удалось прочитать каталог сборок: " + ex.Message);
        }

        var buildsContent = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = new Padding(0, 3, 0, 0)
        };
        buildsContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        buildsContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        buildsContent.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = savedBuildCount == 0
                ? "Сохранённых сборок пока нет. Создай профиль с нужной версией и загрузчиком."
                : $"Сохранено профилей: {savedBuildCount:N0}. Они доступны в каталоге.",
            ForeColor = Color.FromArgb(192, 203, 220),
            Font = new Font("Segoe UI", 9.5f),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        }, 0, 0);
        var buildsButton = ModernButton("Открыть сборки", 160, 34);
        buildsButton.Anchor = AnchorStyles.Left;
        buildsButton.Click += (_, _) => ShowCatalogBuilds();
        buildsContent.Controls.Add(buildsButton, 0, 1);
        dashboard.Controls.Add(CreateHomeCard("ИГРОВЫЕ ПРОФИЛИ", buildsContent), 1, 0);

        var catalogContent = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = new Padding(0, 3, 0, 0)
        };
        catalogContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        catalogContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        catalogContent.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "Моды, ресурспаки, шейдеры, датапаки и сборки Modrinth с иконками и проверенными загрузками.",
            ForeColor = Color.FromArgb(192, 203, 220),
            Font = new Font("Segoe UI", 9.5f),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        }, 0, 0);
        var catalogButton = ModernButton("Перейти в каталог", 174, 34);
        catalogButton.Anchor = AnchorStyles.Left;
        catalogButton.Click += (_, _) => ShowNavigationPage(1);
        catalogContent.Controls.Add(catalogButton, 0, 1);
        dashboard.Controls.Add(CreateHomeCard("КАТАЛОГ КОНТЕНТА", catalogContent), 0, 1);

        var diagnosticsContent = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = new Padding(0, 3, 0, 0)
        };
        diagnosticsContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        diagnosticsContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        diagnosticsContent.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "Проверка Java, папки игры, выделенной памяти и восстановление игровых файлов.",
            ForeColor = Color.FromArgb(192, 203, 220),
            Font = new Font("Segoe UI", 9.5f),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        }, 0, 0);
        var diagnosticsButton = ModernButton("Открыть диагностику", 194, 34);
        diagnosticsButton.Anchor = AnchorStyles.Left;
        diagnosticsButton.Click += (_, _) => ShowNavigationPage(4);
        diagnosticsContent.Controls.Add(diagnosticsButton, 0, 1);
        dashboard.Controls.Add(CreateHomeCard("ДИАГНОСТИКА", diagnosticsContent), 1, 1);

        root.Controls.Add(hero, 0, 0);
        root.Controls.Add(dashboard, 0, 1);
        page.Controls.Add(root);
        return page;
    }

    Panel CreateHomeCard(string heading, Control content)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(23, 29, 44),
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
            ForeColor = Color.FromArgb(146, 162, 190),
            Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        }, 0, 0);
        content.Dock = DockStyle.Fill;
        layout.Controls.Add(content, 0, 1);
        card.Controls.Add(layout);
        return card;
    }

    TabPage VersionsPage()
    {
        var page = new TabPage("Версии")
        {
            BackColor = Color.FromArgb(13, 15, 25),
            Padding = new Padding(0)
        };

        var visibleVersions = new List<MinecraftVersionEntry>();

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Color.FromArgb(13, 15, 25),
            Padding = new Padding(24, 18, 24, 14)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));

        var heading = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        heading.Controls.Add(new Label
        {
            Text = "Версии Minecraft",
            AutoSize = true,
            Location = new Point(0, 0),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 23, FontStyle.Bold)
        });
        heading.Controls.Add(new Label
        {
            Text = "Полный официальный список Mojang: релизы, снапшоты и исторические версии.",
            AutoSize = true,
            Location = new Point(3, 39),
            ForeColor = Color.FromArgb(151, 161, 183),
            Font = new Font("Segoe UI", 9.5f)
        });

        var filterRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(0, 7, 0, 4),
            BackColor = Color.Transparent
        };
        var search = new TextBox
        {
            PlaceholderText = "Поиск по ID версии…",
            Width = 330,
            Height = 34,
            Margin = new Padding(0, 0, 10, 0),
            Font = new Font("Segoe UI", 9.5f)
        };
        var typeFilter = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 190,
            Height = 34,
            Margin = new Padding(0, 0, 10, 0),
            Font = new Font("Segoe UI", 9.5f)
        };
        typeFilter.Items.AddRange(new object[]
        {
            "Все типы",
            "Релизы",
            "Снапшоты",
            "Старые бета",
            "Старые альфа"
        });
        typeFilter.SelectedIndex = 0;

        var refresh = ModernButton("↻  Обновить", 132, 36);
        refresh.Margin = new Padding(0);
        refresh.Click += async (_, _) => await RefreshVersionsAsync();
        filterRow.Controls.AddRange(new Control[] { search, typeFilter, refresh });

        var list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            BorderStyle = BorderStyle.None,
            BackColor = Color.FromArgb(18, 21, 34),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.5f),
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            UseCompatibleStateImageBehavior = false,
            VirtualMode = true,
            VirtualListSize = 0
        };
        list.Columns.Add("Версия", 250);
        list.Columns.Add("Тип", 150);
        list.Columns.Add("Дата публикации", 210);

        list.RetrieveVirtualItem += (_, e) =>
        {
            if (e.ItemIndex < 0 || e.ItemIndex >= visibleVersions.Count)
            {
                e.Item = new ListViewItem("");
                return;
            }

            var entry = visibleVersions[e.ItemIndex];
            var date = DateTimeOffset.TryParse(
                entry.ReleaseTime,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var releaseDate)
                ? releaseDate.ToLocalTime().ToString("dd.MM.yyyy")
                : "—";

            var row = new ListViewItem(entry.Id);
            row.SubItems.Add(entry.TypeLabel);
            row.SubItems.Add(date);
            e.Item = row;
        };

        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent
        };
        var countLabel = new Label
        {
            Text = "Загружаю каталог…",
            AutoSize = true,
            Location = new Point(0, 17),
            ForeColor = Color.FromArgb(151, 161, 183),
            Font = new Font("Segoe UI", 9)
        };
        var selectedLabel = new Label
        {
            Text = "Версия не выбрана",
            AutoSize = true,
            Location = new Point(220, 17),
            ForeColor = Color.FromArgb(188, 198, 215),
            Font = new Font("Segoe UI Semibold", 9)
        };
        var selectButton = ModernButton("Использовать версию", 190, 38);
        selectButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        selectButton.Location = new Point(Math.Max(250, layout.ClientSize.Width - 210), 6);
        selectButton.Enabled = false;
        footer.Resize += (_, _) =>
            selectButton.Location = new Point(Math.Max(250, footer.ClientSize.Width - selectButton.Width), 6);

        void ApplySelectedVersion()
        {
            if (list.SelectedIndices.Count == 0)
                return;

            var selectedIndex = list.SelectedIndices[0];
            if (selectedIndex < 0 || selectedIndex >= visibleVersions.Count)
                return;

            var selected = visibleVersions[selectedIndex];

            if ((selected.Type == "old_alpha" || selected.Type == "old_beta") &&
                settings.ModLoader != "vanilla")
            {
                var switchToVanilla = MessageBox.Show(
                    "Это историческая Alpha/Beta-версия. Fabric, Forge и Quilt для неё не подходят. " +
                    "Переключить загрузчик на Vanilla?",
                    "Историческая версия Minecraft",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);

                if (switchToVanilla != DialogResult.Yes)
                    return;

                settings.ModLoader = "vanilla";
                gameLoader.SelectedItem = "Vanilla";
                if (homeQuickLoader is { IsDisposed: false })
                    homeQuickLoader.SelectedItem = "Vanilla";
            }

            if (!version.Items.Contains(selected.Id))
                version.Items.Add(selected.Id);

            version.SelectedItem = selected.Id;
            if (homeQuickVersion is { IsDisposed: false })
            {
                if (!homeQuickVersion.Items.Contains(selected.Id))
                    homeQuickVersion.Items.Add(selected.Id);
                homeQuickVersion.SelectedItem = selected.Id;
            }

            settings.LastVersion = selected.Id;
            SettingsService.Save(settings);
            selectedLabel.Text = "Выбрано: " + selected.Id;
            status.Text = "Выбрана версия Minecraft " + selected.Id;
        }

        void RenderVersions()
        {
            var query = search.Text.Trim();
            var type = typeFilter.SelectedIndex switch
            {
                1 => "release",
                2 => "snapshot",
                3 => "old_beta",
                4 => "old_alpha",
                _ => string.Empty
            };

            var filtered = availableVersions.Where(entry =>
                (string.IsNullOrEmpty(type) ||
                 string.Equals(entry.Type, type, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(query) ||
                 entry.Id.Contains(query, StringComparison.OrdinalIgnoreCase)));

            list.BeginUpdate();
            visibleVersions.Clear();
            visibleVersions.AddRange(filtered);
            list.VirtualListSize = visibleVersions.Count;
            list.EndUpdate();

            if (visibleVersions.Count > 0)
                list.RedrawItems(0, visibleVersions.Count - 1, false);

            countLabel.Text = availableVersions.Count == 0
                ? "Каталог пока не загружен"
                : $"Показано {visibleVersions.Count:N0} из {availableVersions.Count:N0} версий";

            if (list.SelectedIndices.Count == 0)
            {
                selectedLabel.Text = string.IsNullOrWhiteSpace(settings.LastVersion)
                    ? "Выбери версию"
                    : "Текущая: " + settings.LastVersion;
            }

            selectButton.Enabled = list.SelectedIndices.Count > 0;
        }

        list.SelectedIndexChanged += (_, _) =>
        {
            selectButton.Enabled = list.SelectedIndices.Count > 0;
            if (list.SelectedIndices.Count > 0)
            {
                var index = list.SelectedIndices[0];
                if (index >= 0 && index < visibleVersions.Count)
                    selectedLabel.Text = "Выбрано: " + visibleVersions[index].Id;
            }
        };
        list.DoubleClick += (_, _) => ApplySelectedVersion();
        search.TextChanged += (_, _) => RenderVersions();
        typeFilter.SelectedIndexChanged += (_, _) => RenderVersions();
        selectButton.Click += (_, _) => ApplySelectedVersion();

        footer.Controls.AddRange(new Control[] { countLabel, selectedLabel, selectButton });
        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(filterRow, 0, 1);
        layout.Controls.Add(list, 0, 2);
        layout.Controls.Add(footer, 0, 3);
        page.Controls.Add(layout);

        updateVersionCatalogUi = RenderVersions;
        RenderVersions();
        return page;
    }

    TabPage ModsPage()
    {
        var p = new TabPage("Моды") { BackColor = Color.FromArgb(12, 14, 23), Padding = new Padding(20) };

        var top = new Panel { Dock = DockStyle.Top, Height = 126, BackColor = Color.FromArgb(12,14,23) };
        top.Controls.Add(new Label
        {
            Text = "Моды",
            AutoSize = true,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 25, FontStyle.Bold),
            Location = new Point(4, 2)
        });
        top.Controls.Add(new Label
        {
            Text = "Тысячи проектов из Modrinth — с настоящими иконками, авторами, рейтингом и загрузкой",
            AutoSize = true,
            ForeColor = Color.FromArgb(153, 163, 184),
            Location = new Point(7, 43),
            Font = new Font("Segoe UI", 9.5f)
        });

        var search = new TextBox
        {
            PlaceholderText = "⌕  Найти мод…",
            Location = new Point(4, 78),
            Width = 420,
            Height = 38,
            BackColor = Color.FromArgb(27, 30, 47),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        var searchButton = ModernButton("Найти", 92, 38);
        searchButton.Location = new Point(432, 78);

        modLoader.DropDownStyle = ComboBoxStyle.DropDownList;
        modLoader.Items.Clear();
        modLoader.Items.AddRange(new object[] { "Fabric", "Forge", "NeoForge", "Quilt" });
        modLoader.SelectedItem = settings.ModLoader switch { "forge" => "Forge", "neoforge" => "NeoForge", "quilt" => "Quilt", _ => "Fabric" };
        modLoader.SetBounds(534, 78, 130, 38);

        var sort = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Color.FromArgb(27,30,47),
            ForeColor = Color.White,
            Location = new Point(676,78),
            Width = 160,
            Height = 38
        };
        sort.Items.AddRange(new object[] { "Популярные", "Новые", "Обновлённые" });
        sort.SelectedIndex = 0;

        var source = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Color.FromArgb(27,30,47),
            ForeColor = Color.White,
            Location = new Point(844,78),
            Width = 142,
            Height = 38
        };
        source.Items.AddRange(new object[] { "Modrinth", "CurseForge" });
        source.SelectedIndex = 0;

        top.Controls.AddRange(new Control[] { search, searchButton, modLoader, sort, source });

        modCards.Dock = DockStyle.Fill;
        modCards.Padding = new Padding(4, 8, 10, 40);
        modCards.BackColor = Color.FromArgb(12,14,23);
        modCards.WrapContents = true;

        async Task Reload()
        {
            modFeedQuery = search.Text.Trim();
            modFeedSort = sort.SelectedIndex switch { 1 => "newest", 2 => "updated", _ => "downloads" };
            modFeedOffset = 0;
            curseForgeModFeedOffset = 0;
            if (source.SelectedIndex == 1)
                await LoadCurseForgeModFeedAsync(true);
            else
                await LoadModFeedAsync(true);
        }

        searchButton.Click += async (_, _) => await Reload();
        search.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await Reload(); } };
        sort.SelectedIndexChanged += async (_, _) => await Reload();
        source.SelectedIndexChanged += async (_, _) => await Reload();
        modLoader.SelectedIndexChanged += async (_, _) =>
        {
            settings.ModLoader = modLoader.SelectedItem?.ToString() switch { "Forge" => "forge", "NeoForge" => "neoforge", "Quilt" => "quilt", _ => "fabric" };
            if (gameLoader.Items.Contains(modLoader.SelectedItem)) gameLoader.SelectedItem = modLoader.SelectedItem;
            SettingsService.Save(settings);
            await Reload();
        };

        p.Controls.Add(modCards);
        p.Controls.Add(top);
        p.Enter += async (_, _) =>
        {
            if (modCards.Controls.Count == 0)
            {
                modFeedQuery = "";
                modFeedSort = "downloads";
                modFeedOffset = 0;
                curseForgeModFeedOffset = 0;
                if (source.SelectedIndex == 1)
                    await LoadCurseForgeModFeedAsync(true);
                else
                    await LoadModFeedAsync(true);
            }
        };
        modCards.Scroll += async (_, e) =>
        {
            if (e.ScrollOrientation != ScrollOrientation.VerticalScroll) return;
            var nearBottom = modCards.VerticalScroll.Value >= Math.Max(0, modCards.VerticalScroll.Maximum - modCards.ClientSize.Height - 180);
            if (!nearBottom) return;
            if (source.SelectedIndex == 1)
                await LoadCurseForgeModFeedAsync(false);
            else
                await LoadModFeedAsync(false);
        };
        return p;
    }

    TabPage CatalogPage(string title, string projectType)
    {
        var p = new TabPage(title) { BackColor = Color.FromArgb(12,14,23), Padding = new Padding(20) };
        var toolbar = new Panel { Dock = DockStyle.Top, Height = 112, BackColor = Color.FromArgb(12,14,23) };

        var heading = new Label
        {
            Text = title.Replace(" Modrinth", ""),
            AutoSize = true,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 24, FontStyle.Bold),
            Location = new Point(4, 2)
        };
        var description = new Label
        {
            Text = "Живая лента Modrinth · иконки, авторы, описания и новые страницы подгружаются автоматически",
            AutoSize = true,
            ForeColor = Color.FromArgb(145,155,178),
            Location = new Point(7, 40)
        };
        var search = new TextBox
        {
            PlaceholderText = "⌕  Найти проект…",
            Location = new Point(4, 72),
            Width = 420,
            Height = 36
        };
        var find = ModernButton("Найти", 92, 36);
        find.Location = new Point(432,72);

        var sort = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(534,72),
            Width = 160,
            Height = 36,
            BackColor = Color.FromArgb(27,30,47),
            ForeColor = Color.White
        };
        sort.Items.AddRange(new object[] { "Популярные", "Новые", "Обновлённые" });
        sort.SelectedIndex = 0;

        ComboBox? source = null;
        if (projectType == "modpack")
        {
            source = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(708, 72),
                Width = 150,
                Height = 36,
                BackColor = Color.FromArgb(27, 30, 47),
                ForeColor = Color.White
            };
            source.Items.AddRange(new object[] { "Modrinth", "CurseForge" });
            source.SelectedIndex = 0;
            description.Text = "Сборки Modrinth и CurseForge · установка в отдельную папку экземпляра";
        }

        var worldButton = (Button?)null;
        var worldCaption = (Label?)null;
        if (projectType == "datapack")
        {
            worldButton = new Button { Text = "Папка мира…", Location = new Point(708,72), Width = 125, Height = 36, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(38,43,63), ForeColor = Color.White };
            worldButton.FlatAppearance.BorderSize = 0;
            worldCaption = new Label { Text = "Мир не выбран", AutoSize = true, ForeColor = Color.FromArgb(145,155,178), Location = new Point(842,82) };
            worldButton.Click += (_, _) =>
            {
                using var dialog = new FolderBrowserDialog { Description = "Выбери папку мира Minecraft, в которой находится level.dat", SelectedPath = selectedDatapackWorldDirectory ?? settings.GameDirectory };
                if (dialog.ShowDialog() != DialogResult.OK) return;
                if (!File.Exists(Path.Combine(dialog.SelectedPath, "level.dat")))
                {
                    MessageBox.Show("В выбранной папке нет level.dat.", "Не папка мира", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                selectedDatapackWorldDirectory = dialog.SelectedPath;
                worldCaption!.Text = "Мир: " + Path.GetFileName(dialog.SelectedPath);
            };
        }

        toolbar.Controls.AddRange(new Control[] { heading, description, search, find, sort });
        if (source is not null) toolbar.Controls.Add(source);
        if (worldButton != null) toolbar.Controls.Add(worldButton);
        if (worldCaption != null) toolbar.Controls.Add(worldCaption);

        var results = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(4, 8, 10, 60),
            BackColor = Color.FromArgb(12,14,23)
        };

        var offset = 0;
        var loading = false;
        var query = "";

        async Task LoadPage(bool reset)
        {
            if (loading) return;
            loading = true;
            try
            {
                if (reset)
                {
                    offset = 0;
                    DisposeChildControls(results);
                }

                status.Text = offset == 0 ? "Загружаю каталог Modrinth…" : "Загружаю следующую страницу…";
                var facets = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { new[] { "project_type:" + projectType } }));
                var index = sort.SelectedIndex switch { 1 => "newest", 2 => "updated", _ => "downloads" };
                var q = string.IsNullOrWhiteSpace(query) ? "" : "&query=" + Uri.EscapeDataString(query);
                var url = "https://api.modrinth.com/v2/search?limit=24&offset=" + offset + "&index=" + index + q + "&facets=" + facets;
                var root = JsonNode.Parse(await http.GetStringAsync(url));
                var hits = (root?["hits"]?.AsArray() ?? new JsonArray()).ToList();

                using var gate = new SemaphoreSlim(4);
                var iconTasks = new List<Task>();
                foreach (var hit in hits)
                {
                    var card = CreateProjectCard(hit!, out var picture, projectType);
                    results.Controls.Add(card);
                    iconTasks.Add(LoadProjectIconAsync(picture, hit?["icon_url"]?.ToString(), gate, hit?["project_id"]?.ToString()));
                }

                offset += hits.Count;
                await Task.WhenAll(iconTasks);
                status.Text = hits.Count == 0 ? "Больше проектов не найдено" : "Загружено проектов: " + offset;
            }
            catch (Exception ex)
            {
                Fail("Каталог Modrinth недоступен", ex);
            }
            finally { loading = false; }
        }

        async Task LoadCurseForgePage(bool reset)
        {
            if (loading) return;
            loading = true;
            try
            {
                if (reset)
                {
                    offset = 0;
                    DisposeChildControls(results);
                }

                var apiKey = RequireCurseForgeApiKey();
                var selectedGameVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
                status.Text = offset == 0 ? "Ищу сборки CurseForge…" : "Загружаю следующую страницу CurseForge…";
                var hits = await curseForgeApi.SearchAsync(
                    apiKey,
                    query,
                    modpacks: true,
                    selectedGameVersion,
                    settings.ModLoader,
                    offset,
                    24,
                    sort.SelectedIndex switch { 1 => 11, 2 => 3, _ => 2 });

                using var gate = new SemaphoreSlim(4);
                var iconTasks = new List<Task>();
                foreach (var hit in hits)
                {
                    if (hit is not JsonObject project) continue;
                    var card = CreateCurseForgeProjectCard(project, modpack: true, out var picture);
                    results.Controls.Add(card);
                    iconTasks.Add(LoadCurseForgeIconAsync(picture, project["logo"]?["url"]?.ToString(), project["screenshots"] as JsonArray, project["id"]?.ToString() ?? "unknown", gate));
                }

                offset += hits.Count;
                await Task.WhenAll(iconTasks);
                status.Text = hits.Count == 0 ? "Больше сборок CurseForge не найдено" : "Загружено сборок CurseForge: " + offset;
            }
            catch (Exception ex)
            {
                Fail("Каталог сборок CurseForge недоступен", ex);
            }
            finally { loading = false; }
        }

        async Task Reload()
        {
            query = search.Text.Trim();
            if (source?.SelectedIndex == 1)
                await LoadCurseForgePage(true);
            else
                await LoadPage(true);
        }

        if (source is not null)
            source.SelectedIndexChanged += async (_, _) => await Reload();

        find.Click += async (_, _) => await Reload();
        search.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await Reload();
        };
        sort.SelectedIndexChanged += async (_, _) => await Reload();

        results.Scroll += async (_, e) =>
        {
            if (e.ScrollOrientation != ScrollOrientation.VerticalScroll) return;
            var nearBottom = results.VerticalScroll.Value >= Math.Max(0, results.VerticalScroll.Maximum - results.ClientSize.Height - 220);
            if (!nearBottom) return;
            if (source?.SelectedIndex == 1)
                await LoadCurseForgePage(false);
            else
                await LoadPage(false);
        };
        p.Enter += async (_, _) =>
        {
            if (results.Controls.Count == 0)
            {
                if (source?.SelectedIndex == 1)
                    await LoadCurseForgePage(true);
                else
                    await LoadPage(true);
            }
        };

        p.Controls.Add(results);
        p.Controls.Add(toolbar);
        return p;
    }

    TabPage BuildsPage() =>
        BuildsPageFactory.Create(
            settings,
            version,
            gameLoader,
            ram,
            boost,
            gameDir,
            homeQuickVersion,
            homeQuickLoader,
            SaveSettings,
            message => status.Text = message,
            LaunchAsync,
            ChooseAndImportMrpackAsync,
            ChooseAndImportCurseForgePackAsync,
            ExportBuildMrpackAsync);

    TabPage NewsPage()
    {
        var p = new TabPage("Новости") { BackColor = Color.FromArgb(18, 19, 23), Padding = new Padding(26) };
        p.Controls.Add(new Label { Text = "Новости и обновления", Font = new Font("Segoe UI Semibold", 20, FontStyle.Bold), AutoSize = true, ForeColor = Color.White, Location = new Point(24, 24) });
        p.Controls.Add(new Label { Text = "Здесь будут новости NovaCraft и обновления каталога. В этой версии новости не подменяются выдуманными публикациями.", AutoSize = false, Size = new Size(700, 64), ForeColor = Color.Silver, Location = new Point(26, 76) });
        return p;
    }

    TabPage MusicPage()
    {
        var p = new TabPage("Музыка") { BackColor = Color.FromArgb(18, 19, 23), Padding = new Padding(26) };
        p.Controls.Add(new Label { Text = "СВОЯ МУЗЫКА В MINECRAFT", Font = new Font("Segoe UI Semibold", 19, FontStyle.Bold), AutoSize = true, ForeColor = Color.White, Location = new Point(24, 24) });
        p.Controls.Add(new Label
        {
            Text = "Выбери собственный файл OGG. NovaCraft соберёт ресурс-пак, который заменяет фоновую музыку игры. Исходные файлы Minecraft не перезаписываются.",
            AutoSize = false, Size = new Size(760, 58), ForeColor = Color.Silver, Location = new Point(26, 76)
        });
        customMusicPath = new TextBox { Location = new Point(26, 150), Width = 560, Height = 34, ReadOnly = true };
        var browse = new Button { Text = "Выбрать OGG…", Location = new Point(600, 148), Width = 150, Height = 38 };
        var installPack = new Button { Text = "Создать ресурс-пак", Location = new Point(26, 210), Width = 190, Height = 42 };
        var result = new Label { Text = "Поддерживается OGG — это формат звука, который использует Minecraft Java.", Location = new Point(26, 270), Size = new Size(760, 90), ForeColor = Color.Silver };
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "OGG audio (*.ogg)|*.ogg", Title = "Выбери музыкальный файл" };
            if (dialog.ShowDialog() == DialogResult.OK) customMusicPath.Text = dialog.FileName;
        };
        installPack.Click += (_, _) =>
        {
            try
            {
                var source = customMusicPath.Text;
                if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
                    throw new InvalidOperationException("Сначала выбери существующий файл .ogg.");
                var selectedGameVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
                if (selectedGameVersion != "1.21.1")
                    throw new InvalidOperationException("В этой версии генератор музыки формирует ресурс-пак для Minecraft 1.21.1 (pack_format 34). Выбери Minecraft 1.21.1, иначе игра может отклонить ресурс-пак.");
                if (!string.Equals(Path.GetExtension(source), ".ogg", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Minecraft Java принимает этот ресурс-пак с аудио в формате OGG.");
                var targetDir = Path.Combine(settings.GameDirectory, "resourcepacks");
                Directory.CreateDirectory(targetDir);
                var target = Path.Combine(targetDir, "NovaCraftCustomMusic.zip");
                var temp = target + ".tmp";
                if (File.Exists(temp)) File.Delete(temp);
                using (var archive = ZipFile.Open(temp, ZipArchiveMode.Create))
                {
                    var meta = archive.CreateEntry("pack.mcmeta");
                    using (var writer = new StreamWriter(meta.Open()))
                        writer.Write("{\"pack\":{\"pack_format\":34,\"description\":\"NovaCraft custom background music\"}}");
                    var sounds = archive.CreateEntry("assets/minecraft/sounds.json");
                    using (var writer = new StreamWriter(sounds.Open()))
                        writer.Write("{\"music.game\":{\"replace\":true,\"sounds\":[{\"name\":\"music/game/novacraft_custom\",\"stream\":true}]}}");
                    var audio = archive.CreateEntry("assets/minecraft/sounds/music/game/novacraft_custom.ogg", CompressionLevel.Optimal);
                    using var input = File.OpenRead(source);
                    using var output = audio.Open();
                    input.CopyTo(output);
                }
                File.Move(temp, target, true);
                result.Text = "Ресурс-пак создан:\n" + target + "\nОткрой Minecraft → Настройки → Ресурс-паки и включи NovaCraftCustomMusic. Он меняет фоновую музыку игры, не звуки шагов/ударов.";
            }
            catch (Exception ex) { result.Text = "Не удалось создать ресурс-пак: " + ex.Message; }
        };
        p.Controls.AddRange(new Control[] { customMusicPath, browse, installPack, result });
        return p;
    }

    TabPage AccountPage()
    {
        var p = new TabPage("Скины") { BackColor = Color.FromArgb(13, 15, 25), Padding = new Padding(24), AutoScroll = true };

        p.Controls.Add(new Label { Text = "ПРОФИЛИ И СКИНЫ", Font = new Font("Segoe UI Semibold", 25, FontStyle.Bold), AutoSize = true, ForeColor = Color.White, Location = new Point(24, 20) });
        p.Controls.Add(new Label { Text = "Офлайн-профили с постоянным UUID и локальными скинами. Никакой Microsoft-авторизации.", AutoSize = true, ForeColor = Color.FromArgb(151, 161, 183), Location = new Point(27, 61) });

        var profileCard = ModernCard(860, 205, "ОФЛАЙН-ПРОФИЛИ", Color.FromArgb(22, 25, 39));
        profileCard.Location = new Point(24, 98);
        var profileList = new ListBox { Location = new Point(18, 48), Size = new Size(330, 130), BackColor = Color.FromArgb(17, 20, 31), ForeColor = Color.White, BorderStyle = BorderStyle.None };
        var profileName = new TextBox { PlaceholderText = "Новый ник", Location = new Point(370, 48), Width = 230, Height = 36 };
        var addProfile = ModernButton("+ Добавить", 120, 38); addProfile.Location = new Point(610, 47);
        var renameProfile = ModernButton("Переименовать", 120, 38); renameProfile.Location = new Point(610, 91);
        var deleteProfile = ModernButton("Удалить", 120, 38); deleteProfile.Location = new Point(610, 135); deleteProfile.BackColor = Color.FromArgb(42, 46, 62);
        var uuidLabel = new Label { Text = "", AutoSize = false, Size = new Size(450, 54), Location = new Point(370, 105), ForeColor = Color.FromArgb(156, 168, 191) };

        void EnsureProfiles()
        {
            settings.OfflineProfiles ??= new List<OfflineProfile>();
            if (settings.OfflineProfiles.Count == 0)
            {
                var name = string.IsNullOrWhiteSpace(settings.Username) ? "NovaPlayer" : settings.Username;
                settings.OfflineProfiles.Add(new OfflineProfile { Username = name, Uuid = OfflineProfileRules.OfflineUuid(name) });
            }
            if (string.IsNullOrWhiteSpace(settings.ActiveProfileId) || !settings.OfflineProfiles.Any(x => x.Id == settings.ActiveProfileId))
                settings.ActiveProfileId = settings.OfflineProfiles[0].Id;
        }

        void RenderProfiles()
        {
            EnsureProfiles();
            profileList.Items.Clear();
            foreach (var profile in settings.OfflineProfiles)
                profileList.Items.Add(profile.Username + "  ·  " + profile.Uuid[..8]);
            var activeIndex = settings.OfflineProfiles.FindIndex(x => x.Id == settings.ActiveProfileId);
            profileList.SelectedIndex = Math.Max(0, activeIndex);
            SettingsService.Save(settings);
        }

        void SelectProfile()
        {
            if (profileList.SelectedIndex < 0 || profileList.SelectedIndex >= settings.OfflineProfiles.Count) return;
            var profile = settings.OfflineProfiles[profileList.SelectedIndex];
            if (profileHeaderButton is { IsDisposed: false })
                profileHeaderButton.Text = "♙  " + profile.Username;
            settings.ActiveProfileId = profile.Id;
            settings.Username = profile.Username;
            username.Text = profile.Username;
            uuidLabel.Text = "Постоянный UUID:\n" + profile.Uuid + "\nСмена ника не создаёт новый профиль автоматически.";
            SettingsService.Save(settings);
        }

        profileList.SelectedIndexChanged += (_, _) => SelectProfile();
        addProfile.Click += (_, _) =>
        {
            var name = profileName.Text.Trim();
            var validation = NickValidator.Validate(name);
            if (!validation.ok)
            {
                MessageBox.Show(validation.error, "Некорректный ник", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (settings.OfflineProfiles.Any(x => string.Equals(x.Username, name, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show("Профиль с таким ником уже существует.", "Профиль", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var profile = new OfflineProfile { Username = name, Uuid = OfflineProfileRules.OfflineUuid(name) };
            settings.OfflineProfiles.Add(profile);
            settings.ActiveProfileId = profile.Id;
            settings.Username = profile.Username;
            username.Text = profile.Username;
            profileName.Clear();
            RenderProfiles();
            SelectProfile();
            status.Text = "Профиль создан";
        };
        renameProfile.Click += (_, _) =>
        {
            if (profileList.SelectedIndex < 0) return;
            var profile = settings.OfflineProfiles[profileList.SelectedIndex];
            var dialog = new Form
            {
                Text = "Переименовать профиль",
                ClientSize = new Size(360, 150),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false
            };
            var input = new TextBox { Text = profile.Username, Location = new Point(20, 25), Width = 320 };
            var ok = ModernButton("Сохранить", 120, 38); ok.Location = new Point(20, 75);
            var cancel = ModernButton("Отмена", 120, 38); cancel.Location = new Point(160, 75); cancel.BackColor = Color.FromArgb(42, 46, 62);
            ok.Click += (_, _) =>
            {
                var newName = input.Text.Trim();
                var validation = NickValidator.Validate(newName);
                if (!validation.ok)
                {
                    MessageBox.Show(dialog, validation.error, "Некорректный ник", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (settings.OfflineProfiles.Any(x => x.Id != profile.Id && string.Equals(x.Username, newName, StringComparison.OrdinalIgnoreCase)))
                {
                    MessageBox.Show(dialog, "Профиль с таким ником уже существует.", "Профиль", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                profile.Username = newName;
                profile.Uuid = OfflineProfileRules.OfflineUuid(newName);
                settings.Username = newName;
                settings.ActiveProfileId = profile.Id;
                username.Text = newName;
                SettingsService.Save(settings);
                dialog.DialogResult = DialogResult.OK;
                dialog.Close();
                RenderProfiles();
                SelectProfile();
            };
            cancel.DialogResult = DialogResult.Cancel;
            dialog.Controls.AddRange(new Control[] { input, ok, cancel });
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            dialog.ShowDialog(this);
        };

        deleteProfile.Click += (_, _) =>
        {
            if (profileList.SelectedIndex < 0 || settings.OfflineProfiles.Count <= 1) return;
            var profile = settings.OfflineProfiles[profileList.SelectedIndex];
            if (MessageBox.Show("Удалить профиль «" + profile.Username + "»? Сохранённый UUID и привязанный к нему скин больше не будут активны.", "Удаление профиля", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            settings.OfflineProfiles.Remove(profile);
            settings.ActiveProfileId = settings.OfflineProfiles[0].Id;
            settings.Username = settings.OfflineProfiles[0].Username;
            RenderProfiles();
            SelectProfile();
        };
        profileCard.Controls.AddRange(new Control[] { profileList, profileName, addProfile, renameProfile, deleteProfile, uuidLabel });
        p.Controls.Add(profileCard);

        var skinCard = ModernCard(860, 305, "ЛОКАЛЬНЫЙ СКИН", Color.FromArgb(22, 25, 39));
        skinCard.Location = new Point(24, 320);
        var preview = new PictureBox { Location = new Point(18, 48), Size = new Size(220, 220), BackColor = Color.FromArgb(15,18,29), SizeMode = PictureBoxSizeMode.Zoom };
        var skinStatus = new Label { Location = new Point(260, 55), Size = new Size(560, 70), ForeColor = Color.FromArgb(175,185,205), Text = "Выбери PNG. NovaCraft сохранит его в формате LocalSkin, который может использовать CustomSkinLoader." };
        var choose = ModernButton("Выбрать PNG…", 160, 40); choose.Location = new Point(260, 140);
        var bridge = ModernButton("Установить Skin Bridge", 210, 40); bridge.Location = new Point(430, 140);
        var model = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(260, 195), Width = 190, Height = 36 };
        model.Items.AddRange(new object[] { "Classic · 4px", "Slim · 3px" }); model.SelectedIndex = 0;
        var openFolder = ModernButton("Открыть папку скинов", 190, 38); openFolder.Location = new Point(260, 240);

        void LoadPreview(string path)
        {
            using var stream = File.OpenRead(path);
            using var image = Image.FromStream(stream, false, true);
            var copy = new Bitmap(image);
            var old = preview.Image; preview.Image = copy; old?.Dispose();
        }

        string GetSkinDestination(OfflineProfile profile)
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NovaCraft", "skins");
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, profile.Id + ".png");
        }

        EnsureProfiles();
        RenderProfiles();

        choose.Click += (_, _) =>
        {
            if (profileList.SelectedIndex < 0) return;
            using var dialog = new OpenFileDialog { Title = "Выбери PNG-скин Minecraft", Filter = "Minecraft skin (*.png)|*.png", CheckFileExists = true };
            if (dialog.ShowDialog() != DialogResult.OK) return;
            try
            {
                var profile = settings.OfflineProfiles[profileList.SelectedIndex];
                var info = new FileInfo(dialog.FileName);
                if (info.Length is < 1 or > 8_000_000) throw new InvalidDataException("PNG должен занимать от 1 байта до 8 МБ.");
                using var stream = File.OpenRead(dialog.FileName);
                using var image = Image.FromStream(stream, false, true);
                if (!((image.Width == 64 && image.Height == 64) || (image.Width == 64 && image.Height == 32)))
                    throw new InvalidDataException("Для Java Edition нужен PNG 64×64 или 64×32.");
                var destination = GetSkinDestination(profile);
                File.Copy(dialog.FileName, destination, true);
                profile.SkinPath = destination;
                profile.Slim = model.SelectedIndex == 1;
                settings.ActiveProfileId = profile.Id;
                settings.Username = profile.Username;
                SettingsService.Save(settings);
                LoadPreview(destination);
                skinStatus.Text = "Скин установлен для «" + profile.Username + "». Путь: " + destination;
                status.Text = "Локальный скин сохранён";
            }
            catch (Exception ex) { Fail("Не удалось установить локальный скин", ex); }
        };

        model.SelectedIndexChanged += (_, _) =>
        {
            if (profileList.SelectedIndex < 0) return;
            settings.OfflineProfiles[profileList.SelectedIndex].Slim = model.SelectedIndex == 1;
            SettingsService.Save(settings);
        };

        bridge.Click += async (_, _) => await InstallCustomSkinLoaderAsync(skinStatus);
        openFolder.Click += (_, _) =>
        {
            try { Directory.CreateDirectory(Path.Combine(settings.GameDirectory, "CustomSkinLoader", "LocalSkin", "skins")); Process.Start(new ProcessStartInfo("explorer.exe", Path.Combine(settings.GameDirectory, "CustomSkinLoader", "LocalSkin", "skins")) { UseShellExecute = true }); }
            catch (Exception ex) { Fail("Не удалось открыть папку скинов", ex); }
        };

        profileList.SelectedIndexChanged += (_, _) =>
        {
            if (profileList.SelectedIndex < 0) return;
            var profile = settings.OfflineProfiles[profileList.SelectedIndex];
            model.SelectedIndex = profile.Slim ? 1 : 0;
            if (!string.IsNullOrWhiteSpace(profile.SkinPath) && File.Exists(profile.SkinPath))
            {
                try { LoadPreview(profile.SkinPath); } catch { }
            }
            else skinStatus.Text = "Для этого профиля локальный скин ещё не выбран.";
        };

        p.Controls.Add(skinCard);
        skinCard.Controls.AddRange(new Control[] { preview, skinStatus, choose, bridge, model, openFolder });

        var info = new Label
        {
            Text = "Важно: сам Minecraft Java не умеет показывать произвольный локальный PNG в обычном offline-профиле. Поэтому NovaCraft использует официальный для этой задачи механизм CustomSkinLoader: он читает LocalSkin/<USERNAME>.png. Другие игроки увидят такой скин только если их клиент тоже поддерживает этот механизм.",
            AutoSize = false, Size = new Size(850, 90), Location = new Point(24, 645),
            ForeColor = Color.FromArgb(145, 155, 178)
        };
        p.Controls.Add(info);
        return p;
    }

    static string OfflineUuid(string username) => OfflineProfileRules.OfflineUuid(username);

    async Task InstallCustomSkinLoaderAsync(Label result)
    {
        try
        {
            SaveSettings();
            var activeInstance = ResolveActiveInstance();
            var game = version.SelectedItem?.ToString() ?? settings.LastVersion;
            var loader = LoaderIds.Normalize(settings.ModLoader);

            if (loader == "vanilla")
                throw new InvalidOperationException(
                    "Для локальных скинов через Skin Bridge нужен Fabric, Forge, NeoForge или Quilt.");

            await InstallSelectedLoaderAsync(game);

            SetBusy(true, "Подбираю совместимую версию Skin Bridge...");
            var selectedVersion = await ModrinthDependencyResolver.GetBestCompatibleProjectVersionAsync(
                http,
                "customskinloader",
                game,
                loader,
                CancellationToken.None);

            var modsDirectory = Path.Combine(settings.GameDirectory, "mods");
            var plan = await ModrinthModInstaller.PrepareAsync(
                http,
                "customskinloader",
                selectedVersion,
                game,
                loader,
                modsDirectory,
                CancellationToken.None);

            if (plan.Resolution.UnresolvedRequired.Count > 0)
            {
                var details = string.Join(
                    Environment.NewLine,
                    plan.Resolution.UnresolvedRequired.Select(item =>
                        "- " + (item.FileName ?? item.ProjectId) + ": " + item.Reason));
                throw new InvalidOperationException(
                    "Не удалось разрешить обязательные зависимости Skin Bridge:" +
                    Environment.NewLine + details);
            }

            var message = new StringBuilder();
            message.AppendLine("Установить Skin Bridge в экземпляр «" + activeInstance.Name + "»?");
            message.AppendLine("Minecraft: " + game);
            message.AppendLine("Загрузчик: " + loader);
            message.AppendLine("Обязательных файлов: " + plan.Resolution.RequiredFiles.Count);
            message.AppendLine("Необязательных файлов (не будут установлены автоматически): " +
                plan.Resolution.OptionalFiles.Count);
            if (plan.Resolution.IncompatibleDependencies.Count > 0)
            {
                message.AppendLine();
                message.AppendLine("Предупреждения о несовместимых зависимостях:");
                foreach (var item in plan.Resolution.IncompatibleDependencies)
                    message.AppendLine("- " + item);
            }
            message.AppendLine();
            message.AppendLine("Загрузка проверяется по SHA-512 и сначала выполняется во временную папку.");
            message.AppendLine("Существующие файлы не будут автоматически перезаписаны.");

            SetBusy(false);
            if (MessageBox.Show(
                    message.ToString(),
                    "Skin Bridge",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            SetBusy(true, "Устанавливаю Skin Bridge и проверяю файлы...");
            var installResult = await ModrinthModInstaller.InstallAsync(
                http,
                plan,
                includeOptionalDependencies: false,
                progress: null,
                cancellationToken: CancellationToken.None);

            var skinRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NovaCraft",
                "skins");

            foreach (var profile in settings.OfflineProfiles)
            {
                if (string.IsNullOrWhiteSpace(profile.SkinPath) || !File.Exists(profile.SkinPath))
                    continue;

                profile.SkinPath = ProfileSkinStore.EnsureCanonicalPath(
                    skinRoot,
                    profile.Id,
                    profile.SkinPath);
            }

            SettingsService.Save(settings);
            result.Text = installResult.InstalledFiles > 0
                ? "Skin Bridge установлен в " + activeInstance.Name + ". Локальные скины подготовлены."
                : "Skin Bridge уже установлен в " + activeInstance.Name + ". Локальные скины подготовлены.";
            status.Text = "Skin Bridge готов";
            WriteLog(
                "Skin Bridge: instance=" + activeInstance.Id +
                ", installed=" + installResult.InstalledFiles +
                ", already=" + installResult.AlreadyInstalledFiles);
        }
        catch (Exception ex)
        {
            Fail("Не удалось установить Skin Bridge", ex);
        }
        finally
        {
            SetBusy(false);
        }
    }


    string GetProfileSkinPath(OfflineProfile profile) =>
        ProfileSkinStore.GetCanonicalPath(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NovaCraft", "skins"),
            profile.Id);

    void SyncActiveProfileSkinToGame()
    {
        var profile = settings.OfflineProfiles?.FirstOrDefault(x => x.Id == settings.ActiveProfileId);
        if (profile == null || string.IsNullOrWhiteSpace(profile.SkinPath) || !File.Exists(profile.SkinPath))
            return;

        var targetDir = Path.Combine(settings.GameDirectory, "CustomSkinLoader", "LocalSkin", "skins");
        Directory.CreateDirectory(targetDir);
        var target = Path.Combine(targetDir, profile.Username + ".png");
        File.Copy(profile.SkinPath, target, true);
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

            var loader = settings.ModLoader;
            var (projectId, projectName, slug) = PerformanceModCatalog.ForLoader(loader);
            ResolveActiveInstance();

            var gameFilter = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { game }));
            var loaderFilter = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { loader }));
            var endpoint = $"https://api.modrinth.com/v2/project/{projectId}/version?game_versions={gameFilter}&loaders={loaderFilter}&include_changelog=false";

            SetBusy(true, "Ищу стабильную версию " + projectName + " для Minecraft " + game + "…");
            var versions = JsonNode.Parse(await http.GetStringAsync(endpoint))?.AsArray();
            var release = versions?.FirstOrDefault(x =>
                string.Equals(x?["version_type"]?.ToString(), "release", StringComparison.OrdinalIgnoreCase));

            if (release is null)
                throw new InvalidOperationException(
                    projectName + " не имеет стабильной версии для Minecraft " + game +
                    " и загрузчика " + loader + ". Несовместимый файл не будет установлен.");

            var file = release["files"]?.AsArray()?.FirstOrDefault(x => x?["primary"]?.GetValue<bool>() == true)
                ?? release["files"]?.AsArray()?.FirstOrDefault()
                ?? throw new InvalidDataException("Modrinth не вернул файл оптимизационного мода.");

            var filename = Path.GetFileName(file["filename"]?.ToString() ?? "");
            var download = file["url"]?.ToString() ?? "";
            var hash = file["hashes"]?["sha512"]?.ToString();

            if (string.IsNullOrWhiteSpace(filename) ||
                !filename.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Modrinth вернул некорректное имя JAR.");
            if (!Uri.TryCreate(download, UriKind.Absolute, out var uri) ||
                uri.Scheme != "https" ||
                !string.Equals(uri.Host, "cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
                throw new SecurityException("Загрузка разрешена только с официального HTTPS CDN Modrinth.");
            if (string.IsNullOrWhiteSpace(hash) || hash.Length != 128 || !hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("У файла отсутствует корректный SHA-512.");

            var modsDirectory = Path.Combine(settings.GameDirectory, "mods");
            Directory.CreateDirectory(modsDirectory);

            var sameMod = Directory.EnumerateFiles(modsDirectory, "*.jar")
                .FirstOrDefault(path => Path.GetFileName(path).Contains(slug, StringComparison.OrdinalIgnoreCase));
            if (sameMod is not null)
                throw new IOException(
                    projectName + " уже найден в папке mods: " + Path.GetFileName(sameMod) +
                    ". Чтобы не создавать конфликт версий, автоматическая замена отключена.");

            var versionName = release["version_number"]?.ToString() ?? "стабильная версия";
            var approval = MessageBox.Show(
                "Мод: " + projectName + "\nВерсия: " + versionName +
                "\nMinecraft: " + game + "\nЗагрузчик: " + loader +
                "\nПапка: " + modsDirectory +
                "\nИсточник: Modrinth CDN\nПроверка: SHA-512." +
                "\n\nВажно: старые видеокарты могут не поддерживаться Sodium. Для AMD Radeon HD 6900 Series совместимость не гарантируется." +
                "\n\nУстановить мод?",
                "FPS-мод NovaCraft",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (approval != DialogResult.Yes) return;

            SetBusy(true, "Загружаю и проверяю " + projectName + "…");
            var installedPath = await DownloadService.DownloadVerifiedAsync(
                http,
                uri,
                hash,
                modsDirectory,
                filename,
                new[] { ".jar" },
                200L * 1024 * 1024,
                null,
                CancellationToken.None,
                _ => true);

            WriteLog("Установлен FPS-мод " + projectName + ": " + installedPath);
            status.Text = projectName + " установлен. Он будет загружен при следующем запуске Minecraft.";
            MessageBox.Show(
                projectName + " установлен и проверен по SHA-512.\n\nМод включится при следующем запуске Minecraft.",
                "NovaCraft",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            Fail("Не удалось установить FPS-мод", ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    TabPage PerformancePage()
    {
        var p = new TabPage("Производительность") { BackColor = Color.FromArgb(13,15,25), Padding = new Padding(24), AutoScroll = true };
        p.Controls.Add(new Label { Text = "ПРОИЗВОДИТЕЛЬНОСТЬ", AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 25, FontStyle.Bold), Location = new Point(24,18) });
        p.Controls.Add(new Label { Text = "Готовые профили без опасных твиков Windows и без фоновых программ.", AutoSize = true, ForeColor = Color.FromArgb(151,161,183), Location = new Point(27,62) });
        var active = new Label { Text = "Текущий профиль: " + (settings.FpsBoost ? "FPS BOOST" : "Сбалансированный"), AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold), Location = new Point(28,105) };
        p.Controls.Add(active);
        var balanced = ModernCard(410, 180, "СБАЛАНСИРОВАННЫЙ", Color.FromArgb(23,27,42)); balanced.Location = new Point(24,145);
        balanced.Controls.Add(new Label { Text = "Для обычной игры и слабых ПК.\nПамять: 2 ГБ\nFPS Boost: выключен", AutoSize = true, ForeColor = Color.FromArgb(190,198,215), Location = new Point(18,50) });
        var b1 = ModernButton("Применить", 130, 38); b1.Location = new Point(18,125);
        b1.Click += (_,_) =>
        {
            settings.MaximumRamMb = 2048;
            settings.FpsBoost = false;
            ram.Value = Math.Clamp(2048, (int)ram.Minimum, (int)ram.Maximum);
            boost.Checked = false;
            SettingsService.Save(settings);
            active.Text = "Текущий профиль: Сбалансированный";
            status.Text = "Профиль применён";
        };
        balanced.Controls.Add(b1);
        var boostCard = ModernCard(410, 180, "FPS BOOST", Color.FromArgb(27,25,45)); boostCard.Location = new Point(455,145);
        boostCard.Controls.Add(new Label { Text = "Настройки JVM для совместимых сборок.\nПамять: 3 ГБ\nЭто не устанавливает FPS-мод.", AutoSize = true, ForeColor = Color.FromArgb(190,198,215), Location = new Point(18,50) });
        var b2 = ModernButton("Включить", 130, 38); b2.Location = new Point(18,125);
        b2.Click += (_,_) =>
        {
            settings.MaximumRamMb = 3072;
            settings.FpsBoost = true;
            ram.Value = Math.Clamp(3072, (int)ram.Minimum, (int)ram.Maximum);
            boost.Checked = true;
            SettingsService.Save(settings);
            active.Text = "Текущий профиль: FPS BOOST";
            status.Text = "FPS Boost включён";
        };
        boostCard.Controls.Add(b2);
        var safe = ModernCard(841, 175, "БЕЗОПАСНОСТЬ", Color.FromArgb(22,25,39)); safe.Location = new Point(24,345);
        safe.Controls.Add(new Label { Text = "JVM-профиль меняет только параметры запуска. Кнопка ниже отдельно устанавливает оптимизационный мод из Modrinth с проверкой SHA-512.", AutoSize = false, Size = new Size(800, 44), ForeColor = Color.FromArgb(181,190,207), Location = new Point(18,48) });
        var installMod = ModernButton("Установить FPS-мод", 190, 38);
        installMod.Location = new Point(18, 112);
        installMod.Click += async (_, _) => await InstallPerformanceModAsync();
        safe.Controls.Add(installMod);
        p.Controls.AddRange(new Control[] { balanced, boostCard, safe }); return p;
    }

    TabPage ServersPage()
    {
        var p = new TabPage("Сервера") { BackColor = Color.FromArgb(13,15,25), Padding = new Padding(24), AutoScroll = true };
        p.Controls.Add(new Label { Text = "СЕРВЕРА", AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 25, FontStyle.Bold), Location = new Point(24,18) });
        p.Controls.Add(new Label { Text = "Избранное, проверка доступности и быстрый запуск.", AutoSize = true, ForeColor = Color.FromArgb(151,161,183), Location = new Point(27,62) });

        var address = new TextBox { PlaceholderText = "play.example.net:25565", Location = new Point(27,105), Width = 390, Height = 38 };
        var add = ModernButton("+ Добавить", 120, 38); add.Location = new Point(427,105);
        var list = new ListBox { Location = new Point(27,160), Size = new Size(600,280), BackColor = Color.FromArgb(22,25,39), ForeColor = Color.White, BorderStyle = BorderStyle.None };
        foreach (var server in settings.FavoriteServers) list.Items.Add(server);

        var statusLabel = new Label { Text = "Выбери сервер и нажми «Проверить».", AutoSize = false, Size = new Size(600, 55), Location = new Point(27,455), ForeColor = Color.FromArgb(165,177,199) };
        var ping = ModernButton("Проверить сервер", 170, 38); ping.Location = new Point(27,520);
        var launch = ModernButton("▶  Запустить Minecraft", 205, 38); launch.Location = new Point(207,520);
        var remove = ModernButton("Удалить выбранный", 170, 38); remove.Location = new Point(422,520); remove.BackColor = Color.FromArgb(42,46,62);

        void SaveServers()
        {
            settings.FavoriteServers = list.Items.Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            SettingsService.Save(settings);
        }

        static (string Host, int Port) ParseAddress(string value)
        {
            value = value.Trim();
            var host = value;
            var port = 25565;
            var colon = value.LastIndexOf(':');
            if (colon > 0 && int.TryParse(value[(colon + 1)..], out var parsed) && parsed is > 0 and <= 65535)
            {
                host = value[..colon];
                port = parsed;
            }
            if (host.Length == 0 || host.Length > 253 || host.Contains(' ') || host.Contains('/') || host.Contains('\\'))
                throw new InvalidDataException("Некорректный адрес сервера.");
            return (host, port);
        }

        add.Click += (_,_) =>
        {
            try
            {
                var value = address.Text.Trim();
                _ = ParseAddress(value);
                if (!list.Items.Cast<string>().Contains(value, StringComparer.OrdinalIgnoreCase)) list.Items.Add(value);
                address.Clear(); SaveServers();
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Адрес сервера", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };

        ping.Click += async (_,_) =>
        {
            if (list.SelectedItem is not string value) return;
            try
            {
                var (host, port) = ParseAddress(value);
                statusLabel.Text = "Проверяю " + host + ":" + port + "…";
                var result = await QueryMinecraftServerAsync(host, port);
                statusLabel.Text = result;
            }
            catch (Exception ex) { statusLabel.Text = "Сервер недоступен: " + ex.Message; }
        };

        launch.Click += async (_,_) =>
        {
            if (list.SelectedItem is not string value) return;
            try
            {
                var (host, port) = ParseAddress(value);
                var selectedVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
                if (string.IsNullOrWhiteSpace(selectedVersion)) throw new InvalidOperationException("Сначала выбери версию Minecraft.");
                SaveSettings();
                SetBusy(true, "Подготавливаю подключение к " + host + ":" + port + "…");
                await InstallSelectedLoaderAsync(selectedVersion);
                var option = CreateLaunchOptions();
                option.ServerIp = host;
                option.ServerPort = port;
                var process = await GetLauncher().BuildProcessAsync(selectedVersion, option);
                process.Start();
                status.Text = "Minecraft запущен";
            }
            catch (Exception ex) { Fail("Не удалось запустить сервер", ex); }
            finally { SetBusy(false); }
        };

        remove.Click += (_,_) => { if (list.SelectedIndex >= 0) { list.Items.RemoveAt(list.SelectedIndex); SaveServers(); statusLabel.Text = "Сервер удалён из избранного."; } };
        p.Controls.AddRange(new Control[] { address, add, list, statusLabel, ping, launch, remove });
        return p;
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

    TabPage SettingsPage()
    {
        var p = new TabPage("Настройки") { BackColor = Color.FromArgb(13,15,25), Padding = new Padding(24), AutoScroll = true };
        p.Controls.Add(new Label { Text="Настройки",AutoSize=true,ForeColor=Color.White,Font=new Font("Segoe UI Semibold",24,FontStyle.Bold),Location=new Point(24,20)});
        p.Controls.Add(new Label { Text="Производительность, игра и внешний вид NovaCraft.",AutoSize=true,ForeColor=Color.FromArgb(160,170,195),Location=new Point(27,62)});

        var game=ModernCard(720,190,"ИГРА",Color.FromArgb(25,28,45)); game.Location=new Point(24,105);
        game.Controls.Add(new Label{Text="Папка Minecraft",AutoSize=true,ForeColor=Color.Silver,Location=new Point(18,44)});
        gameDir.Text=settings.GameDirectory; gameDir.SetBounds(18,68,520,34);
        var browse=new Button{Text="Выбрать…",Width=105,Height=34,Location=new Point(548,68),FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(38,43,63),ForeColor=Color.White};browse.FlatAppearance.BorderSize=0;
        browse.Click+=(_,_)=>{using var d=new FolderBrowserDialog{Description="Выберите папку Minecraft",SelectedPath=gameDir.Text};if(d.ShowDialog()==DialogResult.OK)gameDir.Text=d.SelectedPath;};
        game.Controls.AddRange(new Control[]{gameDir,browse});
        game.Controls.Add(new Label{Text="Оперативная память",AutoSize=true,ForeColor=Color.Silver,Location=new Point(18,116)});
        ram.Minimum=1024;ram.Maximum=8192;ram.Increment=256;ram.Value=Math.Clamp(settings.MaximumRamMb,1024,8192);ram.SetBounds(150,112,170,34);game.Controls.Add(ram);
        game.Controls.Add(new Label{Text="МБ",AutoSize=true,ForeColor=Color.Silver,Location=new Point(325,120)});
        game.Controls.Add(new Label{Text="Разрешение",AutoSize=true,ForeColor=Color.Silver,Location=new Point(390,116)});
        widthInput=new NumericUpDown{Minimum=800,Maximum=7680,Value=Math.Clamp(settings.ScreenWidth,800,7680),Width=85,Location=new Point(470,112)};
        heightInput=new NumericUpDown{Minimum=600,Maximum=4320,Value=Math.Clamp(settings.ScreenHeight,600,4320),Width=85,Location=new Point(565,112)};
        game.Controls.AddRange(new Control[]{widthInput,heightInput});

        var launch=ModernCard(720,225,"ЗАПУСК",Color.FromArgb(25,28,45));launch.Location=new Point(24,310);
        fullScreenInput=new CheckBox{Text="Полный экран",Checked=settings.FullScreen,AutoSize=true,Location=new Point(18,48),ForeColor=Color.White};
        closeAfterLaunchInput=new CheckBox{Text="Закрывать NovaCraft после запуска Minecraft",Checked=settings.CloseAfterLaunch,AutoSize=true,Location=new Point(18,82),ForeColor=Color.White};
        autoRepairInput=new CheckBox{Text="Автоисправление типовых ошибок",Checked=settings.AutoRepair,AutoSize=true,Location=new Point(18,116),ForeColor=Color.White};
        launch.Controls.AddRange(new Control[]{fullScreenInput,closeAfterLaunchInput,autoRepairInput});
        launch.Controls.Add(new Label{Text="Дополнительные аргументы Java",AutoSize=true,ForeColor=Color.Silver,Location=new Point(18,151)});
        jvmArgsInput=new TextBox{Text=settings.ExtraJvmArguments,Width=650,Location=new Point(18,174),BackColor=Color.FromArgb(34,37,58),ForeColor=Color.White};
        launch.Controls.Add(jvmArgsInput);

        var curseForge = ModernCard(720, 190, "CURSEFORGE API", Color.FromArgb(25, 28, 45));
        curseForge.Location = new Point(24, 610);
        var curseForgeInfo = new Label
        {
            Text = "Для стороннего лаунчера нужен собственный одобренный CurseForge API key. Ключ хранится зашифрованным Windows DPAPI и не записывается в settings.json.",
            AutoSize = false,
            Size = new Size(680, 42),
            ForeColor = Color.FromArgb(164, 176, 198),
            Location = new Point(18, 42)
        };
        var curseForgeKeyInput = new TextBox
        {
            UseSystemPasswordChar = true,
            PlaceholderText = "Вставь свой API key",
            Location = new Point(18, 91),
            Size = new Size(445, 34),
            BackColor = Color.FromArgb(34, 37, 58),
            ForeColor = Color.White
        };
        var curseForgeKeyStatus = new Label
        {
            Text = curseForgeApiKeyStore.HasKey ? "Ключ сохранён в зашифрованном виде" : "Ключ не настроен",
            AutoSize = true,
            Location = new Point(18, 135),
            ForeColor = Color.FromArgb(173, 185, 204)
        };
        var saveCurseForgeKey = new Button
        {
            Text = "Проверить и сохранить",
            Location = new Point(475, 91),
            Size = new Size(205, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(74, 61, 155),
            ForeColor = Color.White
        };
        saveCurseForgeKey.FlatAppearance.BorderSize = 0;
        saveCurseForgeKey.Click += async (_, _) =>
        {
            var candidate = curseForgeKeyInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(candidate))
            {
                MessageBox.Show("Вставь собственный CurseForge API key.", "CurseForge", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            saveCurseForgeKey.Enabled = false;
            try
            {
                status.Text = "Проверяю API key CurseForge…";
                await curseForgeApi.ValidateKeyAsync(candidate);
                curseForgeApiKeyStore.Save(candidate);
                curseForgeKeyInput.Clear();
                curseForgeKeyStatus.Text = "Ключ проверен и сохранён через Windows DPAPI";
                status.Text = "CurseForge API подключён";
                WriteLog("CurseForge API key проверен и сохранён. Сам ключ в журнал не записывался.");
            }
            catch (Exception ex)
            {
                Fail("Не удалось проверить CurseForge API key", ex);
            }
            finally
            {
                saveCurseForgeKey.Enabled = true;
            }
        };
        var removeCurseForgeKey = new Button
        {
            Text = "Удалить",
            Location = new Point(475, 132),
            Size = new Size(95, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(43, 47, 63),
            ForeColor = Color.White
        };
        removeCurseForgeKey.FlatAppearance.BorderSize = 0;
        removeCurseForgeKey.Click += (_, _) =>
        {
            try
            {
                curseForgeApiKeyStore.Delete();
                curseForgeKeyInput.Clear();
                curseForgeKeyStatus.Text = "Ключ удалён";
                status.Text = "Ключ CurseForge удалён";
            }
            catch (Exception ex) { Fail("Не удалось удалить CurseForge API key", ex); }
        };
        var openCurseForgeConsole = new LinkLabel
        {
            Text = "Открыть CurseForge Console",
            AutoSize = true,
            LinkColor = Color.FromArgb(164, 143, 255),
            Location = new Point(18, 162)
        };
        openCurseForgeConsole.LinkClicked += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://console.curseforge.com/") { UseShellExecute = true });
            }
            catch (Exception ex) { Fail("Не удалось открыть CurseForge Console", ex); }
        };
        curseForge.Controls.AddRange(new Control[]
        {
            curseForgeInfo, curseForgeKeyInput, curseForgeKeyStatus,
            saveCurseForgeKey, removeCurseForgeKey, openCurseForgeConsole
        });

        var save=ModernButton("✓  Сохранить настройки",210,42);save.Location=new Point(24,825);save.Click+=(_,_)=>{try{SaveSettings();status.Text="Настройки сохранены";}catch(Exception ex){Fail("Не удалось сохранить настройки",ex);}};p.Controls.AddRange(new Control[]{game,launch,save});
        return p;
    }

    TabPage DiagnosticsPage()
    {
        var p = new TabPage("Исправление") { BackColor = Color.FromArgb(18, 19, 23), Padding = new Padding(24) };
        p.Controls.Add(new Label { Text = "ПРОВЕРКА И АВТОИСПРАВЛЕНИЕ", Font = new Font("Segoe UI Semibold", 19, FontStyle.Bold), AutoSize = true, ForeColor = Color.White, Location = new Point(24, 22) });
        p.Controls.Add(new Label { Text = "Проверяются папка игры, доступ на запись, память, Java и файлы выбранной версии. Ошибки не замалчиваются: подробности попадают в журнал NovaCraft.", AutoSize = false, Size = new Size(820, 70), ForeColor = Color.Silver, Location = new Point(26, 70) });
        var result = new Label { Text = "Проверка ещё не запускалась.", AutoSize = false, Size = new Size(760, 90), ForeColor = Color.FromArgb(190, 205, 220), Location = new Point(26, 155), Padding = new Padding(10), BackColor = Color.FromArgb(27, 31, 39) };
        var repair = ModernButton("Проверить и исправить", 220, 44);
        repair.Location = new Point(26, 265);
        repair.Click += async (_, _) => await RunAutoRepairAsync(result);

        var java = ModernButton("Проверить Java", 160, 44);
        java.Location = new Point(260, 265);
        java.Click += async (_, _) => result.Text = await CheckJavaAsync();

        var copy = ModernButton("Скопировать отчёт", 190, 44);
        copy.Location = new Point(438, 265);
        copy.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(log.Text)) Clipboard.SetText(log.Text);
            status.Text = "Технический отчёт скопирован";
        };
        p.Controls.AddRange(new Control[] { result, repair, java, copy });
        return p;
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

    string? GetActiveBuildLoaderVersion(string minecraftVersion, string loader)
    {
        if (string.IsNullOrWhiteSpace(settings.ActiveBuildId))
            return null;

        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft");
        var store = new BuildProfileStore(Path.Combine(root, "builds.json"));
        var build = store.Load().FirstOrDefault(item =>
            string.Equals(item.Id, settings.ActiveBuildId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.MinecraftVersion, minecraftVersion, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(LoaderIds.Normalize(item.Loader), LoaderIds.Normalize(loader), StringComparison.Ordinal));
        return string.IsNullOrWhiteSpace(build?.LoaderVersion) ? null : build.LoaderVersion.Trim();
    }

    void RecordActiveBuildLoaderVersion(string minecraftVersion, string loader, string installedId, string? requestedVersion)
    {
        if (string.IsNullOrWhiteSpace(settings.ActiveBuildId))
            return;

        var actualVersion = requestedVersion;
        if (string.IsNullOrWhiteSpace(actualVersion))
        {
            var prefix = loader switch
            {
                "fabric" => "fabric-loader-",
                "forge" => minecraftVersion + "-forge-",
                "neoforge" => minecraftVersion + "-neoforge-",
                "quilt" => "quilt-loader-",
                _ => ""
            };
            if (prefix.Length > 0 && installedId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                actualVersion = installedId[prefix.Length..];
                if (loader is "fabric" or "quilt")
                {
                    var suffix = "-" + minecraftVersion;
                    if (actualVersion.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        actualVersion = actualVersion[..^suffix.Length];
                }
            }
        }

        if (string.IsNullOrWhiteSpace(actualVersion) || actualVersion.Length > 128)
            return;

        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft");
        var store = new BuildProfileStore(Path.Combine(root, "builds.json"));
        var builds = store.Load().ToList();
        var active = builds.FirstOrDefault(item =>
            string.Equals(item.Id, settings.ActiveBuildId, StringComparison.OrdinalIgnoreCase));
        if (active is null)
            return;

        active.LoaderVersion = actualVersion.Trim();
        store.Save(builds);
        var instanceStore = new InstanceStore(root);
        var instance = instanceStore.Load(active.Id);
        if (instance is not null)
        {
            instance.LoaderVersion = actualVersion.Trim();
            instanceStore.Save(instance);
        }
    }

    async Task<string> InstallSelectedLoaderAsync(string vanillaVersion)
    {
        var loaderName = LoaderIds.Normalize(settings.ModLoader);
        if (loaderName == "vanilla")
        {
            await GetLauncher().InstallAsync(vanillaVersion);
            return vanillaVersion;
        }

        var requestedLoaderVersion = GetActiveBuildLoaderVersion(vanillaVersion, loaderName);
        WriteLog("Установка " + loaderName + " для Minecraft " + vanillaVersion +
                 (requestedLoaderVersion is null ? " (рекомендуемая версия)" : " / " + requestedLoaderVersion));
        string installedId;
        var path = GetMinecraftPath();

        if (loaderName == "fabric")
        {
            var fabric = new FabricInstaller(http);
            installedId = requestedLoaderVersion is null
                ? await fabric.Install(vanillaVersion, path)
                : await fabric.Install(vanillaVersion, requestedLoaderVersion, path);
        }
        else if (loaderName == "forge")
        {
            var forge = new ForgeInstaller(GetLauncher());
            var options = new ForgeInstallOptions
            {
                InstallerOutput = new Progress<string>(line => WriteLog(line))
            };
            installedId = requestedLoaderVersion is null
                ? await forge.Install(vanillaVersion, options)
                : await forge.Install(vanillaVersion, requestedLoaderVersion, options);
        }
        else if (loaderName == "quilt")
        {
            var quilt = new QuiltInstaller(http);
            installedId = requestedLoaderVersion is null
                ? await quilt.Install(vanillaVersion, path)
                : await quilt.Install(vanillaVersion, requestedLoaderVersion, path);
        }
        else if (loaderName == "neoforge")
        {
            var neoForge = new NeoForgeInstaller(GetLauncher());
            installedId = requestedLoaderVersion is null
                ? await neoForge.Install(vanillaVersion)
                : await neoForge.Install(vanillaVersion, requestedLoaderVersion);
        }
        else
        {
            throw new InvalidOperationException("Неизвестный загрузчик: " + loaderName);
        }

        await GetLauncher().InstallAsync(installedId);
        RecordActiveBuildLoaderVersion(vanillaVersion, loaderName, installedId, requestedLoaderVersion);
        WriteLog("Загрузчик установлен: " + installedId);
        return installedId;
    }

    async Task InstallAsync()
    {
        if(version.SelectedItem is not string v)return;
        try
        {
            SaveSettings();
            SetBusy(true,"Установка " + settings.ModLoader + " для " + v + "…");
            var installedId = await InstallSelectedLoaderAsync(v);
            settings.LastVersion = v;
            SettingsService.Save(settings);
            WriteLog("Готово: " + installedId);
            status.Text = "Установка завершена: " + installedId;
        }
        catch(Exception ex){Fail("Ошибка установки загрузчика",ex);}
        finally{SetBusy(false);}
    }

    MSession CreateOfflineSessionForActiveProfile()
    {
        settings.OfflineProfiles ??= new List<OfflineProfile>();
        var profile = settings.OfflineProfiles.FirstOrDefault(x => x.Id == settings.ActiveProfileId);
        if (profile == null)
        {
            var name = string.IsNullOrWhiteSpace(settings.Username) ? "NovaPlayer" : settings.Username.Trim();
            var validation = NickValidator.Validate(name);
            if (!validation.ok)
                throw new InvalidOperationException(validation.error);

            profile = new OfflineProfile
            {
                Username = name,
                Uuid = OfflineProfileRules.OfflineUuid(name),
                LegacyUuidDecisionMade = true
            };
            settings.OfflineProfiles.Add(profile);
            settings.ActiveProfileId = profile.Id;
        }

        var nicknameValidation = NickValidator.Validate(profile.Username);
        if (!nicknameValidation.ok)
            throw new InvalidOperationException(nicknameValidation.error);

        if (string.IsNullOrWhiteSpace(profile.Uuid))
            profile.Uuid = OfflineProfileRules.OfflineUuid(profile.Username);

        settings.Username = profile.Username;
        SettingsService.Save(settings);
        return new MSession
        {
            Username = profile.Username,
            UUID = profile.Uuid,
            AccessToken = "0",
            Xuid = ""
        };
    }

    MLaunchOption CreateLaunchOptions()
    {
        var option = new MLaunchOption
        {
            Session = CreateOfflineSessionForActiveProfile(),
            MaximumRamMb = settings.MaximumRamMb,
            ScreenWidth = settings.ScreenWidth,
            ScreenHeight = settings.ScreenHeight,
            FullScreen = settings.FullScreen
        };
        var extra = new List<MArgument>();
        if (boost.Checked)
        {
            extra.Add(MArgument.FromCommandLine("-XX:+UseG1GC"));
            extra.Add(MArgument.FromCommandLine("-XX:+ParallelRefProcEnabled"));
            extra.Add(MArgument.FromCommandLine("-XX:MaxGCPauseMillis=100"));
            extra.Add(MArgument.FromCommandLine("-XX:+UnlockExperimentalVMOptions"));
            extra.Add(MArgument.FromCommandLine("-XX:+DisableExplicitGC"));
        }
        if (!string.IsNullOrWhiteSpace(settings.ExtraJvmArguments))
            extra.Add(MArgument.FromCommandLine(settings.ExtraJvmArguments));
        if (extra.Count > 0) option.ExtraJvmArguments = extra;
        return option;
    }

    async Task LaunchAsync()
    {
        if (version.SelectedItem is not string v) { MessageBox.Show("Сначала выбери версию Minecraft."); return; }
        var activeProfile = settings.OfflineProfiles?.FirstOrDefault(x => x.Id == settings.ActiveProfileId);
        var nicknameValidation = NickValidator.Validate(activeProfile?.Username);
        if (!nicknameValidation.ok)
        {
            MessageBox.Show(nicknameValidation.error, "Некорректный ник", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        string launchVersion = v;
        try
        {
            SaveSettings();
            SetBusy(true, "Подготовка игры…");
            launchVersion = await InstallSelectedLoaderAsync(v);
            var process = await GetLauncher().BuildProcessAsync(launchVersion, CreateLaunchOptions());
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => BeginInvoke(new Action(() =>
            {
                status.Text = process.ExitCode == 0
                    ? "Minecraft завершён"
                    : "Minecraft завершился с кодом " + process.ExitCode;
                WriteLog("Minecraft завершился. ExitCode=" + process.ExitCode);
            }));
            process.Start();
            WriteLog("Minecraft запущен: " + launchVersion);
            status.Text = "Игра запущена";
            if (settings.CloseAfterLaunch) BeginInvoke(new Action(Close));
        }
        catch (Exception ex)
        {
            WriteLog("Ошибка запуска: " + ex);
            if (settings.AutoRepair && IsKnownLaunchError(ex))
            {
                try
                {
                    SetBusy(true, "Обнаружена типовая ошибка. Восстанавливаю файлы…");
                    var errorText = ex.ToString();
                    if (errorText.Contains("Invalid maximum heap size", StringComparison.OrdinalIgnoreCase) ||
                        errorText.Contains("Could not reserve enough space for object heap", StringComparison.OrdinalIgnoreCase) ||
                        errorText.Contains("Could not create Java Virtual Machine", StringComparison.OrdinalIgnoreCase))
                    {
                        var oldRam = settings.MaximumRamMb;
                        settings.MaximumRamMb = Math.Max(1024, oldRam - 512);
                        ram.Value = Math.Clamp(settings.MaximumRamMb, (int)ram.Minimum, (int)ram.Maximum);
                        MessageBox.Show($"JVM не смогла выделить память. Лимит уменьшен с {oldRam} до {settings.MaximumRamMb} МБ.", "Автоисправление ОЗУ", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    SettingsService.Save(settings);
                    await GetLauncher().InstallAsync(launchVersion);
                    var repaired = await GetLauncher().BuildProcessAsync(launchVersion, CreateLaunchOptions());
                    repaired.Start();
                    status.Text = "Файлы восстановлены, игра запущена";
                    WriteLog("Автоисправление завершено: " + launchVersion);
                    if (settings.CloseAfterLaunch) BeginInvoke(new Action(Close));
                    return;
                }
                catch (Exception repairError)
                {
                    WriteLog("Автоисправление не помогло: " + repairError);
                    Fail("Автоисправление не смогло устранить проблему", repairError);
                }
            }
            else Fail("Minecraft не удалось запустить", ex);
        }
        finally { SetBusy(false); }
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

    static Bitmap CreateProjectPlaceholder(string title, string projectType, string projectId)
    {
        var bitmap = new Bitmap(70, 70);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        var seed = SHA256.HashData(Encoding.UTF8.GetBytes(
            (string.IsNullOrWhiteSpace(projectId) ? title : projectId).Trim()));
        var baseColor = Color.FromArgb(28 + seed[0] % 35, 30 + seed[1] % 38, 42 + seed[2] % 48);
        var accent = Color.FromArgb(145 + seed[3] % 90, 145 + seed[4] % 90, 155 + seed[5] % 80);
        var glyph = projectType switch
        {
            "resourcepack" => "▧",
            "shader" => "✦",
            "datapack" => "▦",
            "modpack" => "▤",
            _ => "◆"
        };

        using (var background = new System.Drawing.Drawing2D.LinearGradientBrush(
            new Rectangle(0, 0, 70, 70),
            baseColor,
            Color.FromArgb(14, 17, 29),
            45f))
        {
            graphics.FillRectangle(background, 0, 0, 70, 70);
        }

        using (var glow = new SolidBrush(Color.FromArgb(48, accent)))
            graphics.FillEllipse(glow, 6, 6, 58, 58);
        using (var tile = new SolidBrush(Color.FromArgb(55, accent)))
            graphics.FillRectangle(tile, 12, 12, 46, 46);

        var initials = string.Concat(title
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(2)
            .Where(word => word.Length > 0)
            .Select(word => char.ToUpperInvariant(word[0])));
        if (string.IsNullOrWhiteSpace(initials))
            initials = "?";

        using (var initialFont = new Font("Segoe UI Semibold", initials.Length > 1 ? 19 : 23, FontStyle.Bold))
        using (var initialBrush = new SolidBrush(Color.White))
        using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            graphics.DrawString(initials, initialFont, initialBrush, new RectangleF(11, 12, 48, 45), format);
        }

        using (var glyphFont = new Font("Segoe UI Symbol", 9, FontStyle.Bold))
        using (var glyphBrush = new SolidBrush(accent))
        {
            graphics.DrawString(glyph, glyphFont, glyphBrush, new PointF(53, 53));
        }

        return bitmap;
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

        var card = new Panel
        {
            Width = 410,
            Height = 214,
            Margin = new Padding(7),
            BackColor = Color.FromArgb(24, 27, 42),
            Padding = new Padding(14)
        };

        var projectIcon = new PictureBox
        {
            Location = new Point(14, 14),
            Size = new Size(70, 70),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.FromArgb(35, 39, 58),
            Image = CreateProjectPlaceholder(title, projectType, projectId)
        };
        projectIcon.Disposed += (_, _) =>
        {
            projectIcon.Image?.Dispose();
            projectIcon.Image = null;
        };
        icon = projectIcon;

        var source = new Label
        {
            Text = "MODRINTH",
            AutoSize = true,
            Location = new Point(96, 15),
            ForeColor = Color.FromArgb(78, 220, 151),
            Font = new Font("Segoe UI Semibold", 8, FontStyle.Bold)
        };
        var name = new Label
        {
            Text = title,
            Location = new Point(96, 34),
            Size = new Size(292, 28),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold),
            AutoEllipsis = true
        };
        var by = new Label
        {
            Text = "Автор: " + author,
            Location = new Point(96, 62),
            Size = new Size(292, 20),
            ForeColor = Color.FromArgb(148, 160, 184),
            AutoEllipsis = true
        };
        var desc = new Label
        {
            Text = description,
            Location = new Point(14, 93),
            Size = new Size(382, 43),
            ForeColor = Color.FromArgb(202, 208, 222),
            AutoEllipsis = true
        };
        var stats = new Label
        {
            Text = "↓ " + downloads + "    ★ " + follows,
            Location = new Point(14, 145),
            Size = new Size(180, 24),
            ForeColor = Color.FromArgb(143, 157, 181),
            Font = new Font("Segoe UI", 8.5f)
        };

        var canInstallHere = projectType is "mod" or "resourcepack" or "shader" or "datapack" or "modpack";
        var action = new Button
        {
            Text = projectType == "modpack" ? "Установить сборку" : canInstallHere ? "Установить" : "Открыть",
            Location = new Point(270, 143),
            Size = new Size(126, 38),
            Tag = projectId,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(92, 48, 224),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold)
        };
        action.FlatAppearance.BorderSize = 0;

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

        card.Controls.AddRange(new Control[] { icon, source, name, by, desc, stats, action });
        return card;
    }


    Panel CreateCurseForgeProjectCard(JsonObject project, bool modpack, out PictureBox icon)
    {
        var modId = int.TryParse(project["id"]?.ToString(), out var parsedId) ? parsedId : 0;
        var title = project["name"]?.ToString() ?? "Без названия";
        var description = project["summary"]?.ToString() ?? "Описание отсутствует";
        var author = project["authors"]?.AsArray().FirstOrDefault()?["name"]?.ToString() ?? "Автор не указан";
        var downloads = long.TryParse(project["downloadCount"]?.ToString(), out var count) ? count.ToString("N0") : "—";
        var logoUrl = project["logo"]?["url"]?.ToString();

        var card = new Panel
        {
            Width = 410,
            Height = 214,
            Margin = new Padding(7),
            BackColor = Color.FromArgb(24, 27, 42),
            Padding = new Padding(14)
        };

        var picture = new PictureBox
        {
            Location = new Point(14, 14),
            Size = new Size(70, 70),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.FromArgb(35, 39, 58),
            Image = CreateProjectPlaceholder(title, modpack ? "modpack" : "mod", "curseforge:" + modId)
        };
        picture.Disposed += (_, _) =>
        {
            picture.Image?.Dispose();
            picture.Image = null;
        };
        icon = picture;

        var source = new Label
        {
            Text = "CURSEFORGE",
            AutoSize = true,
            Location = new Point(96, 15),
            ForeColor = Color.FromArgb(243, 164, 76),
            Font = new Font("Segoe UI Semibold", 8, FontStyle.Bold)
        };
        var name = new Label
        {
            Text = title,
            Location = new Point(96, 34),
            Size = new Size(292, 28),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold),
            AutoEllipsis = true
        };
        var by = new Label
        {
            Text = "Автор: " + author,
            Location = new Point(96, 62),
            Size = new Size(292, 20),
            ForeColor = Color.FromArgb(148, 160, 184),
            AutoEllipsis = true
        };
        var desc = new Label
        {
            Text = description,
            Location = new Point(14, 93),
            Size = new Size(382, 43),
            ForeColor = Color.FromArgb(202, 208, 222),
            AutoEllipsis = true
        };
        var stats = new Label
        {
            Text = "↓ " + downloads + " загрузок",
            Location = new Point(14, 145),
            Size = new Size(205, 24),
            ForeColor = Color.FromArgb(143, 157, 181),
            Font = new Font("Segoe UI", 8.5f)
        };
        var action = new Button
        {
            Text = modpack ? "Установить сборку" : "Установить мод",
            Location = new Point(252, 143),
            Size = new Size(144, 38),
            Tag = modId,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(92, 48, 224),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 9.2f, FontStyle.Bold),
            Enabled = modId > 0
        };
        action.FlatAppearance.BorderSize = 0;
        if (modpack)
            action.Click += async (_, _) => await DownloadAndImportCurseForgePackAsync(modId, title);
        else
            action.Click += async (_, _) => await DownloadCurseForgeModAsync(modId, title);

        card.Controls.AddRange(new Control[] { picture, source, name, by, desc, stats, action });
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
        modFeedLoading = true;
        try
        {
            status.Text = modFeedOffset == 0 ? "Загружаю моды Modrinth…" : "Загружаю ещё моды…";
            var loaderFacet = settings.ModLoader switch
            {
                "forge" => "categories:forge",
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

            if (reset) DisposeChildControls(modCards);

            using var gate = new SemaphoreSlim(4);
            var iconTasks = new List<Task>();
            foreach (var hit in hits)
            {
                var card = CreateProjectCard(hit!, out var picture, "mod");
                modCards.Controls.Add(card);
                iconTasks.Add(LoadProjectIconAsync(picture, hit?["icon_url"]?.ToString(), gate, hit?["project_id"]?.ToString()));
            }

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

            if (reset) DisposeChildControls(modCards);
            using var gate = new SemaphoreSlim(4);
            var iconTasks = new List<Task>();
            foreach (var node in hits)
            {
                if (node is not JsonObject project) continue;
                var card = CreateCurseForgeProjectCard(project, modpack: false, out var picture);
                modCards.Controls.Add(card);
                iconTasks.Add(LoadCurseForgeIconAsync(picture, project["logo"]?["url"]?.ToString(), project["screenshots"] as JsonArray, project["id"]?.ToString() ?? "unknown", gate));
            }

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
        try
        {
            SaveSettings();
            ResolveActiveInstance();
            if (settings.ModLoader == "vanilla")
                throw new InvalidOperationException("Для установки модов выбери Fabric, Forge, NeoForge или Quilt.");

            var apiKey = RequireCurseForgeApiKey();
            var game = version.SelectedItem?.ToString() ?? settings.LastVersion;
            var modsDirectory = Path.Combine(settings.GameDirectory, "mods");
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
                    apiKey, item.ModId, game, settings.ModLoader, ".jar");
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

            var plannedDownloads = new List<(string FileName, long Length, string Sha1, Uri Url, string Title)>();
            var plannedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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

                if (File.Exists(Path.Combine(modsDirectory, fileName)))
                {
                    WriteLog("Файл уже существует, не перезаписываю: " + fileName);
                    continue;
                }

                if (!plannedNames.Add(fileName))
                    throw new InvalidDataException(
                        "Два файла CurseForge в этом наборе имеют одинаковое имя: " + fileName);

                var length = long.TryParse(item.File["fileLength"]?.ToString(), out var size) ? size : 0;
                var sha1 = ReadCurseForgeSha1(item.File);
                var fileId = int.TryParse(item.File["id"]?.ToString(), out var parsedFileId) ? parsedFileId : 0;
                if (length is <= 0 or > 250L * 1024 * 1024 || fileId <= 0)
                    throw new InvalidDataException("У файла CurseForge некорректный размер или ID.");

                var downloadUri = await curseForgeApi.GetDownloadUrlAsync(apiKey, item.ModId, fileId);
                plannedDownloads.Add((fileName, length, sha1, downloadUri, item.Title));
            }

            if (plannedDownloads.Count == 0)
            {
                status.Text = "Все выбранные файлы CurseForge уже находятся в папке mods.";
                return;
            }

            var summary = string.Join(
                Environment.NewLine,
                plannedDownloads.Select(item => "• " + item.Title + " — " + item.FileName));

            var approval = MessageBox.Show(
                "Будут установлены файлы CurseForge:" + Environment.NewLine + summary +
                Environment.NewLine + Environment.NewLine +
                "Minecraft: " + game + "\nЗагрузчик: " + settings.ModLoader +
                "\nПроверка файлов: SHA-1 из официального API." +
                "\nСначала все файлы будут проверены во временной папке; затем перенесены в mods." +
                "\nПапка: активный изолированный экземпляр." +
                "\n\nПродолжить?",
                "Установка мода CurseForge",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (approval != DialogResult.Yes) return;

            Directory.CreateDirectory(modsDirectory);
            stagingDirectory = Path.Combine(
                settings.GameDirectory,
                ".novacraft-curseforge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDirectory);

            SetBusy(true, "Загружаю и проверяю файлы CurseForge…");
            var completed = 0;
            foreach (var item in plannedDownloads)
            {
                status.Text = $"Проверяю CurseForge: {completed + 1}/{plannedDownloads.Count} — {item.FileName}";
                await CurseForgePackService.DownloadFileAsync(
                    curseForgeDownloadHttp,
                    apiKey,
                    item.Url,
                    stagingDirectory,
                    item.FileName,
                    item.Length,
                    item.Sha1);
                completed++;
            }

            // Commit the verified set only after every download is present and has a matching SHA-1.
            // If a move fails, remove only the JARs created by this operation.
            var committedFiles = new List<string>();
            try
            {
                foreach (var item in plannedDownloads)
                {
                    var stagedPath = Path.Combine(stagingDirectory, item.FileName);
                    var destination = Path.Combine(modsDirectory, item.FileName);
                    File.Move(stagedPath, destination, overwrite: false);
                    committedFiles.Add(destination);
                }
            }
            catch
            {
                foreach (var path in committedFiles)
                {
                    try
                    {
                        if (File.Exists(path))
                            File.Delete(path);
                    }
                    catch (Exception rollbackError)
                    {
                        WriteLog("Не удалось откатить CurseForge JAR " + Path.GetFileName(path) + ": " + rollbackError.Message);
                    }
                }
                throw;
            }

            foreach (var item in plannedDownloads)
                WriteLog("Установлен и проверен CurseForge JAR: " + item.FileName);

            status.Text = "Все файлы CurseForge и обязательные зависимости установлены.";
        }
        catch (Exception ex)
        {
            Fail("Не удалось установить мод CurseForge", ex);
        }
        finally
        {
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
        if (navigationPages.Count < 2)
            return;

        var tabs = navigationPages[1].Controls.Find("HubTabs", true)
            .OfType<TabControl>()
            .FirstOrDefault();
        if (tabs is null)
            return;

        var oldPage = tabs.TabPages.Cast<TabPage>()
            .FirstOrDefault(page => page.Text == "Мои сборки");
        if (oldPage is null || oldPage.Tag is Func<TabPage>)
            return;

        var index = tabs.TabPages.IndexOf(oldPage);
        var wasSelected = tabs.SelectedIndex == index;
        var replacement = BuildsPage();
        replacement.Text = oldPage.Text;
        replacement.Dock = DockStyle.Fill;

        tabs.TabPages.RemoveAt(index);
        oldPage.Dispose();
        tabs.TabPages.Insert(index, replacement);
        if (wasSelected)
            tabs.SelectedIndex = index;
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
                "Точная версия загрузчика этой сборки не записана. Сначала установи и запусти её из NovaCraft, чтобы сохранить точную версию.");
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
        var projectId = selectedModProject;
        if (string.IsNullOrWhiteSpace(projectId))
            return;

        var projectTitle = selectedModTitle ?? projectId;
        try
        {
            SaveSettings();
            var activeInstance = ResolveActiveInstance();

            var loader = settings.ModLoader.Trim().ToLowerInvariant();
            if (loader == "vanilla")
                throw new InvalidOperationException("Для установки модов выбери Fabric, Forge, NeoForge или Quilt.");

            var game = version.SelectedItem?.ToString()
                ?? throw new InvalidOperationException("Сначала выбери версию Minecraft.");
            var modsDirectory = Path.Combine(settings.GameDirectory, "mods");

            SetBusy(true, "Подбираю совместимую версию и проверяю зависимости...");
            var selectedVersion = await ModrinthDependencyResolver.GetBestCompatibleProjectVersionAsync(
                http,
                projectId,
                game,
                loader,
                CancellationToken.None);

            var plan = await ModrinthModInstaller.PrepareAsync(
                http,
                projectId,
                selectedVersion,
                game,
                loader,
                modsDirectory,
                CancellationToken.None);

            var resolution = plan.Resolution;
            if (resolution.UnresolvedRequired.Count > 0)
            {
                var unresolved = string.Join(
                    Environment.NewLine,
                    resolution.UnresolvedRequired.Select(item =>
                        "- " + (item.FileName ?? item.ProjectId) + ": " + item.Reason));
                throw new InvalidOperationException(
                    "Нельзя безопасно установить мод: не разрешены обязательные зависимости." +
                    Environment.NewLine + unresolved);
            }

            if (resolution.RequiredFiles.Count == 0 && resolution.OptionalFiles.Count == 0)
            {
                status.Text = "Мод и все его зависимости уже установлены.";
                WriteLog("Modrinth: пропуск повторной установки — " + projectId);
                return;
            }

            var message = new StringBuilder();
            message.AppendLine("Проект: " + projectTitle);
            message.AppendLine("Экземпляр: " + activeInstance.Name);
            message.AppendLine("Minecraft: " + game);
            message.AppendLine("Загрузчик: " + loader);
            message.AppendLine("Папка модов: " + modsDirectory);
            message.AppendLine();
            message.AppendLine("Обязательные файлы:");

            if (resolution.RequiredFiles.Count == 0)
                message.AppendLine("- Все обязательные файлы уже установлены.");

            foreach (var file in resolution.RequiredFiles)
            {
                var role = file.InstalledAsDependency ? "обязательная зависимость" : "выбранный мод";
                message.AppendLine("- " + file.FileName + " (" + file.VersionNumber + "; " + role + ")");
            }

            if (resolution.OptionalFiles.Count > 0)
            {
                message.AppendLine();
                message.AppendLine("Необязательные файлы:");
                foreach (var file in resolution.OptionalFiles)
                    message.AppendLine("- " + file.FileName + " (" + file.VersionNumber + ")");
            }

            if (resolution.IncompatibleDependencies.Count > 0)
            {
                message.AppendLine();
                message.AppendLine("Несовместимые зависимости:");
                foreach (var dependency in resolution.IncompatibleDependencies)
                    message.AppendLine("- " + dependency);
            }

            if (resolution.UnresolvedOptional.Count > 0)
            {
                message.AppendLine();
                message.AppendLine(
                    "Не удалось подобрать необязательных зависимостей: " +
                    resolution.UnresolvedOptional.Count + ". Они будут пропущены.");
            }

            if (resolution.EmbeddedDependenciesSkipped > 0)
            {
                message.AppendLine();
                message.AppendLine(
                    "Пропущено уже встроенных зависимостей: " +
                    resolution.EmbeddedDependenciesSkipped + ".");
            }

            message.AppendLine();
            message.AppendLine("Все JAR проверяются по SHA-512.");
            message.AppendLine("Сначала файлы загружаются во временную папку. В mods они попадут только после проверки всего набора.");
            message.AppendLine("Существующие файлы не будут автоматически перезаписаны.");
            message.AppendLine();

            if (resolution.OptionalFiles.Count > 0)
            {
                message.AppendLine("Да — установить обязательные и необязательные файлы.");
                message.AppendLine("Нет — установить только обязательные файлы.");
                message.Append("Отмена — ничего не устанавливать.");
            }
            else
            {
                message.Append("Продолжить установку обязательных файлов?");
            }

            SetBusy(false);
            var approval = MessageBox.Show(
                message.ToString(),
                "Установка Modrinth и зависимостей",
                resolution.OptionalFiles.Count > 0
                    ? MessageBoxButtons.YesNoCancel
                    : MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (resolution.OptionalFiles.Count > 0 && approval == DialogResult.Cancel)
                return;
            if (resolution.OptionalFiles.Count == 0 && approval != DialogResult.Yes)
                return;

            var includeOptional = resolution.OptionalFiles.Count > 0 && approval == DialogResult.Yes;
            SetBusy(true, "Загружаю и проверяю файлы Modrinth...");

            var progress = new Progress<ModrinthModInstallProgress>(item =>
            {
                status.Text = "Загружено " + item.CompletedFiles + " из " + item.TotalFiles +
                    ": " + item.FileName + " (" + Math.Round(item.FileProgress * 100) + "%)";
            });

            var result = await ModrinthModInstaller.InstallAsync(
                http,
                plan,
                includeOptional,
                progress,
                CancellationToken.None);

            var skippedOptional = includeOptional ? 0 : resolution.OptionalFiles.Count;
            status.Text = result.InstalledFiles == 0
                ? "Все выбранные файлы уже установлены."
                : "Установлено файлов: " + result.InstalledFiles +
                  (skippedOptional > 0 ? "; пропущено необязательных: " + skippedOptional : "");

            WriteLog(
                "Modrinth install: project=" + projectId +
                ", instance=" + activeInstance.Id +
                ", installed=" + result.InstalledFiles +
                ", already=" + result.AlreadyInstalledFiles +
                ", optionalSkipped=" + skippedOptional);

            if (!string.IsNullOrWhiteSpace(result.CleanupWarning))
            {
                WriteLog(result.CleanupWarning);
                MessageBox.Show(
                    result.CleanupWarning,
                    "Предупреждение очистки",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            Fail("Не удалось установить мод и зависимости Modrinth", ex);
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
        var activeProfile = settings.OfflineProfiles?.FirstOrDefault(x => x.Id == settings.ActiveProfileId);
        if (activeProfile == null)
            throw new InvalidOperationException("Активный профиль не найден.");
        var nicknameValidation = NickValidator.Validate(activeProfile.Username);
        if (!nicknameValidation.ok)
            throw new InvalidOperationException(nicknameValidation.error);
        settings.Username = activeProfile.Username;
        settings.MaximumRamMb = (int)ram.Value;
        settings.FpsBoost = boost.Checked;
        var requestedGameDirectory = Path.GetFullPath(gameDir.Text.Trim());
        if (!string.IsNullOrWhiteSpace(settings.ActiveBuildId))
        {
            var currentBuildStore = new BuildProfileStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NovaCraft", "builds.json"));
            var currentBuild = currentBuildStore.Load().FirstOrDefault(x =>
                string.Equals(x.Id, settings.ActiveBuildId, StringComparison.OrdinalIgnoreCase));
            if (currentBuild is not null &&
                !string.IsNullOrWhiteSpace(currentBuild.GameDirectory) &&
                !string.Equals(
                    Path.GetFullPath(currentBuild.GameDirectory),
                    requestedGameDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                // An explicit folder change detaches the old build selection.
                settings.ActiveBuildId = "";
            }
        }
        settings.GameDirectory = requestedGameDirectory;
        settings.LastVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
        settings.ModLoader = gameLoader.SelectedItem?.ToString() switch { "Forge" => "forge", "NeoForge" => "neoforge", "Quilt" => "quilt", "Vanilla" => "vanilla", _ => "fabric" };
        settings.ScreenWidth = (int)(widthInput?.Value ?? settings.ScreenWidth);
        settings.ScreenHeight = (int)(heightInput?.Value ?? settings.ScreenHeight);
        settings.FullScreen = fullScreenInput?.Checked ?? settings.FullScreen;
        settings.CloseAfterLaunch = closeAfterLaunchInput?.Checked ?? settings.CloseAfterLaunch;
        settings.AutoRepair = autoRepairInput?.Checked ?? settings.AutoRepair;
        settings.ExtraJvmArguments = jvmArgsInput?.Text.Trim() ?? settings.ExtraJvmArguments;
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

    MinecraftPath GetMinecraftPath()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft");
        var store = new InstanceStore(root);
        return store.CreateMinecraftPath(ResolveActiveInstance());
    }

    MinecraftLauncher GetLauncher()
    {
        if (launcher != null) return launcher;
        launcher = new MinecraftLauncher(GetMinecraftPath());
        return launcher;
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

            var availableMb = (int)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024 / 1024);
            var safeLimit = Math.Clamp((int)(availableMb * 0.55), 1024, 8192);
            if (settings.MaximumRamMb > safeLimit)
            {
                settings.MaximumRamMb = safeLimit;
                ram.Value = Math.Clamp(safeLimit, (int)ram.Minimum, (int)ram.Maximum);
                notes.Add("Лимит памяти уменьшен до безопасного значения для доступной памяти.");
            }
            else notes.Add("Лимит памяти выглядит допустимым.");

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
        MessageBox.Show(FriendlyError(ex), "NovaCraft — проблема", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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

static class SettingsService
{
    static readonly string PathName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCraft", "settings.json");

    public static LauncherSettings Load()
    {
        if (!File.Exists(PathName)) return new LauncherSettings();
        try
        {
            var loaded = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(PathName)) ?? new LauncherSettings();
            loaded.SchemaVersion = Math.Max(loaded.SchemaVersion, 2);
            if (string.IsNullOrWhiteSpace(loaded.GameDirectory))
                loaded.GameDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCraft", "minecraft");
            loaded.MaximumRamMb = Math.Clamp(loaded.MaximumRamMb, 1024, 8192);
            loaded.ScreenWidth = Math.Clamp(loaded.ScreenWidth, 800, 3840);
            loaded.ScreenHeight = Math.Clamp(loaded.ScreenHeight, 600, 2160);
            if (loaded.ModLoader is not ("vanilla" or "fabric" or "forge" or "quilt" or "neoforge"))
                loaded.ModLoader = "fabric";
            if (string.IsNullOrWhiteSpace(loaded.Username))
                loaded.Username = "NovaPlayer";
            loaded.SavedBuilds ??= new List<string>();
            loaded.OfflineProfiles ??= new List<OfflineProfile>();
            if (loaded.OfflineProfiles.Count == 0)
            {
                var profileName = string.IsNullOrWhiteSpace(loaded.Username) ? "NovaPlayer" : loaded.Username;
                loaded.OfflineProfiles.Add(new OfflineProfile { Username = profileName, Uuid = OfflineProfileRules.OfflineUuid(profileName) });
            }
            if (string.IsNullOrWhiteSpace(loaded.ActiveProfileId) || !loaded.OfflineProfiles.Any(x => x.Id == loaded.ActiveProfileId))
                loaded.ActiveProfileId = loaded.OfflineProfiles[0].Id;
            loaded.Username = loaded.OfflineProfiles.First(x => x.Id == loaded.ActiveProfileId).Username;
            var profilesChanged = false;
            foreach (var profile in loaded.OfflineProfiles)
            {
                if (profile.LegacyUuidDecisionMade)
                    continue;

                var canonicalUuid = OfflineProfileRules.OfflineUuid(profile.Username);
                if (!OfflineProfileRules.IsLegacyOrInvalidUuid(profile.Username, profile.Uuid))
                {
                    profile.LegacyUuidDecisionMade = true;
                    profilesChanged = true;
                    continue;
                }

                var oldUuid = profile.Uuid;
                if (Guid.TryParse(oldUuid, out _))
                {
                    var choice = MessageBox.Show(
                        "У профиля «" + profile.Username + "» найден старый или некорректный офлайн-UUID.\n\n" +
                        "Старый UUID: " + oldUuid + "\n" +
                        "Корректный UUID Minecraft: " + canonicalUuid + "\n\n" +
                        "Да — оставить старый UUID для доступа к прежним данным на серверах, где он использовался.\n" +
                        "Нет — перейти на UUID, рассчитанный по алгоритму Minecraft. Старое значение всё равно останется сохранено.",
                        "Миграция UUID профиля",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);

                    profile.LegacyUuid = oldUuid!;
                    profile.Uuid = choice == DialogResult.Yes ? oldUuid! : canonicalUuid;
                }
                else
                {
                    profile.Uuid = canonicalUuid;
                }

                profile.LegacyUuidDecisionMade = true;
                profilesChanged = true;
            }

            if (profilesChanged)
                Save(loaded);

            return loaded;
        }
        catch (Exception ex)
        {
            var backupMessage = "Не удалось сохранить резервную копию.";
            try
            {
                var backup = PathName + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(PathName, backup, false);
                backupMessage = "Повреждённый файл сохранён как " + backup;
            }
            catch { }
            MessageBox.Show("Файл настроек повреждён или имеет неверный формат. NovaCraft запустится с настройками по умолчанию.\n" + backupMessage + "\n\nПричина: " + ex.Message,
                "Восстановление настроек", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return new LauncherSettings();
        }
    }

    public static void Save(LauncherSettings s)
    {
        var directory = Path.GetDirectoryName(PathName)!;
        Directory.CreateDirectory(directory);
        var temporary = PathName + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, PathName, true);
    }
}
