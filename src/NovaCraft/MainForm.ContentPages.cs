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

internal sealed partial class MainForm
{
TabPage LogPage()
    {
        var page = new TabPage("Журнал")
        {
            BackColor = Color.FromArgb(13, 16, 25),
            Padding = new Padding(22)
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var heading = CreatePremiumPageHeader(
            "Журнал Nova Craft",
            "События запуска, загрузок и диагностики в реальном времени.",
            "log");
        heading.Dock = DockStyle.Fill;

        var surface = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(21, 28, 44),
            TopColor = Color.FromArgb(31, 41, 62),
            BottomColor = Color.FromArgb(19, 26, 41),
            OutlineColor = Color.FromArgb(52, 68, 97),
            CornerRadius = 18,
            Padding = new Padding(14),
            Margin = Padding.Empty
        };

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var toolbar = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };
        toolbar.Controls.Add(new Label
        {
            Text = "СИСТЕМНЫЕ СОБЫТИЯ",
            AutoSize = true,
            Location = new Point(2, 10),
            ForeColor = Color.FromArgb(166, 184, 211),
            Font = new Font("Segoe UI Semibold", 8.3f, FontStyle.Bold)
        });

        var searchIndex = -1;
        var searchInput = new TextBox
        {
            PlaceholderText = "Найти в журнале…",
            Location = new Point(140, 4),
            Width = 220,
            Height = 34,
            BackColor = Color.FromArgb(25, 32, 48),
            ForeColor = Color.FromArgb(239, 243, 251),
            BorderStyle = BorderStyle.FixedSingle
        };
        var previousMatch = ModernButton("‹", 34, 34);
        previousMatch.Location = new Point(368, 3);
        previousMatch.AccessibleName = "Предыдущее совпадение";
        var nextMatch = ModernButton("›", 34, 34);
        nextMatch.Location = new Point(408, 3);
        nextMatch.AccessibleName = "Следующее совпадение";

        var copy = ModernButton("Скопировать журнал", 184, 36);
        copy.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        copy.Location = new Point(Math.Max(0, toolbar.ClientSize.Width - copy.Width), 2);
        copy.Image = CreateShellIconBitmap("copy", Color.FromArgb(224, 232, 246), 16);
        copy.ImageAlign = ContentAlignment.MiddleLeft;
        copy.TextImageRelation = TextImageRelation.ImageBeforeText;
        copy.Padding = new Padding(9, 0, 8, 0);
        copy.Disposed += (_, _) =>
        {
            copy.Image?.Dispose();
            copy.Image = null;
        };
        toolbar.Resize += (_, _) => copy.Location = new Point(Math.Max(0, toolbar.ClientSize.Width - copy.Width), 2);
        copy.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(log.Text))
            {
                Clipboard.SetText(log.Text);
                status.Text = "Журнал скопирован";
            }
        };
        toolbar.Controls.AddRange(new Control[] { searchInput, previousMatch, nextMatch, copy });

        var view = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            DetectUrls = true,
            WordWrap = false,
            ScrollBars = RichTextBoxScrollBars.Both,
            BackColor = Color.FromArgb(14, 20, 33),
            ForeColor = Color.FromArgb(208, 218, 235),
            BorderStyle = BorderStyle.None,
            Font = new Font("Cascadia Mono", 9.1f),
            Text = log.Text,
            HideSelection = false,
            Margin = Padding.Empty
        };

        void FindLogMatch(bool reverse)
        {
            var query = searchInput.Text.Trim();
            var textContent = view.Text;
            if (query.Length == 0 || textContent.Length == 0)
            {
                status.Text = "Введи текст для поиска по журналу";
                return;
            }

            int found;
            if (reverse)
            {
                var start = searchIndex < 0
                    ? textContent.Length - 1
                    : Math.Min(searchIndex - 1, textContent.Length - 1);
                found = start >= 0
                    ? textContent.LastIndexOf(query, start, StringComparison.OrdinalIgnoreCase)
                    : -1;
                if (found < 0)
                    found = textContent.LastIndexOf(query, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                var start = searchIndex < 0 ? 0 : searchIndex + query.Length;
                found = start < textContent.Length
                    ? textContent.IndexOf(query, start, StringComparison.OrdinalIgnoreCase)
                    : -1;
                if (found < 0)
                    found = textContent.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            }

            if (found < 0)
            {
                searchIndex = -1;
                status.Text = "Совпадений в журнале не найдено";
                return;
            }

            searchIndex = found;
            view.Select(found, query.Length);
            view.Focus();
            view.ScrollToCaret();
            status.Text = reverse ? "Предыдущее совпадение найдено" : "Совпадение найдено";
        }

        searchInput.TextChanged += (_, _) => searchIndex = -1;
        searchInput.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            FindLogMatch(e.Shift);
            e.Handled = true;
            e.SuppressKeyPress = true;
        };
        previousMatch.Click += (_, _) => FindLogMatch(true);
        nextMatch.Click += (_, _) => FindLogMatch(false);

        var logToolTip = new ToolTip();
        logToolTip.SetToolTip(previousMatch, "Предыдущее совпадение");
        logToolTip.SetToolTip(nextMatch, "Следующее совпадение");
        page.Disposed += (_, _) => logToolTip.Dispose();

        log.TextChanged += (_, _) =>
        {
            if (view.IsDisposed)
                return;

            searchIndex = -1;
            view.Text = log.Text;
            view.SelectionStart = view.TextLength;
            view.ScrollToCaret();
        };

        content.Controls.Add(toolbar, 0, 0);
        content.Controls.Add(view, 0, 1);
        surface.Controls.Add(content);
        root.Controls.Add(heading, 0, 0);
        root.Controls.Add(surface, 0, 1);
        page.Controls.Add(root);
        return page;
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

        var hero = new PremiumHeroPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(31, 48, 62),
            Margin = new Padding(0, 0, 0, 14),
            Padding = new Padding(24),
            CornerRadius = 18,
            BannerImage = LoadHeroArt(),
            MaskEmbeddedControls = true
        };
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
        openVersions.Click += (_, _) => NavigateToShellRoute(ShellRoutes[2]);
        var openCatalog = ModernButton("Каталог Modrinth", 166, 38);
        openCatalog.BackColor = Color.FromArgb(43, 65, 83);
        openCatalog.Click += (_, _) => NavigateToShellRoute(ShellRoutes[3]);
        heroActions.Controls.Add(openVersions);
        heroActions.Controls.Add(openCatalog);
        heroLayout.Controls.Add(heroActions, 0, 2);
        hero.Controls.Add(heroLayout);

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
        quickLoader.Items.AddRange(new object[] { "Fabric", "Forge", "NeoForge", "Quilt", "Vanilla" });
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
                    "NeoForge" => "neoforge",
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
        catalogButton.Click += (_, _) => NavigateToShellRoute(ShellRoutes[3]);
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
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));

        var heading = CreatePremiumPageHeader(
            "Версии Minecraft",
            "Официальный каталог Mojang: релизы, снапшоты, бета- и альфа-версии.",
            "version");
        heading.Dock = DockStyle.Fill;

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
            OwnerDraw = true,
            VirtualMode = true,
            VirtualListSize = 0
        };
        var listSurface = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(18, 25, 40),
            TopColor = Color.FromArgb(23, 32, 50),
            BottomColor = Color.FromArgb(16, 23, 37),
            OutlineColor = Color.FromArgb(49, 64, 92),
            CornerRadius = 14,
            Padding = new Padding(5),
            Margin = new Padding(0, 7, 0, 7)
        };
        listSurface.Controls.Add(list);
        list.Columns.Add("Версия", 250);
        list.Columns.Add("Тип", 150);
        list.Columns.Add("Дата публикации", 210);

        list.DrawColumnHeader += (_, e) =>
        {
            using var background = new SolidBrush(Color.FromArgb(26, 35, 53));
            using var border = new Pen(Color.FromArgb(49, 64, 91));
            using var font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold);
            e.Graphics.FillRectangle(background, e.Bounds);
            e.Graphics.DrawLine(border, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            var textBounds = Rectangle.Inflate(e.Bounds, -12, 0);
            var headerText = e.Header?.Text ?? string.Empty;
            TextRenderer.DrawText(e.Graphics, headerText, font, textBounds,
                Color.FromArgb(166, 184, 211),
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        };
        list.DrawItem += (_, e) => e.DrawDefault = false;
        list.DrawSubItem += (_, e) =>
        {
            var selected = e.Item?.Selected == true;
            var alternate = e.ItemIndex % 2 != 0;
            var backgroundColor = selected
                ? Color.FromArgb(56, 49, 91)
                : alternate ? Color.FromArgb(21, 29, 45) : Color.FromArgb(18, 25, 40);
            using var background = new SolidBrush(backgroundColor);
            using var divider = new Pen(Color.FromArgb(39, 51, 74));
            e.Graphics.FillRectangle(background, e.Bounds);
            e.Graphics.DrawLine(divider, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            if (selected && e.ColumnIndex == 0)
            {
                using var accent = new SolidBrush(Color.FromArgb(151, 126, 255));
                e.Graphics.FillRectangle(accent, e.Bounds.Left, e.Bounds.Top + 5, 3, Math.Max(1, e.Bounds.Height - 10));
            }

            var textColor = selected ? Color.White : e.ColumnIndex == 0
                ? Color.FromArgb(230, 237, 249)
                : Color.FromArgb(166, 183, 207);
            var textBounds = Rectangle.Inflate(e.Bounds, -12, 0);
            var subItemText = e.SubItem?.Text ?? string.Empty;
            TextRenderer.DrawText(e.Graphics, subItemText, list.Font, textBounds, textColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        };

        void ResizeVersionColumns()
        {
            var available = Math.Max(300, list.ClientSize.Width - 4);
            list.Columns[0].Width = Math.Max(150, available * 45 / 100);
            list.Columns[1].Width = Math.Max(90, available * 22 / 100);
            list.Columns[2].Width = Math.Max(120, available - list.Columns[0].Width - list.Columns[1].Width);
        }
        list.Resize += (_, _) => ResizeVersionColumns();
        ResizeVersionColumns();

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

        var footer = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(22, 29, 45),
            TopColor = Color.FromArgb(29, 38, 58),
            BottomColor = Color.FromArgb(18, 25, 40),
            OutlineColor = Color.FromArgb(49, 64, 92),
            CornerRadius = 13,
            Padding = new Padding(10, 2, 10, 2),
            Margin = new Padding(0, 6, 0, 0)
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
        layout.Controls.Add(listSurface, 0, 2);
        layout.Controls.Add(footer, 0, 3);
        page.Controls.Add(layout);

        updateVersionCatalogUi = RenderVersions;
        RenderVersions();
        return page;
    }

TabPage ModsPage()
    {
        var p = new TabPage("Моды") { BackColor = Color.FromArgb(11, 15, 25), Padding = new Padding(20) };

        var top = new PremiumSurfacePanel
        {
            Dock = DockStyle.Top,
            Height = 190,
            BackColor = Color.FromArgb(20, 27, 43),
            TopColor = Color.FromArgb(31, 42, 65),
            BottomColor = Color.FromArgb(18, 25, 41),
            OutlineColor = Color.FromArgb(54, 70, 101),
            CornerRadius = 17,
            Padding = new Padding(12, 9, 12, 10),
            Margin = new Padding(0, 0, 0, 12)
        };
        var sectionIcon = new PictureBox
        {
            Location = new Point(7, 7),
            Size = new Size(30, 30),
            SizeMode = PictureBoxSizeMode.CenterImage,
            BackColor = Color.Transparent,
            Image = CreateShellIconBitmap("mods", Color.FromArgb(171, 151, 255), 26),
            AccessibleName = "Каталог модов"
        };
        sectionIcon.Disposed += (_, _) =>
        {
            sectionIcon.Image?.Dispose();
            sectionIcon.Image = null;
        };
        top.Controls.Add(sectionIcon);
        top.Controls.Add(new Label
        {
            Text = "Моды",
            AutoSize = true,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 25, FontStyle.Bold),
            Location = new Point(45, 2),
            BackColor = Color.Transparent
        });
        top.Controls.Add(new Label
        {
            Text = "Тысячи проектов из Modrinth и CurseForge — настоящие иконки, авторы, версии и загрузка",
            AutoSize = true,
            ForeColor = Color.FromArgb(183, 197, 220),
            Location = new Point(48, 45),
            Font = new Font("Segoe UI", 9.5f),
            BackColor = Color.Transparent
        });

        var filterRow = new FlowLayoutPanel
        {
            Location = new Point(4, 76),
            Height = 108,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoScroll = false,
            BackColor = Color.Transparent,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        var search = new TextBox
        {
            PlaceholderText = "⌕  Найти мод…",
            Width = 228,
            Height = 36,
            Margin = new Padding(0, 0, 8, 8),
            BackColor = Color.FromArgb(25, 32, 48),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        var searchButton = ModernButton("Найти", 82, 36);
        searchButton.Margin = new Padding(0, 0, 8, 8);

        modLoader.DropDownStyle = ComboBoxStyle.DropDownList;
        modLoader.Items.Clear();
        modLoader.Items.AddRange(new object[] { "Fabric", "Forge", "NeoForge", "Quilt" });
        modLoader.SelectedItem = settings.ModLoader switch { "forge" => "Forge", "neoforge" => "NeoForge", "quilt" => "Quilt", _ => "Fabric" };
        modLoader.SetBounds(0, 0, 118, 36);
        modLoader.Margin = new Padding(0, 0, 8, 8);

        var sort = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Color.FromArgb(27,30,47),
            ForeColor = Color.White,
            Width = 126,
            Height = 36,
            Margin = new Padding(0, 0, 8, 8)
        };
        sort.Items.AddRange(new object[] { "Популярные", "Новые", "Обновлённые" });
        sort.SelectedIndex = 1;

        var source = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Color.FromArgb(27,30,47),
            ForeColor = Color.White,
            Width = 116,
            Height = 36,
            Margin = new Padding(0, 0, 8, 8)
        };
        source.Items.AddRange(new object[] { "Modrinth", "CurseForge" });
        source.SelectedIndex = 0;

        var manageInstalled = ModernButton("Установленные моды", 164, 34);
        manageInstalled.Margin = new Padding(0, 0, 8, 8);
        manageInstalled.Click += (_, _) =>
        {
            try
            {
                ResolveActiveInstance();
                var selectedGame = version.SelectedItem?.ToString() ?? settings.LastVersion;
                if (string.IsNullOrWhiteSpace(selectedGame))
                    throw new InvalidOperationException("Сначала выбери версию Minecraft.");

                var modsDirectory = Path.Combine(settings.GameDirectory, "mods");
                if (source.SelectedIndex == 1)
                {
                    using var dialog = new CurseForgeInstalledModsDialog(
                        modsDirectory,
                        selectedGame,
                        settings.ModLoader,
                        curseForgeApi,
                        curseForgeDownloadHttp,
                        () => curseForgeApiKeyStore.ReadKey());
                    dialog.ShowDialog(this);
                }
                else
                {
                    using var dialog = new ModrinthInstalledModsDialog(
                        modsDirectory, selectedGame, settings.ModLoader);
                    dialog.ShowDialog(this);
                }
            }
            catch (Exception ex)
            {
                Fail("Не удалось открыть список установленных модов", ex);
            }
        };
        manageInstalled.Enabled = true;

        var checkUpdates = ModernButton("Проверить обновления", 178, 34);
        checkUpdates.Margin = new Padding(0, 0, 8, 8);
        checkUpdates.Enabled = source.SelectedIndex == 0;
        checkUpdates.Click += async (_, _) =>
        {
            try
            {
                SaveSettings();
                ResolveActiveInstance();
                var selectedGame = version.SelectedItem?.ToString() ?? settings.LastVersion;
                if (string.IsNullOrWhiteSpace(selectedGame))
                    throw new InvalidOperationException("Сначала выбери версию Minecraft.");

                var selectedLoader = modLoader.SelectedItem?.ToString() switch
                {
                    "Forge" => "forge",
                    "NeoForge" => "neoforge",
                    "Quilt" => "quilt",
                    _ => "fabric"
                };

                SetBusy(true, "Проверяю установленные моды Modrinth…");
                var modsDirectory = Path.Combine(settings.GameDirectory, "mods");
                var recovery = await ModrinthModUpdateRecoveryService.RecoverAsync(
                    modsDirectory, selectedGame, selectedLoader);
                foreach (var recoveryMessage in recovery.Messages)
                    WriteLog("Восстановление Modrinth: " + recoveryMessage);
                if (recovery.RecoveredTransactions > 0 || recovery.FinalizedTransactions > 0)
                {
                    status.Text =
                        "Восстановлено: " + recovery.RecoveredTransactions +
                        "; завершено транзакций: " + recovery.FinalizedTransactions + ".";
                }

                var check = await ModrinthModUpdateChecker.CheckAsync(
                    http,
                    Path.Combine(settings.GameDirectory, "mods"),
                    selectedGame,
                    selectedLoader);

                if (check.Updates.Count == 0)
                {
                    var missing = check.MissingFiles.Count == 0
                        ? ""
                        : Environment.NewLine + Environment.NewLine +
                          "Отсутствующие файлы: " + string.Join(", ", check.MissingFiles);
                    MessageBox.Show(
                        this,
                        $"Проверено модов: {check.CheckedMods}.{Environment.NewLine}" +
                        "Совместимых стабильных обновлений не найдено." + missing,
                        "Проверка обновлений Modrinth",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    status.Text = $"Проверено модов: {check.CheckedMods}; обновлений нет.";
                }
                else
                {
                    var prepared = new List<ModrinthModUpdatePlan>();
                    var preparationFailures = new List<string>();

                    foreach (var update in check.Updates)
                    {
                        status.Text = "Проверяю зависимости: " + update.ProjectId + "…";
                        try
                        {
                            var plan = await ModrinthModUpdateApplier.PrepareAsync(
                                http, modsDirectory, selectedGame, selectedLoader, update);
                            prepared.Add(plan);
                        }
                        catch (Exception prepareError)
                        {
                            preparationFailures.Add(update.ProjectId + ": " + prepareError.Message);
                            WriteLog("Не удалось подготовить обновление " + update.ProjectId + ": " + prepareError.Message);
                        }
                    }

                    if (prepared.Count == 0)
                    {
                        var failures = string.Join(Environment.NewLine, preparationFailures);
                        MessageBox.Show(
                            this,
                            "Найдено обновлений: " + check.Updates.Count +
                            Environment.NewLine + "Не удалось безопасно подготовить ни одно обновление." +
                            Environment.NewLine + Environment.NewLine + failures,
                            "Обновления Modrinth",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        status.Text = "Ни одно обновление не прошло проверку зависимостей.";
                    }
                    else
                    {
                        using var selectionDialog = new ModrinthUpdateSelectionDialog(
                            prepared, preparationFailures);
                        var selectionResult = selectionDialog.ShowDialog(this);
                        var selectedUpdates = selectionResult == DialogResult.OK
                            ? selectionDialog.SelectedItems
                            : Array.Empty<ModrinthSelectedUpdate>();

                        if (selectedUpdates.Count == 0)
                        {
                            status.Text = "Обновление отменено; файлы не изменялись.";
                        }
                        else
                        {
                            var updatedCount = 0;
                            var dependencyCount = 0;
                            var applyFailures = new List<string>();

                            foreach (var selection in selectedUpdates)
                            {
                                var plan = selection.Plan;
                                status.Text = "Обновляю " + plan.Update.ProjectId + "…";
                                try
                                {
                                    using var progressDialog = new ModrinthModUpdateProgressDialog(
                                        http, plan, selection.IncludeOptionalDependencies, WriteLog);
                                    var result = await progressDialog.ShowAndApplyAsync(this);
                                    updatedCount += result.UpdatedFiles;
                                    dependencyCount += result.InstalledDependencies;
                                    if (!string.IsNullOrWhiteSpace(result.CleanupWarning))
                                        applyFailures.Add(plan.Update.ProjectId + ": " + result.CleanupWarning);

                                    WriteLog(
                                        "Modrinth обновлён: " + plan.Update.ProjectId +
                                        " " + plan.Update.CurrentVersionNumber + " → " + plan.Update.NewVersionNumber +
                                        "; зависимостей добавлено " + result.InstalledDependencies +
                                        (selection.IncludeOptionalDependencies ? " (включая выбранные необязательные)." : "."));
                                }
                                catch (OperationCanceledException)
                                {
                                    applyFailures.Add(plan.Update.ProjectId + ": отменено пользователем.");
                                    WriteLog("Обновление Modrinth отменено пользователем: " + plan.Update.ProjectId);
                                    break;
                                }
                                catch (Exception applyError)
                                {
                                    applyFailures.Add(plan.Update.ProjectId + ": " + applyError.Message);
                                    WriteLog("Ошибка обновления Modrinth " + plan.Update.ProjectId + ": " + applyError);
                                }
                            }

                            var summary =
                                "Обновлено модов: " + updatedCount +
                                Environment.NewLine + "Установлено зависимостей: " + dependencyCount;
                            if (applyFailures.Count > 0)
                                summary += Environment.NewLine + Environment.NewLine +
                                           "Предупреждения и ошибки:" + Environment.NewLine +
                                           string.Join(Environment.NewLine, applyFailures);

                            MessageBox.Show(
                                this,
                                summary,
                                "Результат обновления Modrinth",
                                MessageBoxButtons.OK,
                                applyFailures.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                            status.Text = "Обновлено модов: " + updatedCount +
                                          "; зависимостей добавлено: " + dependencyCount +
                                          (applyFailures.Count == 0 ? "." : "; есть предупреждения.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Fail("Не удалось проверить обновления Modrinth", ex);
            }
            finally
            {
                SetBusy(false);
            }
        };

        filterRow.Controls.AddRange(new Control[] { search, searchButton, modLoader, sort, source, manageInstalled, checkUpdates });
        top.Controls.Add(filterRow);
        top.Resize += (_, _) => filterRow.Width = Math.Max(1, top.ClientSize.Width - 8);

        modCards.Dock = DockStyle.Fill;
        modCards.Padding = new Padding(4, 8, 10, 40);
        modCards.BackColor = Color.FromArgb(11, 15, 25);
        modCards.WrapContents = true;
        modCards.ControlAdded += (_, _) => LayoutProjectCards(modCards);
        modCards.Resize += (_, _) => LayoutProjectCards(modCards);

        var autoRefreshTimer = new System.Windows.Forms.Timer
        {
            Interval = 180_000
        };
        CancellationTokenSource? autoRefreshCancellation = null;
        var pageIsActive = false;
        var autoRefreshRunning = false;

        async Task Reload()
        {
            autoRefreshCancellation?.Cancel();
            modFeedQuery = search.Text.Trim();
            modFeedSort = sort.SelectedIndex switch { 1 => "newest", 2 => "updated", _ => "downloads" };
            modFeedOffset = 0;
            curseForgeModFeedOffset = 0;
            if (source.SelectedIndex == 1)
                await LoadCurseForgeModFeedAsync(true);
            else
                await LoadModFeedAsync(true);
        }

        async Task RefreshNewModCatalogAsync(CancellationToken cancellationToken)
        {
            if (!pageIsActive
                || modCards.IsDisposed
                || modFeedLoading
                || curseForgeModFeedLoading
                || sort.SelectedIndex != 1)
            {
                return;
            }

            var knownProjectKeys = modCards.Controls
                .Cast<Control>()
                .Select(control => control.Tag?.ToString())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var iconTasks = new List<Task>();
            var addedCount = 0;

            using var iconGate = new SemaphoreSlim(4);

            if (source.SelectedIndex == 1)
            {
                if (!curseForgeApiKeyStore.HasKey)
                {
                    status.Text = "Автообновление CurseForge недоступно: в настройках нет личного API-ключа.";
                    return;
                }

                var apiKey = RequireCurseForgeApiKey();
                var selectedGameVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;

                var projects = await curseForgeApi.SearchAsync(
                    apiKey,
                    modFeedQuery,
                    modpacks: false,
                    selectedGameVersion,
                    settings.ModLoader,
                    index: 0,
                    pageSize: 24,
                    sortField: 11,
                    cancellationToken: cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();

                var newProjects = ProjectCatalogDelta.FindNewCurseForgeProjects(
                    projects,
                    knownProjectKeys);

                foreach (var project in newProjects.Reverse())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var title = project["name"]?.ToString() ?? "Без названия";
                    var projectId = project["id"]?.ToString() ?? "unknown";
                    var card = CreateCurseForgeProjectCard(
                        project,
                        modpack: false,
                        out var picture);

                    modCards.Controls.Add(card);
                    modCards.Controls.SetChildIndex(card, 0);
                    iconTasks.Add(LoadCurseForgeIconAsync(
                        picture,
                        project["logo"]?["url"]?.ToString(),
                        project["screenshots"] as JsonArray,
                        projectId,
                        iconGate));
                }

                addedCount = newProjects.Count;
                curseForgeModFeedOffset += addedCount;
            }
            else
            {
                var loaderFacet = settings.ModLoader switch
                {
                    "forge" => "categories:forge",
                    "neoforge" => "categories:neoforge",
                    "quilt" => "categories:quilt",
                    _ => "categories:fabric"
                };

                var selectedVersion = version.SelectedItem?.ToString();
                var facetGroups = new List<string[]>
                {
                    new[] { "project_type:mod" },
                    new[] { loaderFacet }
                };

                if (!string.IsNullOrWhiteSpace(selectedVersion))
                    facetGroups.Add(new[] { "versions:" + selectedVersion });

                var facets = Uri.EscapeDataString(JsonSerializer.Serialize(facetGroups));
                var query = string.IsNullOrWhiteSpace(modFeedQuery)
                    ? ""
                    : "&query=" + Uri.EscapeDataString(modFeedQuery);

                var url = "https://api.modrinth.com/v2/search?limit=24&offset=0&index=newest"
                    + query + "&facets=" + facets;

                var responseJson = await http.GetStringAsync(url, cancellationToken);
                var root = JsonNode.Parse(responseJson);
                var hits = root?["hits"] as JsonArray ?? new JsonArray();

                cancellationToken.ThrowIfCancellationRequested();

                var newProjects = ProjectCatalogDelta.FindNewModrinthProjects(
                    hits,
                    knownProjectKeys);

                foreach (var project in newProjects.Reverse())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var card = CreateProjectCard(project, out var picture, "mod");
                    modCards.Controls.Add(card);
                    modCards.Controls.SetChildIndex(card, 0);
                    iconTasks.Add(LoadProjectIconAsync(
                        picture,
                        project["icon_url"]?.ToString(),
                        iconGate,
                        project["project_id"]?.ToString()));
                }

                addedCount = newProjects.Count;
                modFeedOffset += addedCount;
            }

            await Task.WhenAll(iconTasks);
            cancellationToken.ThrowIfCancellationRequested();

            status.Text = addedCount > 0
                ? "Автоматически обнаружено новых модов: " + addedCount
                : "Каталог проверен автоматически: новых модов пока нет.";
        }

        autoRefreshTimer.Tick += async (_, _) =>
        {
            if (!pageIsActive || autoRefreshRunning || modFeedLoading || curseForgeModFeedLoading)
                return;

            autoRefreshRunning = true;
            var refreshCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(50));
            autoRefreshCancellation = refreshCancellation;

            try
            {
                await RefreshNewModCatalogAsync(refreshCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                // A manual filter change or leaving the page cancels this refresh.
            }
            catch (Exception ex)
            {
                WriteLog("Автообновление каталога модов: " + ex.Message);
                if (pageIsActive && !IsDisposed)
                    status.Text = "Автообновление временно недоступно. Уже загруженные моды сохранены.";
            }
            finally
            {
                autoRefreshRunning = false;
                if (ReferenceEquals(autoRefreshCancellation, refreshCancellation))
                    autoRefreshCancellation = null;

                refreshCancellation.Dispose();
            }
        };

        searchButton.Click += async (_, _) => await Reload();
        search.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await Reload(); } };
        sort.SelectedIndexChanged += async (_, _) => await Reload();
        source.SelectedIndexChanged += async (_, _) =>
        {
            manageInstalled.Enabled = true;
            checkUpdates.Enabled = source.SelectedIndex == 0;
            await Reload();
        };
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
            pageIsActive = true;

            if (modCards.Controls.Count == 0)
            {
                modFeedQuery = "";
                modFeedSort = "newest";
                modFeedOffset = 0;
                curseForgeModFeedOffset = 0;
                if (source.SelectedIndex == 1)
                    await LoadCurseForgeModFeedAsync(true);
                else
                    await LoadModFeedAsync(true);
            }

            if (!autoRefreshTimer.Enabled)
                autoRefreshTimer.Start();
        };

        p.Leave += (_, _) =>
        {
            pageIsActive = false;
            autoRefreshTimer.Stop();
            autoRefreshCancellation?.Cancel();
        };

        p.Disposed += (_, _) =>
        {
            pageIsActive = false;
            autoRefreshTimer.Stop();
            autoRefreshTimer.Dispose();
            autoRefreshCancellation?.Cancel();
        };
        modCards.Scroll += async (_, e) =>
        {
            if (e.ScrollOrientation != ScrollOrientation.VerticalScroll ||
                (source.SelectedIndex == 1 ? !curseForgeModFeedHasMore : !modFeedHasMore)) return;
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
        var p = new TabPage(title) { BackColor = Color.FromArgb(11, 15, 25), Padding = new Padding(20) };
        var toolbar = new PremiumSurfacePanel
        {
            Dock = DockStyle.Top,
            Height = 164,
            BackColor = Color.FromArgb(20, 27, 43),
            TopColor = Color.FromArgb(31, 42, 65),
            BottomColor = Color.FromArgb(18, 25, 41),
            OutlineColor = Color.FromArgb(54, 70, 101),
            CornerRadius = 17,
            Padding = new Padding(12, 9, 12, 10),
            Margin = new Padding(0, 0, 0, 12)
        };

        var iconKey = projectType switch
        {
            "resourcepack" => "resourcepack",
            "shader" => "shader",
            "datapack" => "datapack",
            "modpack" => "builds",
            _ => "catalog"
        };
        var sectionIcon = new PictureBox
        {
            Location = new Point(7, 6),
            Size = new Size(30, 30),
            SizeMode = PictureBoxSizeMode.CenterImage,
            BackColor = Color.Transparent,
            Image = CreateShellIconBitmap(iconKey, Color.FromArgb(171, 151, 255), 26),
            AccessibleName = "Раздел " + title
        };
        sectionIcon.Disposed += (_, _) =>
        {
            sectionIcon.Image?.Dispose();
            sectionIcon.Image = null;
        };
        var heading = new Label
        {
            Text = title.Replace(" Modrinth", ""),
            AutoSize = true,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 24, FontStyle.Bold),
            Location = new Point(45, 2),
            BackColor = Color.Transparent
        };
        var description = new Label
        {
            Text = "Живая лента Modrinth · настоящие иконки, авторы, описания и новые публикации подгружаются автоматически",
            AutoSize = true,
            ForeColor = Color.FromArgb(183, 197, 220),
            Location = new Point(48, 42),
            BackColor = Color.Transparent
        };
        toolbar.Controls.Add(sectionIcon);
        var search = new TextBox
        {
            PlaceholderText = "⌕  Найти проект…",
            Width = 228,
            Height = 36,
            Margin = new Padding(0, 0, 8, 8)
        };
        var filterRow = new FlowLayoutPanel
        {
            Location = new Point(4, 72),
            Height = 88,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoScroll = false,
            BackColor = Color.Transparent,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        var find = ModernButton("Найти", 82, 36);
        find.Margin = new Padding(0, 0, 8, 8);

        var sort = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 126,
            Height = 36,
            Margin = new Padding(0, 0, 8, 8),
            BackColor = Color.FromArgb(27, 30, 47),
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
                Width = 116,
                Height = 36,
                Margin = new Padding(0, 0, 8, 8),
                BackColor = Color.FromArgb(27, 30, 47),
                ForeColor = Color.White
            };
            source.Items.AddRange(new object[] { "Modrinth", "CurseForge" });
            source.SelectedIndex = 0;
            description.Text = "Сборки Modrinth и CurseForge · установка в отдельную папку экземпляра";
        }

        var worldButton = (Button?)null;
        var worldCaption = (Label?)null;
        Button? manageInstalledPacks = null;

        if (projectType is "resourcepack" or "shader")
        {
            manageInstalledPacks = ModernButton("Установленные пакеты", 158, 36);
            manageInstalledPacks.Margin = new Padding(0, 0, 8, 8);
            manageInstalledPacks.Click += (_, _) =>
            {
                try
                {
                    ResolveActiveInstance();
                    var kind = projectType == "resourcepack"
                        ? InstalledContentPackKind.ResourcePack
                        : InstalledContentPackKind.ShaderPack;

                    using var manager = new ContentPackManagerDialog(
                        settings.GameDirectory,
                        kind);
                    manager.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    Fail("Не удалось открыть менеджер пакетов", ex);
                }
            };
        }
        if (projectType == "datapack")
        {
            worldButton = new Button
            {
                Text = "Папка мира…",
                Width = 125,
                Height = 36,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(38, 43, 63),
                ForeColor = Color.White,
                Margin = new Padding(0, 0, 8, 8)
            };
            worldButton.FlatAppearance.BorderSize = 0;
            worldCaption = new Label
            {
                Text = "Мир не выбран",
                AutoSize = true,
                ForeColor = Color.FromArgb(145, 155, 178),
                Margin = new Padding(2, 10, 8, 8)
            };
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

        toolbar.Controls.AddRange(new Control[] { heading, description });
        filterRow.Controls.AddRange(new Control[] { search, find, sort });
        if (source is not null) filterRow.Controls.Add(source);
        if (manageInstalledPacks is not null) filterRow.Controls.Add(manageInstalledPacks);
        if (worldButton != null) filterRow.Controls.Add(worldButton);
        if (worldCaption != null) filterRow.Controls.Add(worldCaption);
        toolbar.Controls.Add(filterRow);
        toolbar.Resize += (_, _) => filterRow.Width = Math.Max(1, toolbar.ClientSize.Width - 8);

        var results = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(4, 8, 10, 60),
            BackColor = Color.FromArgb(11, 15, 25)
        };
        results.ControlAdded += (_, _) => LayoutProjectCards(results);
        results.Resize += (_, _) => LayoutProjectCards(results);

        var offset = 0;
        var loading = false;
        var hasMore = true;
        var query = "";

        async Task LoadPage(bool reset)
        {
            if (loading || (!reset && !hasMore)) return;
            loading = true;
            try
            {
                if (reset)
                {
                    offset = 0;
                    hasMore = true;
                    DisposeChildControls(results);
                }

                status.Text = offset == 0 ? "Загружаю каталог Modrinth…" : "Загружаю следующую страницу…";
                var facets = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { new[] { "project_type:" + projectType } }));
                var index = sort.SelectedIndex switch { 1 => "newest", 2 => "updated", _ => "downloads" };
                var q = string.IsNullOrWhiteSpace(query) ? "" : "&query=" + Uri.EscapeDataString(query);
                var url = "https://api.modrinth.com/v2/search?limit=24&offset=" + offset + "&index=" + index + q + "&facets=" + facets;
                var root = JsonNode.Parse(await http.GetStringAsync(url));
                var hits = (root?["hits"]?.AsArray() ?? new JsonArray()).ToList();
                hasMore = hits.Count > 0;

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
            if (loading || (!reset && !hasMore)) return;
            loading = true;
            try
            {
                if (reset)
                {
                    offset = 0;
                    hasMore = true;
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
                hasMore = hits.Count > 0;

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
            if (e.ScrollOrientation != ScrollOrientation.VerticalScroll || !hasMore) return;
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

TabPage NewsPage()
    {
        var page = new TabPage("Новости")
        {
            BackColor = Color.FromArgb(13, 16, 25),
            Padding = new Padding(24)
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var heading = CreatePremiumPageHeader(
            "Новости Nova Craft",
            "Официальные выпуски, заметки и изменения лаунчера.",
            "news",
            reservedRightWidth: 128);
        heading.Dock = DockStyle.Fill;

        var refreshReleases = ModernButton("Обновить", 104, 34);
        refreshReleases.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        refreshReleases.Location = new Point(Math.Max(0, heading.ClientSize.Width - 116), 24);
        heading.Resize += (_, _) =>
            refreshReleases.Location = new Point(Math.Max(0, heading.ClientSize.Width - refreshReleases.Width - 12), 24);
        heading.Controls.Add(refreshReleases);

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));

        var feed = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(23, 30, 47),
            TopColor = Color.FromArgb(31, 42, 64),
            BottomColor = Color.FromArgb(19, 26, 42),
            OutlineColor = Color.FromArgb(52, 68, 97),
            CornerRadius = 18,
            Padding = new Padding(24),
            Margin = new Padding(0, 0, 12, 0)
        };
        var feedLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        feedLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        feedLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        feedLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        feedLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var newsIcon = new PictureBox
        {
            Dock = DockStyle.Left,
            Width = 52,
            Height = 52,
            SizeMode = PictureBoxSizeMode.CenterImage,
            BackColor = Color.Transparent,
            Image = CreateShellIconBitmap("news", Color.FromArgb(176, 154, 255), 42),
            Margin = new Padding(0)
        };
        newsIcon.Disposed += (_, _) =>
        {
            newsIcon.Image?.Dispose();
            newsIcon.Image = null;
        };
        var iconRow = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        iconRow.Controls.Add(newsIcon);

        var emptyTitle = new Label
        {
            Text = "Загрузка выпусков Nova Craft…",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(245, 247, 252),
            Font = new Font("Segoe UI Semibold", 17, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        };
        var emptyDescription = new Label
        {
            Text = "Получаю реальные заметки из публичного GitHub Releases. Файлы не скачиваются автоматически.",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(177, 190, 212),
            Font = new Font("Segoe UI", 9.5f),
            TextAlign = ContentAlignment.TopLeft,
            Margin = Padding.Empty
        };
        var releaseCards = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 4, 8, 8),
            Margin = Padding.Empty
        };
        releaseCards.Resize += (_, _) =>
        {
            var cardWidth = Math.Max(320, releaseCards.ClientSize.Width - 26);
            foreach (Control child in releaseCards.Controls)
                child.Width = cardWidth;
        };
        feedLayout.Controls.Add(iconRow, 0, 0);
        feedLayout.Controls.Add(emptyTitle, 0, 1);
        feedLayout.Controls.Add(emptyDescription, 0, 2);
        feedLayout.Controls.Add(releaseCards, 0, 3);
        feed.Controls.Add(feedLayout);

        var sources = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(22, 29, 45),
            TopColor = Color.FromArgb(29, 39, 59),
            BottomColor = Color.FromArgb(18, 25, 40),
            OutlineColor = Color.FromArgb(50, 65, 94),
            CornerRadius = 18,
            Padding = new Padding(18),
            Margin = new Padding(0)
        };
        var sourcesLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        sourcesLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        sourcesLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        sourcesLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        sourcesLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        sourcesLayout.Controls.Add(new Label
        {
            Text = "ИСТОЧНИКИ",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(166, 184, 211),
            Font = new Font("Segoe UI Semibold", 8.3f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);
        sourcesLayout.Controls.Add(new Label
        {
            Text = "Официальные объявления Nova Craft",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(232, 238, 248),
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 1);
        sourcesLayout.Controls.Add(new Label
        {
            Text = "СЕЙЧАС",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(232, 178, 106),
            Font = new Font("Segoe UI Semibold", 8, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 2);
        var sourceStatus = new Label
        {
            Text = "Источник: GitHub Releases · публичный API",
            Dock = DockStyle.Top,
            ForeColor = Color.FromArgb(153, 168, 192),
            Font = new Font("Segoe UI", 9),
            AutoSize = true
        };
        sourcesLayout.Controls.Add(sourceStatus, 0, 3);
        sources.Controls.Add(sourcesLayout);

        content.Controls.Add(feed, 0, 0);
        content.Controls.Add(sources, 1, 0);

        void LayoutNewsColumns()
        {
            var stack = content.ClientSize.Width < 820;
            content.SuspendLayout();
            try
            {
                content.ColumnStyles.Clear();
                content.RowStyles.Clear();

                if (stack)
                {
                    content.ColumnCount = 1;
                    content.RowCount = 2;
                    content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    content.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
                    content.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
                    content.SetCellPosition(feed, new TableLayoutPanelCellPosition(0, 0));
                    content.SetCellPosition(sources, new TableLayoutPanelCellPosition(0, 1));
                    feed.Margin = new Padding(0, 0, 0, 12);
                }
                else
                {
                    content.ColumnCount = 2;
                    content.RowCount = 1;
                    content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
                    content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
                    content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                    content.SetCellPosition(feed, new TableLayoutPanelCellPosition(0, 0));
                    content.SetCellPosition(sources, new TableLayoutPanelCellPosition(1, 0));
                    feed.Margin = new Padding(0, 0, 12, 0);
                }
            }
            finally
            {
                content.ResumeLayout(true);
            }
        }

        content.Resize += (_, _) => LayoutNewsColumns();
        LayoutNewsColumns();

        var releasesLoaded = false;
        var releasesLoading = false;
        async Task LoadReleasesAsync(bool forceRefresh)
        {
            if (releasesLoading || (releasesLoaded && !forceRefresh))
                return;

            releasesLoading = true;
            refreshReleases.Enabled = false;
            emptyTitle.Text = forceRefresh ? "Обновляю выпуски…" : "Загружаю выпуски…";
            emptyDescription.Text = "Запрос только на чтение к публичному GitHub API.";
            sourceStatus.Text = "Соединение с github.com…";

            try
            {
                using var response = await http.GetAsync(
                    "https://api.github.com/repos/iliakuzminoh-prog/NovaCraft-1.14/releases?per_page=8",
                    HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();

                if (response.Content.Headers.ContentLength is long length && length > 2 * 1024 * 1024)
                    throw new InvalidDataException("Ответ списка релизов превышает 2 МБ.");

                var json = await response.Content.ReadAsStringAsync();
                if (json.Length > 2 * 1024 * 1024)
                    throw new InvalidDataException("Ответ списка релизов превышает 2 МБ.");

                var releases = JsonNode.Parse(json) as JsonArray
                    ?? throw new InvalidDataException("GitHub вернул некорректный список релизов.");

                if (page.IsDisposed)
                    return;

                foreach (Control child in releaseCards.Controls.Cast<Control>().ToArray())
                {
                    releaseCards.Controls.Remove(child);
                    child.Dispose();
                }

                var visibleReleases = releases
                    .OfType<JsonObject>()
                    .Where(item => !string.Equals(item["draft"]?.ToString(), "true", StringComparison.OrdinalIgnoreCase))
                    .Take(8)
                    .ToList();

                foreach (var release in visibleReleases)
                {
                    var title = release["name"]?.ToString();
                    if (string.IsNullOrWhiteSpace(title))
                        title = release["tag_name"]?.ToString() ?? "Без названия";

                    var tag = release["tag_name"]?.ToString() ?? "";
                    var published = DateTimeOffset.TryParse(
                        release["published_at"]?.ToString(),
                        out var publishedAt)
                        ? publishedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                        : "Дата публикации не указана";
                    var isPrerelease = string.Equals(
                        release["prerelease"]?.ToString(),
                        "true",
                        StringComparison.OrdinalIgnoreCase);
                    var body = release["body"]?.ToString()?.Trim() ?? "";
                    body = body.Replace("\r", "");
                    if (body.Length > 460)
                        body = body[..457] + "…";
                    if (string.IsNullOrWhiteSpace(body))
                        body = "Для этого выпуска автор не добавил описание.";

                    var releaseUrl = release["html_url"]?.ToString() ?? "";
                    var releaseUri = Uri.TryCreate(releaseUrl, UriKind.Absolute, out var parsedUri) &&
                                     parsedUri.Scheme == Uri.UriSchemeHttps &&
                                     parsedUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                        ? parsedUri
                        : null;

                    var card = new PremiumSurfacePanel
                    {
                        Width = Math.Max(320, releaseCards.ClientSize.Width - 18),
                        Height = 150,
                        BackColor = Color.FromArgb(22, 29, 45),
                        TopColor = Color.FromArgb(30, 40, 62),
                        BottomColor = Color.FromArgb(18, 25, 40),
                        OutlineColor = Color.FromArgb(48, 64, 92),
                        CornerRadius = 12,
                        Padding = new Padding(12),
                        Margin = new Padding(0, 0, 0, 10)
                    };
                    var releaseTitle = new Label
                    {
                        Text = title,
                        Location = new Point(12, 10),
                        Size = new Size(Math.Max(220, card.ClientSize.Width - 150), 24),
                        ForeColor = Color.FromArgb(239, 243, 251),
                        Font = new Font("Segoe UI Semibold", 10.2f, FontStyle.Bold),
                        AutoEllipsis = true,
                        BackColor = Color.Transparent,
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                    };
                    var metadata = new Label
                    {
                        Text = (isPrerelease ? "ПРЕДВАРИТЕЛЬНЫЙ ВЫПУСК" : "СТАБИЛЬНЫЙ ВЫПУСК") +
                               (tag.Length > 0 ? "  ·  " + tag : "") + "  ·  " + published,
                        Location = new Point(12, 36),
                        Size = new Size(Math.Max(220, card.ClientSize.Width - 24), 18),
                        ForeColor = isPrerelease ? Color.FromArgb(232, 178, 106) : Color.FromArgb(120, 202, 160),
                        Font = new Font("Segoe UI Semibold", 7.6f, FontStyle.Bold),
                        AutoEllipsis = true,
                        BackColor = Color.Transparent,
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                    };
                    var descriptionText = new Label
                    {
                        Text = body,
                        Location = new Point(12, 59),
                        Size = new Size(Math.Max(220, card.ClientSize.Width - 24), 50),
                        ForeColor = Color.FromArgb(179, 191, 211),
                        Font = new Font("Segoe UI", 8.8f),
                        AutoEllipsis = true,
                        BackColor = Color.Transparent,
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                    };
                    var openRelease = ModernButton("Открыть выпуск", 140, 30);
                    openRelease.Size = new Size(140, 30);
                    openRelease.Location = new Point(Math.Max(12, card.ClientSize.Width - 152), 112);
                    openRelease.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
                    openRelease.Enabled = releaseUri is not null;
                    openRelease.Click += (_, _) =>
                    {
                        if (releaseUri is null) return;
                        try
                        {
                            Process.Start(new ProcessStartInfo(releaseUri.AbsoluteUri) { UseShellExecute = true });
                        }
                        catch (Exception ex)
                        {
                            Fail("Не удалось открыть страницу выпуска", ex);
                        }
                    };

                    card.Controls.AddRange(new Control[] { releaseTitle, metadata, descriptionText, openRelease });
                    card.Resize += (_, _) =>
                    {
                        releaseTitle.Width = Math.Max(220, card.ClientSize.Width - 24);
                        metadata.Width = Math.Max(220, card.ClientSize.Width - 24);
                        descriptionText.Width = Math.Max(220, card.ClientSize.Width - 24);
                        openRelease.Location = new Point(Math.Max(12, card.ClientSize.Width - openRelease.Width - 12),
                            card.ClientSize.Height - openRelease.Height - 8);
                    };
                    releaseCards.Controls.Add(card);
                }

                emptyTitle.Text = visibleReleases.Count == 0
                    ? "Пока нет опубликованных выпусков"
                    : "Последние выпуски Nova Craft";
                emptyDescription.Text = visibleReleases.Count == 0
                    ? "GitHub ответил успешно, но публичных выпусков пока нет."
                    : "Релизы загружены из репозитория. Предварительные версии помечены отдельно; ничего не устанавливается без действия пользователя.";
                sourceStatus.Text = "GitHub Releases · загружено: " + visibleReleases.Count;
                releasesLoaded = true;
            }
            catch (Exception ex)
            {
                if (page.IsDisposed)
                    return;
                emptyTitle.Text = "Не удалось получить выпуски";
                emptyDescription.Text = "Проверь подключение к GitHub. Ошибка записана в журнал Nova Craft.";
                sourceStatus.Text = "GitHub Releases · ошибка загрузки";
                WriteLog("Не удалось загрузить GitHub Releases: " + ex);
            }
            finally
            {
                releasesLoading = false;
                if (!refreshReleases.IsDisposed)
                    refreshReleases.Enabled = true;
            }
        }

        refreshReleases.Click += async (_, _) => await LoadReleasesAsync(true);
        page.Enter += async (_, _) => await LoadReleasesAsync(false);

        root.Controls.Add(heading, 0, 0);
        root.Controls.Add(content, 0, 1);
        page.Controls.Add(root);
        return page;
    }

TabPage MusicPage()
    {
        var page = new TabPage("Музыка")
        {
            BackColor = Color.FromArgb(13, 16, 25),
            Padding = new Padding(22),
            AutoScroll = true
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 610,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 342));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 174));

        var heading = CreatePremiumPageHeader(
            "Музыка Nova Craft",
            "Встроенная оригинальная тема и локальный плейлист. Файлы не отправляются в интернет.",
            "music");
        heading.Dock = DockStyle.Fill;

        var main = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var playlistCard = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(23, 29, 44),
            TopColor = Color.FromArgb(31, 40, 62),
            BottomColor = Color.FromArgb(20, 27, 43),
            OutlineColor = Color.FromArgb(50, 66, 96),
            CornerRadius = 16,
            Padding = new Padding(14),
            Margin = new Padding(0, 0, 10, 0)
        };
        var playlistLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        playlistLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        playlistLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        playlistLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        playlistLayout.Controls.Add(new Label
        {
            Text = "ПЛЕЙЛИСТ",
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);

        var trackList = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(16, 21, 33),
            ForeColor = Color.FromArgb(228, 235, 246),
            BorderStyle = BorderStyle.None,
            Font = new Font("Segoe UI", 10),
            IntegralHeight = false,
            SelectionMode = SelectionMode.One
        };
        playlistLayout.Controls.Add(trackList, 0, 1);

        var playlistActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 6, 0, 0),
            Margin = Padding.Empty
        };
        var addTracks = ModernButton("+ Добавить файлы", 164, 40);
        var removeTrack = ModernButton("Убрать из списка", 164, 40);
        removeTrack.BackColor = Color.FromArgb(44, 51, 68);
        playlistActions.Controls.Add(addTracks);
        playlistActions.Controls.Add(removeTrack);
        playlistLayout.Controls.Add(playlistActions, 0, 2);
        playlistCard.Controls.Add(playlistLayout);

        var playerCard = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(23, 29, 44),
            TopColor = Color.FromArgb(31, 40, 62),
            BottomColor = Color.FromArgb(20, 27, 43),
            OutlineColor = Color.FromArgb(50, 66, 96),
            CornerRadius = 16,
            Padding = new Padding(16),
            Margin = new Padding(0, 0, 0, 0)
        };
        var playerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        playerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        playerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        playerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        playerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        playerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        playerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        playerLayout.Controls.Add(new Label
        {
            Text = "СЕЙЧАС ИГРАЕТ",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(164, 178, 201),
            Font = new Font("Segoe UI Semibold", 9, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);

        var nowPlaying = new Label
        {
            Text = "Nova Craft — оригинальная тема",
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 13, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        playerLayout.Controls.Add(nowPlaying, 0, 1);

        var primaryControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 5, 0, 0),
            Margin = Padding.Empty
        };
        var previousTrack = ModernButton("◀◀", 48, 42);
        previousTrack.BackColor = Color.FromArgb(44, 51, 68);
        var playPause = ModernButton("▶  Играть", 132, 44);
        var nextTrack = ModernButton("▶▶", 48, 42);
        nextTrack.BackColor = Color.FromArgb(44, 51, 68);
        primaryControls.Controls.Add(previousTrack);
        primaryControls.Controls.Add(playPause);
        primaryControls.Controls.Add(nextTrack);
        playerLayout.Controls.Add(primaryControls, 0, 2);

        var secondaryControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 2, 0, 0),
            Margin = Padding.Empty
        };
        var stopTrack = ModernButton("■  Стоп", 110, 40);
        stopTrack.BackColor = Color.FromArgb(44, 51, 68);
        secondaryControls.Controls.Add(stopTrack);
        playerLayout.Controls.Add(secondaryControls, 0, 3);

        var volumePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        volumePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
        volumePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var volumeLabel = new Label
        {
            Text = "Громкость",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(181, 193, 212),
            Font = new Font("Segoe UI", 8.5f),
            TextAlign = ContentAlignment.MiddleLeft
        };
        var volume = new TrackBar
        {
            Dock = DockStyle.Fill,
            Minimum = 0,
            Maximum = 100,
            Value = 70,
            TickFrequency = 25,
            BackColor = playlistCard.BackColor,
            AutoSize = true
        };
        volumePanel.Controls.Add(volumeLabel, 0, 0);
        volumePanel.Controls.Add(volume, 1, 0);
        playerLayout.Controls.Add(volumePanel, 0, 4);

        var playerStatus = new Label
        {
            Text = "Готово к воспроизведению. Встроенная тема создаётся локально при первом открытии.",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(154, 171, 194),
            Font = new Font("Segoe UI", 8.5f),
            TextAlign = ContentAlignment.TopLeft,
            AutoEllipsis = true
        };
        playerLayout.Controls.Add(playerStatus, 0, 5);
        playerCard.Controls.Add(playerLayout);

        main.Controls.Add(playlistCard, 0, 0);
        main.Controls.Add(playerCard, 1, 0);

        var oggCard = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(23, 29, 44),
            TopColor = Color.FromArgb(31, 40, 62),
            BottomColor = Color.FromArgb(20, 27, 43),
            OutlineColor = Color.FromArgb(50, 66, 96),
            CornerRadius = 16,
            Padding = new Padding(14),
            Margin = new Padding(0, 10, 0, 0)
        };
        oggCard.Controls.Add(new Label
        {
            Text = "МУЗЫКА ВНУТРИ MINECRAFT",
            AutoSize = true,
            Location = new Point(14, 12),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold)
        });
        oggCard.Controls.Add(new Label
        {
            Text = "Отдельный ресурс-пак для Minecraft 1.21.1. Выбери собственный OGG-файл — исходные файлы игры не перезаписываются.",
            AutoSize = false,
            Size = new Size(850, 34),
            Location = new Point(16, 39),
            ForeColor = Color.FromArgb(157, 171, 194),
            Font = new Font("Segoe UI", 8.5f)
        });

        customMusicPath = new TextBox
        {
            Location = new Point(16, 80),
            Height = 34,
            Width = 390,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            ReadOnly = true
        };
        var browse = ModernButton("Выбрать OGG", 136, 40);
        browse.Location = new Point(416, 77);
        browse.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        var installPack = ModernButton("Создать ресурс-пак", 190, 40);
        installPack.Location = new Point(562, 77);
        installPack.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        var packResult = new Label
        {
            Text = "Пакет будет создан в папке resourcepacks выбранной игры.",
            AutoSize = false,
            Size = new Size(850, 25),
            Location = new Point(16, 124),
            ForeColor = Color.FromArgb(157, 171, 194),
            Font = new Font("Segoe UI", 8.5f),
            AutoEllipsis = true
        };

        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Filter = "OGG audio (*.ogg)|*.ogg",
                Title = "Выбери музыкальный файл"
            };
            if (dialog.ShowDialog() == DialogResult.OK)
                customMusicPath.Text = dialog.FileName;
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
                    throw new InvalidOperationException("В этой версии генератор использует pack_format 34 для Minecraft 1.21.1. Выбери эту версию, иначе игра может отклонить ресурс-пак.");

                if (!string.Equals(Path.GetExtension(source), ".ogg", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Для этого ресурс-пака требуется файл OGG.");

                var targetDir = Path.Combine(settings.GameDirectory, "resourcepacks");
                Directory.CreateDirectory(targetDir);
                var target = Path.Combine(targetDir, "NovaCraftCustomMusic.zip");
                var temporary = target + ".tmp";
                if (File.Exists(temporary))
                    File.Delete(temporary);

                using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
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

                File.Move(temporary, target, true);
                packResult.Text = "Ресурс-пак создан: " + target + ". Включи NovaCraftCustomMusic в настройках Minecraft → Ресурс-паки.";
            }
            catch (Exception ex)
            {
                packResult.Text = "Не удалось создать ресурс-пак: " + ex.Message;
            }
        };

        oggCard.Controls.AddRange(new Control[] { customMusicPath, browse, installPack, packResult });

        void LayoutCustomMusicControls()
        {
            var available = Math.Max(520, oggCard.ClientSize.Width);
            installPack.Location = new Point(Math.Max(310, available - installPack.Width - 16), 77);
            browse.Location = new Point(Math.Max(166, installPack.Left - browse.Width - 10), 77);
            customMusicPath.SetBounds(16, 80, Math.Max(150, browse.Left - 28), 34);
            packResult.Width = Math.Max(300, available - 32);

            var description = oggCard.Controls
                .OfType<Label>()
                .FirstOrDefault(label => label.Text.StartsWith("Отдельный ресурс-пак", StringComparison.Ordinal));
            if (description is not null)
                description.Width = Math.Max(300, available - 32);
        }

        oggCard.Resize += (_, _) => LayoutCustomMusicControls();
        LayoutCustomMusicControls();

        root.Controls.Add(heading, 0, 0);
        root.Controls.Add(main, 0, 1);
        root.Controls.Add(oggCard, 0, 2);
        page.Controls.Add(root);

        settings.MusicPlaylist = MusicPlaylistRules.Normalize(settings.MusicPlaylist);
        MusicTrackEntry? builtInTrack = null;

        void SavePlaylist()
        {
            settings.MusicPlaylist = trackList.Items.Cast<MusicTrackEntry>()
                .Where(entry => !entry.IsBuiltIn)
                .Select(entry => entry.FullPath)
                .ToList();
            SettingsService.Save(settings);
        }

        void RefreshPlaylist(int selectedIndex = 0)
        {
            trackList.BeginUpdate();
            try
            {
                trackList.Items.Clear();
                if (builtInTrack is not null)
                    trackList.Items.Add(builtInTrack);

                foreach (var path in settings.MusicPlaylist)
                {
                    if (builtInTrack is not null &&
                        string.Equals(path, builtInTrack.FullPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    trackList.Items.Add(new MusicTrackEntry(path));
                }

                if (trackList.Items.Count > 0)
                    trackList.SelectedIndex = Math.Clamp(selectedIndex, 0, trackList.Items.Count - 1);
            }
            finally
            {
                trackList.EndUpdate();
            }
        }

        void StopPlayback()
        {
            musicPlaybackTimer?.Stop();
            try { localMusicPlayer?.Stop(); } catch { }
            playPause.Text = "▶  Играть";
        }

        void PlayAt(int index)
        {
            if (index < 0 || index >= trackList.Items.Count)
                return;

            var entry = (MusicTrackEntry)trackList.Items[index];
            try
            {
                localMusicPlayer ??= new LocalMusicPlayer();
                localMusicPlayer.Open(entry.FullPath);
                try { localMusicPlayer.SetVolume(volume.Value); }
                catch { /* Some Windows audio drivers do not expose MCI volume control. */ }
                localMusicPlayer.Play();
                trackList.SelectedIndex = index;
                nowPlaying.Text = entry.ToString();
                playerStatus.Text = entry.IsBuiltIn
                    ? "Воспроизводится встроенная оригинальная тема Nova Craft."
                    : "Воспроизводится локальный файл. Он не копируется и не отправляется в сеть.";
                playPause.Text = "Ⅱ  Пауза";

                musicPlaybackTimer ??= new System.Windows.Forms.Timer { Interval = 650 };
                if (!musicTimerInitialized)
                {
                    musicPlaybackTimer.Tick += (_, _) =>
                    {
                        if (localMusicPlayer?.IsOpen != true || trackList.Items.Count == 0)
                            return;
                        try
                        {
                            if (string.Equals(localMusicPlayer.GetMode(), "stopped", StringComparison.OrdinalIgnoreCase))
                            {
                                var next = (trackList.SelectedIndex + 1) % trackList.Items.Count;
                                PlayAt(next);
                            }
                        }
                        catch (Exception ex)
                        {
                            musicPlaybackTimer?.Stop();
                            playPause.Text = "▶  Играть";
                            playerStatus.Text = "Проигрыватель остановлен: " + ex.Message;
                        }
                    };
                    musicTimerInitialized = true;
                }
                musicPlaybackTimer.Start();
            }
            catch (Exception ex)
            {
                musicPlaybackTimer?.Stop();
                playPause.Text = "▶  Играть";
                playerStatus.Text = "Не удалось воспроизвести трек: " + ex.Message;
            }
        }

        addTracks.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Filter = "Музыка MP3/WAV (*.mp3;*.wav)|*.mp3;*.wav",
                Title = "Добавить музыку в плейлист",
                Multiselect = true
            };
            if (dialog.ShowDialog() != DialogResult.OK)
                return;

            var existing = settings.MusicPlaylist.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in dialog.FileNames)
            {
                try { existing.Add(MusicPlaylistRules.ValidateExistingFile(path)); }
                catch (Exception ex) { playerStatus.Text = ex.Message; }
            }

            settings.MusicPlaylist = existing.ToList();
            RefreshPlaylist(trackList.SelectedIndex < 0 ? 0 : trackList.SelectedIndex);
            SavePlaylist();
        };

        removeTrack.Click += (_, _) =>
        {
            if (trackList.SelectedItem is not MusicTrackEntry entry)
                return;
            if (entry.IsBuiltIn)
            {
                playerStatus.Text = "Встроенная тема защищена от случайного удаления. Её можно просто не включать.";
                return;
            }

            var index = trackList.SelectedIndex;
            if (string.Equals(localMusicPlayer?.CurrentPath, entry.FullPath, StringComparison.OrdinalIgnoreCase))
                StopPlayback();

            settings.MusicPlaylist.RemoveAll(path =>
                string.Equals(path, entry.FullPath, StringComparison.OrdinalIgnoreCase));
            RefreshPlaylist(Math.Max(0, index - 1));
            SavePlaylist();
        };

        trackList.DoubleClick += (_, _) => PlayAt(trackList.SelectedIndex);

        previousTrack.Click += (_, _) =>
        {
            if (trackList.Items.Count == 0) return;
            var current = trackList.SelectedIndex < 0 ? 0 : trackList.SelectedIndex;
            PlayAt((current - 1 + trackList.Items.Count) % trackList.Items.Count);
        };

        nextTrack.Click += (_, _) =>
        {
            if (trackList.Items.Count == 0) return;
            var current = trackList.SelectedIndex < 0 ? -1 : trackList.SelectedIndex;
            PlayAt((current + 1) % trackList.Items.Count);
        };

        playPause.Click += (_, _) =>
        {
            if (trackList.SelectedIndex < 0)
            {
                playerStatus.Text = "Плейлист пуст. Добавь MP3 или WAV-файл.";
                return;
            }

            var selected = (MusicTrackEntry)trackList.SelectedItem!;
            if (localMusicPlayer?.IsOpen == true &&
                string.Equals(localMusicPlayer.CurrentPath, selected.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var mode = localMusicPlayer.GetMode();
                    if (string.Equals(mode, "playing", StringComparison.OrdinalIgnoreCase))
                    {
                        localMusicPlayer.Pause();
                        playPause.Text = "▶  Продолжить";
                        musicPlaybackTimer?.Stop();
                        return;
                    }

                    if (string.Equals(mode, "paused", StringComparison.OrdinalIgnoreCase))
                    {
                        localMusicPlayer.Resume();
                        playPause.Text = "Ⅱ  Пауза";
                        musicPlaybackTimer?.Start();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    playerStatus.Text = "Ошибка управления воспроизведением: " + ex.Message;
                    return;
                }
            }

            PlayAt(trackList.SelectedIndex);
        };

        stopTrack.Click += (_, _) =>
        {
            StopPlayback();
            playerStatus.Text = "Воспроизведение остановлено.";
        };

        volume.Scroll += (_, _) =>
        {
            if (localMusicPlayer?.IsOpen != true)
                return;
            try { localMusicPlayer.SetVolume(volume.Value); }
            catch (Exception ex) { playerStatus.Text = "Регулировка громкости недоступна: " + ex.Message; }
        };

        async Task InitializeBuiltInThemeAsync()
        {
            playPause.Enabled = false;
            playerStatus.Text = "Создаю локальную оригинальную тему…";
            try
            {
                var path = await Task.Run(OriginalThemeGenerator.EnsureCreated);
                if (page.IsDisposed)
                    return;

                builtInTrack = new MusicTrackEntry(path, IsBuiltIn: true);
                RefreshPlaylist();
                playPause.Enabled = true;
                playerStatus.Text = "Тема готова. Нажми «Играть», чтобы прослушать её; звук не включается сам.";
            }
            catch (Exception ex)
            {
                if (page.IsDisposed)
                    return;
                playPause.Enabled = true;
                playerStatus.Text = "Не удалось создать встроенную тему: " + ex.Message;
                WriteLog("Создание встроенной музыкальной темы: " + ex);
            }
        }

        _ = InitializeBuiltInThemeAsync();
        return page;
    }
}
