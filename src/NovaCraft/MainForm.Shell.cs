using System.Drawing.Drawing2D;

namespace NovaCraft;

internal sealed partial class MainForm
{
    private Label? shellPageTitle;
    private Label? shellPageSubtitle;
    private Label? shellProfileSummary;
    private Label? shellProviderSummary;
    private ComboBox? shellQuickJump;
    private static Bitmap? shellBannerArt;

    private readonly record struct ShellRoute(string Label, int Section, int Tab);

    private static readonly (string Title, string Subtitle)[] ShellPageMetadata =
    {
        ("Главная", "Быстрый запуск, последние действия и состояние игрового окружения."),
        ("Сборки", "Изолированные игровые профили, версии Minecraft, загрузчики и параметры запуска."),
        ("Каталог модов", "Modrinth и CurseForge: популярные проекты, новые публикации и настоящие иконки."),
        ("Профили и скины", "Офлайн-профили, UUID и локальные образы игроков."),
        ("Инструменты", "Java, производительность, серверы, музыка, новости и диагностика."),
        ("Настройки", "Папки игры, память, источники контента и параметры запуска.")
    };

    private static readonly ShellRoute[] ShellRoutes =
    {
        new("Главная", 0, -1),
        new("Сборки", 1, -1),
        new("Версии Minecraft", 2, 0),
        new("Моды", 2, 1),
        new("Ресурспаки", 2, 2),
        new("Шейдеры", 2, 3),
        new("Датапаки", 2, 4),
        new("Модпаки", 2, 5),
        new("Профили и скины", 3, -1),
        new("Диагностика", 4, 0),
        new("Java", 4, 1),
        new("Журнал", 4, 2),
        new("Производительность", 4, 3),
        new("Серверы", 4, 4),
        new("Музыка", 4, 5),
        new("Новости", 4, 6),
        new("Настройки", 5, -1)
    };

    private void BuildPremiumUi()
    {
        SuspendLayout();
        Text = "NovaCraft — Minecraft Java Launcher";
        Width = 1480;
        Height = 940;
        MinimumSize = new Size(1080, 720);
        BackColor = Color.FromArgb(8, 11, 20);
        ForeColor = Color.FromArgb(239, 243, 251);
        Font = new Font("Segoe UI", 9.5f);
        KeyPreview = true;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            BackColor = BackColor,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 254));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 184));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));

        var sidebar = BuildShellSidebar();
        root.Controls.Add(sidebar, 0, 0);
        root.SetRowSpan(sidebar, 3);
        root.Controls.Add(BuildShellHeader(), 1, 0);
        root.Controls.Add(BuildShellContent(), 1, 1);
        root.Controls.Add(BuildShellFooter(), 1, 2);
        Controls.Add(root);

        RefreshShellProfileSummary();
        RefreshShellProviderSummary();
        ApplyDarkTheme(this);
        ShowNavigationPage(0);

        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.K)
            {
                shellQuickJump?.Focus();
                if (shellQuickJump is not null)
                    shellQuickJump.DroppedDown = true;
                e.Handled = true;
            }
        };
        ResumeLayout(true);
    }

    private Control BuildShellHeader()
    {
        var header = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(13, 18, 34),
            Margin = Padding.Empty,
            Padding = new Padding(28, 15, 24, 15)
        };
        header.Paint += (_, e) =>
        {
            e.Graphics.DrawImage(GetShellBannerArt(), header.ClientRectangle);
            using var shade = new LinearGradientBrush(
                new Rectangle(0, 0, Math.Max(1, header.Width), Math.Max(1, header.Height)),
                Color.FromArgb(218, 7, 11, 24),
                Color.FromArgb(16, 7, 11, 24),
                0f);
            e.Graphics.FillRectangle(shade, header.ClientRectangle);
            using var line = new Pen(Color.FromArgb(70, 112, 133, 199));
            e.Graphics.DrawLine(line, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 385));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));

        void LayoutHeaderColumns()
        {
            var availableWidth = layout.ClientSize.Width;
            if (availableWidth < 650)
                return;

            var titleWidth = Math.Clamp((int)(availableWidth * 0.34f), 280, 385);
            var actionsWidth = Math.Clamp((int)(availableWidth * 0.31f), 320, 330);
            layout.ColumnStyles[0].Width = titleWidth;
            layout.ColumnStyles[2].Width = actionsWidth;
        }

        layout.SizeChanged += (_, _) => LayoutHeaderColumns();

        var titleStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = new Padding(0, 5, 0, 0)
        };
        titleStack.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        titleStack.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        titleStack.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        titleStack.Controls.Add(new Label
        {
            Text = "NOVACRAFT  /  MINECRAFT JAVA",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(161, 180, 223),
            Font = new Font("Segoe UI Semibold", 8.1f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.Transparent
        }, 0, 0);

        shellPageTitle = new Label
        {
            Text = ShellPageMetadata[0].Title,
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 24, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.Transparent,
            AutoEllipsis = true
        };
        shellPageSubtitle = new Label
        {
            Text = ShellPageMetadata[0].Subtitle,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(219, 225, 241),
            Font = new Font("Segoe UI", 9.2f),
            TextAlign = ContentAlignment.TopLeft,
            BackColor = Color.Transparent,
            AutoEllipsis = true
        };
        titleStack.Controls.Add(shellPageTitle, 0, 1);
        titleStack.Controls.Add(shellPageSubtitle, 0, 2);

        var commandPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = new Padding(12, 28, 10, 0),
            Padding = Padding.Empty
        };
        commandPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        commandPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        commandPanel.Controls.Add(new Label
        {
            Text = "БЫСТРЫЙ ПЕРЕХОД  ·  CTRL + K",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(175, 188, 216),
            Font = new Font("Segoe UI Semibold", 7.5f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.Transparent
        }, 0, 0);

        var quickJump = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDown,
            AutoCompleteMode = AutoCompleteMode.SuggestAppend,
            AutoCompleteSource = AutoCompleteSource.ListItems,
            BackColor = Color.FromArgb(27, 34, 53),
            ForeColor = Color.FromArgb(239, 243, 251),
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 9.2f),
            IntegralHeight = false,
            DropDownHeight = 320,
            Margin = Padding.Empty
        };
        quickJump.Items.AddRange(ShellRoutes.Select(x => (object)x.Label).ToArray());
        shellQuickJump = quickJump;

        void NavigateFromSearch()
        {
            var query = quickJump.Text.Trim();
            if (query.Length == 0) return;
            var index = Array.FindIndex(
                ShellRoutes,
                route => string.Equals(route.Label, query, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                index = Array.FindIndex(
                    ShellRoutes,
                    route => route.Label.StartsWith(query, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                quickJump.DroppedDown = true;
                return;
            }
            NavigateToShellRoute(ShellRoutes[index]);
            quickJump.SelectedIndex = -1;
            quickJump.Text = string.Empty;
        }

        quickJump.SelectionChangeCommitted += (_, _) => NavigateFromSearch();
        quickJump.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            NavigateFromSearch();
            e.Handled = true;
            e.SuppressKeyPress = true;
        };
        commandPanel.Controls.Add(quickJump, 0, 1);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 48, 0, 0),
            Margin = Padding.Empty
        };
        var activeProfile = settings.OfflineProfiles
            .FirstOrDefault(profile => profile.Id == settings.ActiveProfileId);
        profileHeaderButton = CreateShellButton(
            "Профиль · " + (activeProfile?.Username ?? settings.Username),
            "profile", 166, 42,
            Color.FromArgb(34, 43, 66), Color.White);
        profileHeaderButton.Margin = new Padding(8, 0, 0, 0);
        profileHeaderButton.Click += (_, _) => ShowNavigationPage(3);

        play.Text = "Играть";
        play.Size = new Size(124, 42);
        play.Image = CreateShellIconBitmap("play", Color.White, 19);
        play.ImageAlign = ContentAlignment.MiddleLeft;
        play.TextImageRelation = TextImageRelation.ImageBeforeText;
        play.Padding = new Padding(17, 0, 10, 0);
        play.FlatStyle = FlatStyle.Flat;
        play.FlatAppearance.BorderSize = 0;
        play.BackColor = Color.FromArgb(117, 89, 237);
        play.ForeColor = Color.White;
        play.Font = new Font("Segoe UI Semibold", 9.7f, FontStyle.Bold);
        play.Cursor = Cursors.Hand;
        play.Margin = new Padding(8, 0, 0, 0);
        play.Click += async (_, _) => await LaunchAsync();

        actions.Controls.Add(profileHeaderButton);
        actions.Controls.Add(play);
        LayoutHeaderColumns();
        layout.Controls.Add(titleStack, 0, 0);
        layout.Controls.Add(commandPanel, 1, 0);
        layout.Controls.Add(actions, 2, 0);
        header.Controls.Add(layout);
        return header;
    }

    private Control BuildShellSidebar()
    {
        var sidebar = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(10, 14, 25),
            Padding = new Padding(13, 14, 13, 12),
            Margin = Padding.Empty
        };
        sidebar.Paint += (_, e) =>
        {
            using var border = new Pen(Color.FromArgb(42, 53, 77));
            e.Graphics.DrawLine(border, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 116));

        var brand = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = Padding.Empty };
        var mark = CreateBrandMark();
        mark.Location = new Point(1, 8);
        brand.Controls.Add(mark);
        brand.Controls.Add(new Label
        {
            Text = "NovaCraft",
            AutoSize = true,
            Location = new Point(57, 8),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 18.5f, FontStyle.Bold)
        });
        brand.Controls.Add(new Label
        {
            Text = "JAVA LAUNCHER",
            AutoSize = true,
            Location = new Point(60, 39),
            ForeColor = Color.FromArgb(126, 145, 181),
            Font = new Font("Segoe UI Semibold", 7.5f, FontStyle.Bold)
        });

        var sectionLabel = new Label
        {
            Text = "РАБОЧЕЕ ПРОСТРАНСТВО",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(112, 128, 158),
            Font = new Font("Segoe UI Semibold", 7.5f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 0, 0),
            BackColor = Color.Transparent
        };
        var navigation = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 5, 0, 4),
            Margin = Padding.Empty
        };
        var pages = new (string Name, string Icon, Func<TabPage> Factory)[]
        {
            ("Главная", "home", HomePage),
            ("Сборки", "builds", BuildsPage),
            ("Каталог", "catalog", CatalogHubPage),
            ("Профили и скины", "profile", AccountPage),
            ("Инструменты", "tools", DiagnosticsHubPage),
            ("Настройки", "settings", SystemHubPage)
        };

        navigationPages.Clear();
        navigationFactories.Clear();
        navigationInitialized.Clear();
        navigationButtons.Clear();
        pageHost.TabPages.Clear();
        pageHost.Dock = DockStyle.Fill;
        pageHost.Margin = Padding.Empty;
        pageHost.Padding = new Point(0, 0);
        pageHost.BackColor = Color.FromArgb(12, 16, 27);

        foreach (var item in pages)
        {
            var placeholder = new TabPage(item.Name)
            {
                BackColor = Color.FromArgb(12, 16, 27),
                Padding = new Padding(8),
                Margin = Padding.Empty
            };
            navigationFactories.Add(item.Factory);
            navigationInitialized.Add(false);
            navigationPages.Add(placeholder);
            pageHost.TabPages.Add(placeholder);

            var button = new Button
            {
                Text = item.Name,
                Width = 224,
                Height = 53,
                Margin = new Padding(0, 3, 0, 5),
                TextAlign = ContentAlignment.MiddleLeft,
                Image = CreateShellIconBitmap(item.Icon, Color.FromArgb(174, 190, 219), 24),
                ImageAlign = ContentAlignment.MiddleLeft,
                TextImageRelation = TextImageRelation.ImageBeforeText,
                Padding = new Padding(16, 0, 8, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(10, 14, 25),
                ForeColor = Color.FromArgb(188, 199, 218),
                Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                AccessibleName = item.Name,
                AccessibleDescription = item.Icon,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(28, 34, 53);
            var index = navigationPages.Count - 1;
            button.Paint += (_, e) =>
            {
                if (pageHost.SelectedIndex != index)
                    return;

                using var indicator = new SolidBrush(Color.FromArgb(168, 139, 255));
                e.Graphics.FillRectangle(
                    indicator,
                    new Rectangle(4, 11, 3, Math.Max(12, button.ClientSize.Height - 22)));
            };
            var tooltip = new ToolTip { AutoPopDelay = 5000, InitialDelay = 300, ReshowDelay = 100 };
            tooltip.SetToolTip(button, item.Name);
            button.Click += (_, _) => ShowNavigationPage(index);
            navigationButtons.Add(button);
            navigation.Controls.Add(button);
        }

        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(18, 24, 39),
            Padding = new Padding(10, 9, 10, 8),
            Margin = new Padding(0, 7, 0, 0)
        };
        footer.Paint += (_, e) =>
        {
            using var border = new Pen(Color.FromArgb(49, 63, 92));
            e.Graphics.DrawRectangle(border, 0, 0, Math.Max(0, footer.Width - 1), Math.Max(0, footer.Height - 1));
        };
        var footerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        footerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        footerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        footerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        footerLayout.Controls.Add(new Label
        {
            Text = "АКТИВНЫЙ ПРОФИЛЬ",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(126, 145, 177),
            Font = new Font("Segoe UI Semibold", 7.2f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);
        shellProfileSummary = new Label
        {
            Text = settings.Username,
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        footerLayout.Controls.Add(shellProfileSummary, 0, 1);
        shellProviderSummary = new Label
        {
            Text = "Modrinth · публичный API",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(129, 190, 169),
            Font = new Font("Segoe UI", 7.7f),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        footerLayout.Controls.Add(shellProviderSummary, 0, 2);
        footerLayout.Controls.Add(new Label
        {
            Text = "WINDOWS x64",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(93, 109, 139),
            Font = new Font("Segoe UI Semibold", 7.2f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 3);
        footer.Controls.Add(footerLayout);

        root.Controls.Add(brand, 0, 0);
        root.Controls.Add(sectionLabel, 0, 1);
        root.Controls.Add(navigation, 0, 2);
        root.Controls.Add(footer, 0, 3);
        sidebar.Controls.Add(root);
        return sidebar;
    }

    internal static PremiumSurfacePanel CreatePremiumPageHeader(
        string title,
        string subtitle,
        string iconKey,
        int reservedRightWidth = 0)
    {
        var header = new PremiumSurfacePanel
        {
            Size = new Size(860, 82),
            BackColor = Color.FromArgb(20, 27, 43),
            TopColor = Color.FromArgb(34, 45, 69),
            BottomColor = Color.FromArgb(18, 25, 41),
            OutlineColor = Color.FromArgb(57, 73, 105),
            CornerRadius = 16,
            Padding = new Padding(12),
            Margin = Padding.Empty
        };

        var iconSurface = new PremiumSurfacePanel
        {
            Location = new Point(10, 17),
            Size = new Size(46, 46),
            BackColor = Color.FromArgb(41, 38, 70),
            TopColor = Color.FromArgb(67, 58, 112),
            BottomColor = Color.FromArgb(37, 34, 64),
            OutlineColor = Color.FromArgb(104, 91, 166),
            CornerRadius = 12,
            Padding = new Padding(0),
            Margin = Padding.Empty
        };
        var icon = new PictureBox
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            SizeMode = PictureBoxSizeMode.CenterImage,
            Image = CreateShellIconBitmap(iconKey, Color.FromArgb(216, 207, 255), 25),
            AccessibleName = title
        };
        icon.Disposed += (_, _) =>
        {
            icon.Image?.Dispose();
            icon.Image = null;
        };
        iconSurface.Controls.Add(icon);

        var heading = new Label
        {
            Text = title,
            Location = new Point(68, 10),
            Size = new Size(Math.Max(180, 700 - reservedRightWidth), 32),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 17.5f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = Color.Transparent
        };
        var description = new Label
        {
            Text = subtitle,
            Location = new Point(70, 43),
            Size = new Size(Math.Max(180, 700 - reservedRightWidth), 22),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            ForeColor = Color.FromArgb(180, 194, 219),
            Font = new Font("Segoe UI", 8.8f),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = Color.Transparent
        };

        header.Controls.Add(iconSurface);
        header.Controls.Add(heading);
        header.Controls.Add(description);
        return header;
    }

    private Control BuildShellContent()
    {
        var frame = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(11, 15, 25),
            Padding = new Padding(17, 14, 17, 14),
            Margin = Padding.Empty
        };
        var inner = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(13, 18, 30),
            Padding = new Padding(1),
            Margin = Padding.Empty
        };
        inner.Paint += (_, e) =>
        {
            using var border = new Pen(Color.FromArgb(37, 49, 73));
            e.Graphics.DrawRectangle(border, 0, 0, Math.Max(0, inner.Width - 1), Math.Max(0, inner.Height - 1));
        };
        pageHost.Dock = DockStyle.Fill;
        pageHost.Margin = Padding.Empty;
        pageHost.BackColor = Color.FromArgb(13, 18, 30);
        inner.Controls.Add(pageHost);
        frame.Controls.Add(inner);
        return frame;
    }

    private Control BuildShellFooter()
    {
        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(14, 18, 29),
            Padding = new Padding(17, 0, 18, 0),
            Margin = Padding.Empty
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(40, 53, 78));
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        status.Dock = DockStyle.Fill;
        status.Height = 30;
        status.Text = "Готов к запуску";
        status.ForeColor = Color.FromArgb(179, 192, 215);
        status.BackColor = Color.Transparent;
        status.Font = new Font("Segoe UI", 8.4f);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Padding = new Padding(2, 0, 0, 0);
        footer.Controls.Add(status);
        return footer;
    }

    private void NavigateToShellRoute(ShellRoute route)
    {
        if (route.Section < 0 || route.Section >= navigationPages.Count) return;
        ShowNavigationPage(route.Section);
        if (route.Tab >= 0)
            SelectHubTab(route.Tab);
    }

    private void SelectHubTab(int index)
    {
        if (index < 0 || pageHost.SelectedTab is null) return;
        var tabs = pageHost.SelectedTab.Controls
            .Find("HubTabs", true)
            .OfType<TabControl>()
            .FirstOrDefault();
        if (tabs is not null && index < tabs.TabPages.Count)
            tabs.SelectedIndex = index;
    }

    private void RefreshShellProfileSummary()
    {
        var activeProfile = settings.OfflineProfiles
            .FirstOrDefault(profile => profile.Id == settings.ActiveProfileId);
        var profileName = activeProfile?.Username ?? settings.Username;
        if (shellProfileSummary is { IsDisposed: false })
            shellProfileSummary.Text = profileName;
        if (profileHeaderButton is { IsDisposed: false })
            profileHeaderButton.Text = "Профиль · " + profileName;
    }

    private static string GetHubTabIcon(string caption)
    {
        var name = caption.Trim().ToLowerInvariant();
        if (name.Contains("верс")) return "version";
        if (name.Contains("мод")) return "mods";
        if (name.Contains("ресурс")) return "resourcepack";
        if (name.Contains("шейдер")) return "shader";
        if (name.Contains("датапак")) return "datapack";
        if (name.Contains("сбор")) return "builds";
        if (name.Contains("java")) return "java";
        if (name.Contains("производ")) return "performance";
        if (name.Contains("сервер")) return "server";
        if (name.Contains("музык")) return "music";
        if (name.Contains("новост")) return "news";
        if (name.Contains("журнал")) return "log";
        if (name.Contains("провер") || name.Contains("диагност")) return "diagnostics";
        if (name.Contains("настрой")) return "settings";
        return "catalog";
    }

    private void RefreshShellProviderSummary()
    {
        var cfReady = curseForgeApiKeyStore.HasKey;
        var providerText = cfReady
            ? "Modrinth  ·  CurseForge подключён"
            : "Modrinth подключён  ·  нужен ключ CurseForge";
        if (shellProviderSummary is { IsDisposed: false })
            shellProviderSummary.Text = providerText;
    }

    private static Button CreateShellButton(string text, string icon, int width, int height, Color background, Color foreground)
    {
        var button = new Button
        {
            Text = text,
            Size = new Size(width, height),
            Image = CreateShellIconBitmap(icon, foreground, 19),
            ImageAlign = ContentAlignment.MiddleLeft,
            TextImageRelation = TextImageRelation.ImageBeforeText,
            Padding = new Padding(13, 0, 10, 0),
            FlatStyle = FlatStyle.Flat,
            BackColor = background,
            ForeColor = foreground,
            Font = new Font("Segoe UI Semibold", 9, FontStyle.Bold),
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(75, 89, 122);
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(
            Math.Min(255, background.R + 14),
            Math.Min(255, background.G + 14),
            Math.Min(255, background.B + 17));
        return button;
    }

    internal static Bitmap CreateShellIconBitmap(string key, Color color, int size = 24)
    {
        var bitmap = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Color.Transparent);
        graphics.ScaleTransform(size / 24f, size / 24f);
        DrawShellIcon(graphics, key, color);
        return bitmap;
    }

    private static void DrawShellIcon(Graphics g, string key, Color color)
    {
        using var pen = new Pen(color, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(color);
        switch (key.ToLowerInvariant())
        {
            case "home":
                g.DrawLines(pen, new[] { new PointF(3, 11), new PointF(12, 4), new PointF(21, 11) });
                g.DrawLine(pen, 5, 10, 5, 20); g.DrawLine(pen, 19, 10, 19, 20); g.DrawLine(pen, 5, 20, 19, 20);
                g.DrawRectangle(pen, 10, 14, 4, 6); break;
            case "builds":
                g.DrawPolygon(pen, new[] { new PointF(12, 3), new PointF(21, 8), new PointF(12, 13), new PointF(3, 8) });
                g.DrawLines(pen, new[] { new PointF(3, 12), new PointF(12, 17), new PointF(21, 12) });
                g.DrawLines(pen, new[] { new PointF(3, 16), new PointF(12, 21), new PointF(21, 16) }); break;
            case "catalog":
                g.DrawRectangle(pen, 3, 3, 8, 8); g.DrawRectangle(pen, 13, 3, 8, 8);
                g.DrawRectangle(pen, 3, 13, 8, 8); g.DrawRectangle(pen, 13, 13, 8, 8); break;
            case "profile":
                g.DrawEllipse(pen, 8, 3, 8, 8); g.DrawArc(pen, 3, 12, 18, 12, 190, 160); break;
            case "tools":
                g.DrawArc(pen, 3, 3, 12, 12, 210, 250); g.DrawLine(pen, 12, 12, 20, 20); g.DrawEllipse(pen, 17, 17, 4, 4); break;
            case "settings":
                g.DrawEllipse(pen, 6, 6, 12, 12); g.DrawEllipse(pen, 10, 10, 4, 4);
                for (var i = 0; i < 8; i++) { var a = i * Math.PI / 4; g.DrawLine(pen, 12 + (float)Math.Cos(a) * 8, 12 + (float)Math.Sin(a) * 8, 12 + (float)Math.Cos(a) * 10, 12 + (float)Math.Sin(a) * 10); } break;
            case "version":
                g.DrawPolygon(pen, new[] { new PointF(12, 3), new PointF(21, 8), new PointF(12, 13), new PointF(3, 8) });
                g.DrawLines(pen, new[] { new PointF(3, 8), new PointF(3, 17), new PointF(12, 22), new PointF(21, 17), new PointF(21, 8) });
                g.DrawLine(pen, 12, 13, 12, 22); break;
            case "mods":
                g.DrawRectangle(pen, 3, 4, 8, 8); g.DrawRectangle(pen, 13, 4, 8, 8); g.DrawRectangle(pen, 8, 13, 8, 8); break;
            case "resourcepack":
                g.DrawRectangle(pen, 3, 4, 18, 16); g.DrawLine(pen, 7, 8, 17, 8); g.DrawLine(pen, 7, 12, 17, 12); g.DrawLine(pen, 7, 16, 13, 16); break;
            case "shader":
                g.DrawLines(pen, new[] { new PointF(12, 2), new PointF(14, 9), new PointF(21, 12), new PointF(14, 14), new PointF(12, 22), new PointF(10, 14), new PointF(3, 12), new PointF(10, 9), new PointF(12, 2) }); break;
            case "datapack":
                g.DrawEllipse(pen, 3, 3, 18, 7); g.DrawArc(pen, 3, 6, 18, 7, 0, 180); g.DrawArc(pen, 3, 10, 18, 7, 0, 180); g.DrawLine(pen, 3, 7, 3, 17); g.DrawLine(pen, 21, 7, 21, 17); break;
            case "modpack":
                g.DrawRectangle(pen, 4, 4, 16, 17); g.DrawRectangle(pen, 8, 2, 8, 4); g.DrawLine(pen, 8, 10, 16, 10); g.DrawLine(pen, 8, 14, 16, 14); break;
            case "java":
                g.DrawArc(pen, 5, 8, 14, 10, 0, 180); g.DrawLine(pen, 5, 13, 19, 13); g.DrawArc(pen, 11, 2, 6, 7, 240, 200); g.DrawLine(pen, 4, 20, 20, 20); break;
            case "performance":
                g.DrawArc(pen, 3, 4, 18, 18, 180, 180); g.DrawLine(pen, 12, 13, 18, 7); g.FillEllipse(fill, 10, 11, 4, 4); break;
            case "server":
                g.DrawRectangle(pen, 4, 3, 16, 7); g.DrawRectangle(pen, 4, 13, 16, 7); g.FillEllipse(fill, 7, 6, 2, 2); g.FillEllipse(fill, 7, 16, 2, 2); break;
            case "music":
                g.DrawLine(pen, 15, 4, 15, 17); g.DrawLine(pen, 15, 4, 21, 6); g.DrawEllipse(pen, 4, 14, 9, 6); g.DrawEllipse(pen, 11, 16, 9, 6); break;
            case "news":
                g.DrawRectangle(pen, 3, 3, 18, 18); g.DrawRectangle(pen, 6, 6, 6, 5); g.DrawLine(pen, 14, 7, 18, 7); g.DrawLine(pen, 14, 10, 18, 10); g.DrawLine(pen, 6, 14, 18, 14); break;
            case "diagnostics":
                g.DrawLines(pen, new[] { new PointF(12, 3), new PointF(20, 6), new PointF(19, 15), new PointF(12, 21), new PointF(5, 15), new PointF(4, 6), new PointF(12, 3) });
                g.DrawLines(pen, new[] { new PointF(8, 12), new PointF(11, 15), new PointF(16, 9) }); break;
            case "log":
                g.DrawRectangle(pen, 3, 4, 18, 15); g.DrawLine(pen, 7, 9, 10, 12); g.DrawLine(pen, 10, 12, 7, 15); g.DrawLine(pen, 13, 15, 17, 15); break;
            case "search":
                g.DrawEllipse(pen, 4, 4, 12, 12); g.DrawLine(pen, 15, 15, 21, 21); break;
            case "download":
                g.DrawLine(pen, 12, 3, 12, 15); g.DrawLines(pen, new[] { new PointF(7, 11), new PointF(12, 16), new PointF(17, 11) }); g.DrawLine(pen, 4, 20, 20, 20); break;
            case "play":
                g.FillPolygon(fill, new[] { new PointF(6, 3), new PointF(20, 12), new PointF(6, 21) }); break;
            case "plus":
                g.DrawLine(pen, 12, 4, 12, 20); g.DrawLine(pen, 4, 12, 20, 12); break;
            case "import":
                g.DrawLine(pen, 12, 3, 12, 15); g.DrawLines(pen, new[] { new PointF(7, 10), new PointF(12, 15), new PointF(17, 10) });
                g.DrawLines(pen, new[] { new PointF(4, 17), new PointF(4, 21), new PointF(20, 21), new PointF(20, 17) }); break;
            case "copy":
                g.DrawRectangle(pen, 7, 4, 13, 15); g.DrawLines(pen, new[] { new PointF(4, 8), new PointF(4, 20), new PointF(16, 20) }); break;
            case "check":
                g.DrawLines(pen, new[] { new PointF(3, 12), new PointF(9, 18), new PointF(21, 5) }); break;
            case "refresh":
                g.DrawArc(pen, 4, 4, 16, 16, -45, 285);
                g.DrawLines(pen, new[] { new PointF(14, 3), new PointF(21, 4), new PointF(19, 11) }); break;
            case "trash":
                g.DrawLine(pen, 4, 6, 20, 6); g.DrawLine(pen, 9, 3, 15, 3); g.DrawLines(pen, new[] { new PointF(6, 7), new PointF(7, 21), new PointF(17, 21), new PointF(18, 7) });
                g.DrawLine(pen, 10, 10, 10, 18); g.DrawLine(pen, 14, 10, 14, 18); break;
            case "star":
                g.DrawPolygon(pen, new[] { new PointF(12, 2), new PointF(15, 9), new PointF(22, 9), new PointF(17, 14), new PointF(19, 21), new PointF(12, 17), new PointF(5, 21), new PointF(7, 14), new PointF(2, 9), new PointF(9, 9) }); break;
            case "folder":
                g.DrawLines(pen, new[] { new PointF(3, 7), new PointF(10, 7), new PointF(12, 10), new PointF(21, 10), new PointF(19, 19), new PointF(3, 19), new PointF(3, 7) }); break;
            case "skin":
                g.DrawLines(pen, new[] { new PointF(8, 4), new PointF(4, 6), new PointF(2, 12), new PointF(7, 14), new PointF(8, 11), new PointF(8, 21), new PointF(16, 21), new PointF(16, 11), new PointF(17, 14), new PointF(22, 12), new PointF(20, 6), new PointF(16, 4) }); break;
            case "plugin":
                g.DrawRectangle(pen, 4, 4, 16, 16); g.DrawEllipse(pen, 9, 1, 6, 6); g.DrawEllipse(pen, 9, 17, 6, 6); break;
            case "filter":
                g.DrawLines(pen, new[] { new PointF(3, 5), new PointF(21, 5), new PointF(14, 12), new PointF(14, 19), new PointF(10, 21), new PointF(10, 12), new PointF(3, 5) }); break;
            case "fabric":
                g.DrawLines(pen, new[] { new PointF(5, 4), new PointF(9, 8), new PointF(5, 12), new PointF(9, 16), new PointF(5, 20) });
                g.DrawLines(pen, new[] { new PointF(12, 3), new PointF(16, 7), new PointF(12, 11), new PointF(16, 15), new PointF(12, 19) });
                g.DrawLines(pen, new[] { new PointF(19, 4), new PointF(15, 8), new PointF(19, 12), new PointF(15, 16), new PointF(19, 20) }); break;
            case "forge":
                g.DrawLines(pen, new[] { new PointF(4, 9), new PointF(9, 9), new PointF(12, 6), new PointF(20, 6), new PointF(20, 10), new PointF(16, 10), new PointF(14, 14), new PointF(7, 14), new PointF(4, 9) });
                g.DrawLine(pen, 9, 14, 7, 20); g.DrawLine(pen, 7, 20, 17, 20);
                g.DrawLine(pen, 14, 3, 20, 9); break;
            case "neoforge":
                g.DrawLines(pen, new[] { new PointF(3, 10), new PointF(8, 10), new PointF(11, 7), new PointF(18, 7), new PointF(20, 11), new PointF(16, 11), new PointF(14, 15), new PointF(6, 15), new PointF(3, 10) });
                g.DrawLine(pen, 7, 15, 6, 20); g.DrawLine(pen, 6, 20, 16, 20);
                g.DrawLine(pen, 18, 2, 18, 7); g.DrawLine(pen, 15.5f, 4.5f, 20.5f, 4.5f); break;
            case "quilt":
                g.DrawPolygon(pen, new[] { new PointF(12, 2), new PointF(22, 12), new PointF(12, 22), new PointF(2, 12) });
                g.DrawLine(pen, 12, 2, 12, 22); g.DrawLine(pen, 2, 12, 22, 12);
                g.DrawLine(pen, 6, 6, 18, 18); g.DrawLine(pen, 18, 6, 6, 18); break;
            case "vanilla":
                g.DrawPolygon(pen, new[] { new PointF(12, 2), new PointF(21, 7), new PointF(21, 17), new PointF(12, 22), new PointF(3, 17), new PointF(3, 7) });
                g.DrawLine(pen, 12, 2, 12, 12); g.DrawLine(pen, 3, 7, 12, 12); g.DrawLine(pen, 21, 7, 12, 12);
                g.DrawLine(pen, 12, 12, 12, 22); break;
            default:
                g.DrawEllipse(pen, 4, 4, 16, 16); g.DrawLine(pen, 8, 12, 16, 12); break;
        }
    }

    private static Bitmap GetShellBannerArt()
    {
        return shellBannerArt ??= CreateShellBannerArt();
    }

    private static Bitmap CreateShellBannerArt()
    {
        const int width = 1800, height = 315;
        var bitmap = new Bitmap(width, height);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.CompositingQuality = CompositingQuality.HighQuality;
        using (var sky = new LinearGradientBrush(new Rectangle(0, 0, width, height), Color.FromArgb(8, 14, 39), Color.FromArgb(74, 42, 94), 35f))
            g.FillRectangle(sky, 0, 0, width, height);
        using (var horizon = new LinearGradientBrush(new Rectangle(0, 115, width, 200), Color.FromArgb(8, 23, 48), Color.FromArgb(172, 94, 91), 90f))
            g.FillRectangle(horizon, 0, 115, width, 200);

        var random = new Random(2307);
        using (var stars = new SolidBrush(Color.FromArgb(190, 224, 231, 255)))
            for (var i = 0; i < 125; i++)
            {
                var x = random.Next(0, width); var y = random.Next(5, 158); var d = random.Next(1, 4);
                g.FillEllipse(stars, x, y, d, d);
            }
        using (var moonGlow = new SolidBrush(Color.FromArgb(35, 200, 201, 255)))
            g.FillEllipse(moonGlow, 1452, 8, 94, 94);
        using (var moon = new SolidBrush(Color.FromArgb(224, 225, 247)))
            g.FillEllipse(moon, 1475, 30, 48, 48);

        using (var far = new SolidBrush(Color.FromArgb(145, 37, 43, 92)))
            g.FillPolygon(far, new[]
            {
                new Point(0, 180), new Point(180, 90), new Point(350, 162), new Point(520, 86),
                new Point(700, 169), new Point(910, 86), new Point(1110, 165), new Point(1320, 76),
                new Point(1510, 170), new Point(1685, 94), new Point(1800, 149), new Point(1800, 315), new Point(0, 315)
            });
        using (var near = new SolidBrush(Color.FromArgb(220, 20, 33, 65)))
            g.FillPolygon(near, new[]
            {
                new Point(0, 215), new Point(220, 160), new Point(390, 215), new Point(590, 156),
                new Point(800, 218), new Point(1020, 158), new Point(1220, 226), new Point(1440, 143),
                new Point(1620, 207), new Point(1800, 159), new Point(1800, 315), new Point(0, 315)
            });

        DrawShellFloatingIsland(g, 290, 132, 0.72f);
        DrawShellFloatingIsland(g, 1030, 87, 0.54f);
        DrawShellFloatingIsland(g, 1550, 112, 0.66f);
        DrawShellCastle(g, 1225, 35, 1f);
        DrawShellCastle(g, 1540, 92, 0.53f);

        using (var water = new LinearGradientBrush(new Rectangle(0, 228, width, 87), Color.FromArgb(25, 75, 110), Color.FromArgb(8, 18, 40), 90f))
            g.FillRectangle(water, 0, 228, width, 87);
        using (var reflection = new Pen(Color.FromArgb(55, 255, 194, 163), 2f))
            for (var i = 0; i < 28; i++)
            {
                var x = 1090 + i * 19; var y = 241 + (i % 4) * 13;
                g.DrawLine(reflection, x, y, x + 20 + (i % 3) * 8, y);
            }
        using (var cold = new Pen(Color.FromArgb(50, 105, 195, 235), 1.3f))
            for (var i = 0; i < 45; i++)
            {
                var x = (i * 73) % width; var y = 250 + (i * 17) % 57;
                g.DrawLine(cold, x, y, x + 9 + (i % 8) * 4, y);
            }
        DrawShellWaterfall(g, 820, 139, 26, 108);
        DrawShellWaterfall(g, 1100, 165, 19, 88);
        DrawShellWaterfall(g, 1670, 152, 22, 102);
        DrawShellForeground(g);
        return bitmap;
    }

    private static void DrawShellFloatingIsland(Graphics g, int x, int y, float scale)
    {
        var top = new[]
        {
            new PointF(x, y + 13 * scale), new PointF(x + 30 * scale, y),
            new PointF(x + 98 * scale, y + 1 * scale), new PointF(x + 126 * scale, y + 15 * scale),
            new PointF(x + 101 * scale, y + 25 * scale), new PointF(x + 24 * scale, y + 24 * scale)
        };
        using (var grass = new SolidBrush(Color.FromArgb(61, 108, 88))) g.FillPolygon(grass, top);
        using (var rock = new SolidBrush(Color.FromArgb(27, 34, 64)))
            g.FillPolygon(rock, new[] { top[5], top[4], new PointF(x + 87 * scale, y + 68 * scale), new PointF(x + 55 * scale, y + 83 * scale), new PointF(x + 25 * scale, y + 48 * scale) });
        using (var edge = new Pen(Color.FromArgb(105, 133, 170, 142), 1.2f)) g.DrawLines(edge, top);
        DrawShellTree(g, x + 44 * scale, y - 20 * scale, 0.7f * scale);
        DrawShellTree(g, x + 77 * scale, y - 15 * scale, 0.56f * scale);
        using var stream = new Pen(Color.FromArgb(110, 84, 190, 237), 2.3f);
        g.DrawLine(stream, x + 43 * scale, y + 34 * scale, x + 43 * scale, y + 77 * scale);
        g.DrawLine(stream, x + 89 * scale, y + 34 * scale, x + 89 * scale, y + 58 * scale);
    }

    private static void DrawShellCastle(Graphics g, int x, int y, float scale)
    {
        void Rect(int rx, int ry, int rw, int rh, Color color)
        {
            using var brush = new SolidBrush(color);
            g.FillRectangle(brush, x + rx * scale, y + ry * scale, rw * scale, rh * scale);
        }
        void Tower(int tx, int ty, int w, int h)
        {
            Rect(tx, ty, w, h, Color.FromArgb(29, 28, 62));
            Rect(tx + 3, ty + 7, w - 6, h - 8, Color.FromArgb(54, 39, 92));
            using var roof = new SolidBrush(Color.FromArgb(30, 25, 57));
            g.FillPolygon(roof, new[]
            {
                new PointF(x + tx * scale, y + ty * scale),
                new PointF(x + (tx + w / 2) * scale, y + (ty - 29) * scale),
                new PointF(x + (tx + w) * scale, y + ty * scale)
            });
            for (var wx = tx + 7; wx < tx + w - 3; wx += 17)
                Rect(wx, ty + 22, 4, 11, Color.FromArgb(255, 159, 117, 244));
        }
        Rect(38, 92, 290, 89, Color.FromArgb(24, 25, 58));
        Rect(64, 72, 237, 109, Color.FromArgb(39, 32, 78));
        Rect(107, 49, 152, 132, Color.FromArgb(46, 34, 87));
        Rect(127, 67, 110, 114, Color.FromArgb(62, 40, 104));
        Tower(22, 63, 50, 118); Tower(288, 69, 48, 112); Tower(104, 23, 47, 158); Tower(213, 16, 50, 165);
        using (var arch = new SolidBrush(Color.FromArgb(191, 92, 56, 195)))
            g.FillPie(arch, x + 150 * scale, y + 96 * scale, 66 * scale, 86 * scale, 180, 180);
        Rect(150, 137, 66, 44, Color.FromArgb(24, 19, 52));
        using (var glow = new Pen(Color.FromArgb(195, 188, 111, 252), 3 * scale))
            g.DrawArc(glow, x + 150 * scale, y + 96 * scale, 66 * scale, 86 * scale, 180, 180);
        using (var bridge = new SolidBrush(Color.FromArgb(47, 32, 82)))
            g.FillRectangle(bridge, x - 20 * scale, y + 148 * scale, 384 * scale, 14 * scale);
        using (var windows = new SolidBrush(Color.FromArgb(245, 179, 133, 252)))
            for (var wx = 82; wx <= 280; wx += 38)
                g.FillRectangle(windows, x + wx * scale, y + 104 * scale, 7 * scale, 18 * scale);
    }

    private static void DrawShellWaterfall(Graphics g, int x, int y, int width, int height)
    {
        using var water = new LinearGradientBrush(new Rectangle(x, y, width, height), Color.FromArgb(80, 80, 206, 248), Color.FromArgb(12, 91, 147, 211), 0f);
        g.FillRectangle(water, x, y, width, height);
        using var edge = new Pen(Color.FromArgb(150, 154, 228, 255), 1.4f);
        g.DrawLine(edge, x + 4, y, x + 4, y + height);
        g.DrawLine(edge, x + width - 5, y, x + width - 5, y + height - 5);
    }

    private static void DrawShellTree(Graphics g, float x, float y, float scale)
    {
        using var trunk = new SolidBrush(Color.FromArgb(48, 37, 58));
        using var leaves = new SolidBrush(Color.FromArgb(24, 58, 61));
        g.FillRectangle(trunk, x + 8 * scale, y + 24 * scale, 5 * scale, 21 * scale);
        g.FillRectangle(leaves, x, y + 10 * scale, 21 * scale, 20 * scale);
        g.FillRectangle(leaves, x + 4 * scale, y, 13 * scale, 17 * scale);
    }

    private static void DrawShellForeground(Graphics g)
    {
        using (var ground = new SolidBrush(Color.FromArgb(14, 25, 35)))
            g.FillPolygon(ground, new[] { new Point(0, 252), new Point(110, 214), new Point(220, 227), new Point(306, 210), new Point(408, 245), new Point(530, 238), new Point(620, 266), new Point(0, 315) });
        using (var rightGround = new SolidBrush(Color.FromArgb(11, 29, 34)))
            g.FillPolygon(rightGround, new[] { new Point(1440, 258), new Point(1540, 224), new Point(1630, 238), new Point(1710, 205), new Point(1800, 230), new Point(1800, 315), new Point(1420, 315) });
        for (var i = 0; i < 13; i++)
        {
            DrawShellTree(g, 36 + i * 36, 227 + (i % 3) * 18, 0.45f + (i % 4) * 0.08f);
            DrawShellTree(g, 1570 + i * 18, 220 + (i % 4) * 13, 0.5f + (i % 3) * 0.09f);
        }
        using var lights = new SolidBrush(Color.FromArgb(240, 255, 178, 96));
        for (var i = 0; i < 9; i++) g.FillEllipse(lights, 720 + i * 106, 217 - (i % 3) * 8, 4, 4);
    }
}