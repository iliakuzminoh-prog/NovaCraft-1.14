using System.Drawing.Drawing2D;

namespace NovaCraft;

internal sealed partial class MainForm
{
    private Label? shellPageTitle;
    private Label? shellPageSubtitle;
    private Label? shellProfileSummary;
    private ComboBox? shellQuickJump;

    private readonly record struct ShellRoute(string Label, int Section, int Tab);

    private static readonly (string Title, string Subtitle)[] ShellPageMetadata =
    {
        ("Главная", "Быстрый запуск, последние действия и состояние игрового окружения."),
        ("Мои сборки", "Изолированные игровые профили, версии Minecraft, загрузчики и параметры запуска."),
        ("Каталог", "Моды, ресурспаки, шейдеры, датапаки и модпаки из подключённых источников."),
        ("Профили и скины", "Офлайн-личности, UUID и локальные скины для каждого профиля."),
        ("Инструменты", "Java, производительность, серверы, музыка, новости и диагностика."),
        ("Настройки", "Параметры приложения, папки игры, памяти и запуска.")
    };

    private static readonly ShellRoute[] ShellRoutes =
    {
        new("Главная", 0, -1),
        new("Мои сборки", 1, -1),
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
        Width = 1440;
        Height = 920;
        MinimumSize = new Size(1080, 720);
        BackColor = Color.FromArgb(9, 12, 20);
        ForeColor = Color.FromArgb(238, 242, 250);
        Font = new Font("Segoe UI", 9.5f);
        KeyPreview = true;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = BackColor,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));

        var header = BuildShellHeader();

        var workspace = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = BackColor,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 244));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workspace.Controls.Add(BuildShellSidebar(), 0, 0);
        workspace.Controls.Add(BuildShellContent(), 1, 0);

        var footer = BuildShellFooter();

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(workspace, 0, 1);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);

        RefreshShellProfileSummary();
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
            BackColor = Color.FromArgb(17, 21, 34),
            Padding = new Padding(18, 8, 18, 8),
            Margin = Padding.Empty
        };
        header.Paint += (_, e) =>
        {
            if (header.ClientRectangle.Width <= 0 || header.ClientRectangle.Height <= 0)
                return;

            using var brush = new LinearGradientBrush(
                header.ClientRectangle,
                Color.FromArgb(23, 29, 48),
                Color.FromArgb(14, 18, 30),
                0f);
            e.Graphics.FillRectangle(brush, header.ClientRectangle);
            using var edge = new Pen(Color.FromArgb(44, 59, 87));
            e.Graphics.DrawLine(edge, 0, header.Height - 1, header.Width, header.Height - 1);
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
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 284));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 334));

        var brand = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };
        var mark = CreateBrandMark();
        mark.Location = new Point(0, 9);
        var name = new Label
        {
            Text = "NovaCraft",
            AutoSize = true,
            Location = new Point(54, 7),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 20, FontStyle.Bold)
        };
        var tagline = new Label
        {
            Text = "MINECRAFT JAVA  ·  WINDOWS",
            AutoSize = true,
            Location = new Point(57, 39),
            ForeColor = Color.FromArgb(144, 160, 188),
            Font = new Font("Segoe UI Semibold", 7.8f, FontStyle.Bold)
        };
        brand.Controls.AddRange(new Control[] { mark, name, tagline });

        var commandPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = new Padding(10, 1, 10, 0),
            Padding = Padding.Empty
        };
        commandPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 21));
        commandPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        commandPanel.Controls.Add(new Label
        {
            Text = "БЫСТРЫЙ ПЕРЕХОД  ·  CTRL + K",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(130, 146, 174),
            Font = new Font("Segoe UI Semibold", 7.5f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        }, 0, 0);

        var quickJump = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDown,
            AutoCompleteMode = AutoCompleteMode.SuggestAppend,
            AutoCompleteSource = AutoCompleteSource.ListItems,
            BackColor = Color.FromArgb(29, 36, 54),
            ForeColor = Color.FromArgb(235, 240, 249),
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 9.5f),
            IntegralHeight = false,
            DropDownHeight = 320,
            Margin = Padding.Empty
        };
        quickJump.Items.AddRange(ShellRoutes.Select(x => (object)x.Label).ToArray());
        shellQuickJump = quickJump;

        void NavigateFromSearch()
        {
            var query = quickJump.Text.Trim();
            if (query.Length == 0)
                return;

            var routeIndex = Array.FindIndex(
                ShellRoutes,
                route => string.Equals(route.Label, query, StringComparison.OrdinalIgnoreCase));

            if (routeIndex < 0)
            {
                routeIndex = Array.FindIndex(
                    ShellRoutes,
                    route => route.Label.StartsWith(query, StringComparison.OrdinalIgnoreCase));
            }

            if (routeIndex < 0)
            {
                quickJump.DroppedDown = true;
                return;
            }

            NavigateToShellRoute(ShellRoutes[routeIndex]);
            quickJump.SelectedIndex = -1;
            quickJump.Text = string.Empty;
        }

        quickJump.SelectionChangeCommitted += (_, _) => NavigateFromSearch();
        quickJump.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;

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
            Padding = new Padding(0, 13, 0, 0),
            Margin = Padding.Empty
        };

        var activeProfile = settings.OfflineProfiles
            .FirstOrDefault(profile => profile.Id == settings.ActiveProfileId);
        profileHeaderButton = ModernButton(
            "♙  " + (activeProfile?.Username ?? settings.Username),
            178,
            40);
        profileHeaderButton.Margin = new Padding(7, 0, 0, 0);
        profileHeaderButton.Click += (_, _) => ShowNavigationPage(3);

        play.Text = "▶  Играть";
        play.Size = new Size(118, 40);
        play.FlatStyle = FlatStyle.Flat;
        play.FlatAppearance.BorderSize = 0;
        play.BackColor = Color.FromArgb(112, 88, 231);
        play.ForeColor = Color.White;
        play.Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);
        play.Cursor = Cursors.Hand;
        play.Margin = new Padding(7, 0, 0, 0);
        play.Click += async (_, _) => await LaunchAsync();

        actions.Controls.Add(profileHeaderButton);
        actions.Controls.Add(play);

        layout.Controls.Add(brand, 0, 0);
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
            BackColor = Color.FromArgb(13, 17, 28),
            Padding = new Padding(12, 14, 12, 12),
            Margin = Padding.Empty
        };
        sidebar.Paint += (_, e) =>
        {
            using var edge = new Pen(Color.FromArgb(36, 47, 68));
            e.Graphics.DrawLine(edge, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));

        var heading = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };
        heading.Controls.Add(new Label
        {
            Text = "РАБОЧЕЕ ПРОСТРАНСТВО",
            AutoSize = true,
            Location = new Point(8, 8),
            ForeColor = Color.FromArgb(125, 140, 166),
            Font = new Font("Segoe UI Semibold", 7.8f, FontStyle.Bold)
        });

        var navigation = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 2, 0, 4),
            Margin = Padding.Empty
        };

        var pages = new (string Name, string Glyph, Func<TabPage> Factory)[]
        {
            ("Главная", "⌂", HomePage),
            ("Сборки", "▣", BuildsPage),
            ("Каталог", "▦", CatalogHubPage),
            ("Профили и скины", "♙", AccountPage),
            ("Инструменты", "⚒", DiagnosticsHubPage),
            ("Настройки", "⚙", SystemHubPage)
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
                Width = 216,
                Height = 52,
                Margin = new Padding(0, 3, 0, 5),
                TextAlign = ContentAlignment.MiddleLeft,
                Image = CreateNavIcon(item.Glyph),
                ImageAlign = ContentAlignment.MiddleLeft,
                TextImageRelation = TextImageRelation.ImageBeforeText,
                Padding = new Padding(13, 0, 8, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(13, 17, 28),
                ForeColor = Color.FromArgb(183, 195, 216),
                Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                AccessibleName = item.Name,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(29, 35, 54);

            var index = navigationPages.Count - 1;
            var tooltip = new ToolTip
            {
                AutoPopDelay = 5000,
                InitialDelay = 350,
                ReshowDelay = 100
            };
            tooltip.SetToolTip(button, item.Name);
            button.Click += (_, _) => ShowNavigationPage(index);
            navigationButtons.Add(button);
            navigation.Controls.Add(button);
        }

        var profileCard = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(20, 26, 41),
            Padding = new Padding(11, 8, 10, 6),
            Margin = new Padding(0, 8, 0, 0)
        };
        profileCard.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(48, 61, 88));
            e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, profileCard.Width - 1), Math.Max(0, profileCard.Height - 1));
        };

        var profileCardLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        profileCardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        profileCardLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        profileCardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        profileCardLayout.Controls.Add(new Label
        {
            Text = "АКТИВНЫЙ ПРОФИЛЬ",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(126, 144, 175),
            Font = new Font("Segoe UI Semibold", 7.4f, FontStyle.Bold),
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
        profileCardLayout.Controls.Add(shellProfileSummary, 0, 1);
        profileCardLayout.Controls.Add(new Label
        {
            Text = "ЛОКАЛЬНАЯ СЕССИЯ",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(118, 190, 164),
            Font = new Font("Segoe UI Semibold", 7.3f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 2);
        profileCard.Controls.Add(profileCardLayout);

        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(navigation, 0, 1);
        layout.Controls.Add(profileCard, 0, 2);
        sidebar.Controls.Add(layout);
        return sidebar;
    }

    private Control BuildShellContent()
    {
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.FromArgb(10, 14, 23),
            Padding = new Padding(18, 13, 18, 14),
            Margin = Padding.Empty
        };
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var heading = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(1, 0, 1, 8),
            Padding = Padding.Empty
        };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 172));

        var copy = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        copy.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        copy.RowStyles.Add(new RowStyle(SizeType.Percent, 42));

        shellPageTitle = new Label
        {
            Text = ShellPageMetadata[0].Title,
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 21, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        };
        shellPageSubtitle = new Label
        {
            Text = ShellPageMetadata[0].Subtitle,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(145, 160, 186),
            Font = new Font("Segoe UI", 8.8f),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Margin = Padding.Empty
        };
        copy.Controls.Add(shellPageTitle, 0, 0);
        copy.Controls.Add(shellPageSubtitle, 0, 1);

        var localBadge = new Label
        {
            Text = "●  LOCAL FIRST",
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(20, 38, 37),
            ForeColor = Color.FromArgb(134, 209, 179),
            Font = new Font("Segoe UI Semibold", 8, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(8, 17, 0, 17)
        };

        heading.Controls.Add(copy, 0, 0);
        heading.Controls.Add(localBadge, 1, 0);

        var pageFrame = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(12, 16, 27),
            Padding = new Padding(1),
            Margin = Padding.Empty
        };
        pageFrame.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(34, 46, 69));
            e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, pageFrame.Width - 1), Math.Max(0, pageFrame.Height - 1));
        };
        pageFrame.Controls.Add(pageHost);

        content.Controls.Add(heading, 0, 0);
        content.Controls.Add(pageFrame, 0, 1);
        return content;
    }

    private Control BuildShellFooter()
    {
        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(17, 21, 33),
            Padding = new Padding(15, 0, 16, 0),
            Margin = Padding.Empty
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(42, 53, 74));
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 310));

        status.Dock = DockStyle.Fill;
        status.Height = 30;
        status.Text = "Готов к запуску";
        status.ForeColor = Color.FromArgb(177, 191, 212);
        status.BackColor = Color.Transparent;
        status.Font = new Font("Segoe UI", 8.5f);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Padding = new Padding(2, 0, 0, 0);

        var versionLabel = new Label
        {
            Text = "NOVACRAFT  ·  WINDOWS x64  ·  OFFLINE PROFILES",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(106, 121, 149),
            Font = new Font("Segoe UI Semibold", 7.1f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = true
        };

        layout.Controls.Add(status, 0, 0);
        layout.Controls.Add(versionLabel, 1, 0);
        footer.Controls.Add(layout);
        return footer;
    }

    private void NavigateToShellRoute(ShellRoute route)
    {
        if (route.Section < 0 || route.Section >= navigationPages.Count)
            return;

        ShowNavigationPage(route.Section);
        if (route.Tab >= 0)
            SelectHubTab(route.Tab);
    }

    private void SelectHubTab(int index)
    {
        if (index < 0 || pageHost.SelectedTab is null)
            return;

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
            profileHeaderButton.Text = "♙  " + profileName;
    }
}
