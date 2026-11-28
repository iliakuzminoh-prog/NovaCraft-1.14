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

        var top = new Panel { Dock = DockStyle.Top, Height = 164, BackColor = Color.FromArgb(12,14,23) };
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

        var manageInstalled = ModernButton("Установленные моды", 174, 32);
        manageInstalled.Location = new Point(4, 121);
        manageInstalled.Click += (_, _) =>
        {
            try
            {
                ResolveActiveInstance();
                var selectedGame = version.SelectedItem?.ToString() ?? settings.LastVersion;
                using var dialog = new ModrinthInstalledModsDialog(
                    Path.Combine(settings.GameDirectory, "mods"),
                    selectedGame,
                    settings.ModLoader);
                dialog.ShowDialog(this);
            }
            catch (Exception ex)
            {
                Fail("Не удалось открыть список установленных модов", ex);
            }
        };
        manageInstalled.Enabled = source.SelectedIndex == 0;

        top.Controls.AddRange(new Control[] { search, searchButton, modLoader, sort, source, manageInstalled });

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
        source.SelectedIndexChanged += async (_, _) =>
        {
            manageInstalled.Enabled = source.SelectedIndex == 0;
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
}
