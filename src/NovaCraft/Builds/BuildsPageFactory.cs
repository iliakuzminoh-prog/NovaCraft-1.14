using System.Diagnostics;
using System.Drawing;
using NovaCraft.Builds;
using NovaCraft.Services;

namespace NovaCraft;

internal static class BuildsPageFactory
{
    public static TabPage Create(
        LauncherSettings settings,
        ComboBox version,
        ComboBox gameLoader,
        NumericUpDown ram,
        CheckBox boost,
        TextBox gameDir,
        NumericUpDown? widthInput,
        NumericUpDown? heightInput,
        CheckBox? fullScreenInput,
        TextBox? jvmArgsInput,
        TextBox? javaPathOverrideInput,
        ComboBox? homeQuickVersion,
        ComboBox? homeQuickLoader,
        Action saveSettings,
        Action<string> setStatus,
        Func<Task> launchAsync,
        Func<Task<BuildProfile?>> importMrpackAsync,
        Func<Task<BuildProfile?>> importCurseForgePackAsync,
        Func<BuildProfile, Task> exportMrpackAsync,
        Action? refreshProfileSummary = null)
    {
        var p = new TabPage("Сборки")
        {
            BackColor = Color.FromArgb(13, 15, 25),
            Padding = new Padding(20),
            AutoScroll = true
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var heading = MainForm.CreatePremiumPageHeader(
            "Мои сборки",
            "Отдельные профили Minecraft, загрузчика, памяти и папки каждой сборки.",
            "builds");
        heading.Dock = DockStyle.Fill;
        heading.Margin = new Padding(0, 0, 0, 14);

        var store = new BuildProfileStore(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCraft", "builds.json"));
        var instanceStore = new InstanceStore(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCraft"));

        var builds = store.Load().ToList();
        MigrateLegacyProfiles();

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 0, 0, 12),
            BackColor = Color.Transparent
        };

        var name = new TextBox
        {
            PlaceholderText = "Название новой сборки",
            Width = 250,
            Height = 34,
            Margin = new Padding(0, 0, 8, 0)
        };
        var add = MakeButton("＋  Создать", SystemIcons.Application, 130);
        var importPack = MakeButton("Импорт Modrinth .mrpack", SystemIcons.Application, 190);
        var importCurseForgePack = MakeButton("Импорт CurseForge .zip", SystemIcons.Application, 190);
        var buildSearch = new TextBox
        {
            PlaceholderText = "Поиск по сборкам…",
            Width = 205,
            Height = 34,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(20, 27, 42),
            ForeColor = Color.FromArgb(229, 236, 248),
            Font = new Font("Segoe UI", 9f),
            Margin = new Padding(0, 0, 7, 0)
        };
        var buildLoaderFilter = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Width = 142,
            BackColor = Color.FromArgb(20, 27, 42),
            ForeColor = Color.FromArgb(229, 236, 248),
            Font = new Font("Segoe UI", 8.8f),
            Margin = new Padding(0, 0, 7, 0)
        };
        buildLoaderFilter.Items.AddRange(new object[]
        {
            "Все загрузчики", "Vanilla", "Fabric", "Forge", "NeoForge", "Quilt"
        });
        buildLoaderFilter.SelectedIndex = 0;

        var buildSort = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Width = 162,
            BackColor = Color.FromArgb(20, 27, 42),
            ForeColor = Color.FromArgb(229, 236, 248),
            Font = new Font("Segoe UI", 8.8f),
            Margin = new Padding(0, 0, 7, 0)
        };
        buildSort.Items.AddRange(new object[]
        {
            "Закреплённые и избранные", "Название А–Я", "Версия Minecraft", "Загрузчик",
            "Память RAM", "Последний запуск", "Время игры"
        });
        buildSort.SelectedIndex = 0;

        var groupFilter = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Width = 142,
            BackColor = Color.FromArgb(20, 27, 42),
            ForeColor = Color.FromArgb(229, 236, 248),
            Font = new Font("Segoe UI", 8.8f),
            Margin = new Padding(0, 0, 7, 0)
        };
        groupFilter.Items.Add("Все группы");
        foreach (var group in builds.Select(item => item.Group.Trim())
                     .Where(value => value.Length > 0)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase))
            groupFilter.Items.Add(group);
        groupFilter.SelectedIndex = 0;

        var pinnedOnly = new CheckBox
        {
            Text = "Только закреплённые",
            AutoSize = true,
            ForeColor = Color.Gainsboro,
            Margin = new Padding(8, 8, 0, 0)
        };

        var viewMode = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Width = 120,
            BackColor = Color.FromArgb(20, 27, 42),
            ForeColor = Color.FromArgb(229, 236, 248),
            Font = new Font("Segoe UI", 8.8f),
            Margin = new Padding(0, 0, 7, 0)
        };
        viewMode.Items.AddRange(new object[] { "Карточки", "Список" });
        viewMode.SelectedIndex = 0;
        var isGridView = true;
        var refreshingGroups = false;

        var favoriteOnly = new CheckBox
        {
            Text = "Только избранные",
            AutoSize = true,
            ForeColor = Color.Gainsboro,
            Margin = new Padding(8, 8, 0, 0)
        };
        var buildCount = new Label
        {
            Text = "0 сборок",
            AutoSize = true,
            ForeColor = Color.FromArgb(150, 168, 195),
            Font = new Font("Segoe UI", 8.5f),
            Margin = new Padding(8, 8, 8, 0)
        };
        var pendingCopiesButton = MakeButton("Незавершённые копии", SystemIcons.Warning, 178);
        pendingCopiesButton.Visible = false;
        var cancelCloneButton = MakeButton("Отменить копирование", SystemIcons.Warning, 172);
        cancelCloneButton.Visible = false;
        CancellationTokenSource? activeCloneCancellation = null;

        cancelCloneButton.Click += (_, _) =>
        {
            if (activeCloneCancellation is null || activeCloneCancellation.IsCancellationRequested)
                return;

            cancelCloneButton.Enabled = false;
            activeCloneCancellation.Cancel();
            setStatus("Отмена копирования… Очищается только новая частичная копия.");
        };

        toolbar.Controls.Add(buildSearch);
        toolbar.Controls.Add(buildLoaderFilter);
        toolbar.Controls.Add(groupFilter);
        toolbar.Controls.Add(buildSort);
        toolbar.Controls.Add(favoriteOnly);
        toolbar.Controls.Add(pinnedOnly);
        toolbar.Controls.Add(viewMode);
        toolbar.Controls.Add(buildCount);
        toolbar.Controls.Add(name);
        toolbar.Controls.Add(add);
        toolbar.Controls.Add(importPack);
        toolbar.Controls.Add(importCurseForgePack);
        toolbar.Controls.Add(pendingCopiesButton);
        toolbar.Controls.Add(cancelCloneButton);

        var list = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 0, 8, 20),
            BackColor = Color.Transparent
        };

        var pinnedSidebar = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 12, 0),
            Padding = new Padding(10),
            BackColor = Color.FromArgb(19, 26, 42),
            TopColor = Color.FromArgb(29, 39, 60),
            BottomColor = Color.FromArgb(17, 24, 39),
            OutlineColor = Color.FromArgb(47, 63, 91),
            CornerRadius = 16
        };
        var pinnedLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        pinnedLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        pinnedLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var pinnedHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = new Padding(3, 0, 3, 4)
        };
        pinnedHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pinnedHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pinnedHeader.Controls.Add(new Label
        {
            Text = "ЗАКРЕПЛЕНО",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(197, 208, 227),
            Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        }, 0, 0);
        var pinnedCount = new Label
        {
            Text = "0",
            AutoSize = true,
            ForeColor = Color.FromArgb(158, 177, 205),
            Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleRight,
            Margin = new Padding(3, 0, 0, 0)
        };
        pinnedHeader.Controls.Add(pinnedCount, 1, 0);
        var pinnedList = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            WrapContents = false,
            FlowDirection = FlowDirection.TopDown,
            BackColor = Color.Transparent,
            Padding = new Padding(1, 2, 1, 8),
            Margin = Padding.Empty
        };
        pinnedLayout.Controls.Add(pinnedHeader, 0, 0);
        pinnedLayout.Controls.Add(pinnedList, 0, 1);
        pinnedSidebar.Controls.Add(pinnedLayout);

        var buildContent = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        buildContent.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 192));
        buildContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buildContent.Controls.Add(pinnedSidebar, 0, 0);
        buildContent.Controls.Add(list, 1, 0);

        void UpdatePinnedSidebarVisibility()
        {
            var showSidebar = p.ClientSize.Width >= 1100;
            pinnedSidebar.Visible = showSidebar;
            buildContent.ColumnStyles[0].Width = showSidebar ? 192 : 0;
        }

        root.Controls.Add(heading, 0, 0);
        root.Controls.Add(toolbar, 0, 1);
        root.Controls.Add(buildContent, 0, 2);
        p.Controls.Add(root);
        p.Resize += (_, _) => UpdatePinnedSidebarVisibility();
        UpdatePinnedSidebarVisibility();

        void RefreshGroupFilter()
        {
            var selected = groupFilter.SelectedItem?.ToString() ?? "Все группы";
            var groups = builds.Select(item => item.Group.Trim())
                .Where(value => value.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();

            refreshingGroups = true;
            try
            {
                groupFilter.BeginUpdate();
                groupFilter.Items.Clear();
                groupFilter.Items.Add("Все группы");
                foreach (var group in groups)
                    groupFilter.Items.Add(group);
                groupFilter.SelectedItem = groupFilter.Items.Contains(selected)
                    ? selected
                    : "Все группы";
            }
            finally
            {
                groupFilter.EndUpdate();
                refreshingGroups = false;
            }
        }

        viewMode.SelectedIndexChanged += (_, _) =>
        {
            isGridView = viewMode.SelectedIndex == 0;
            list.WrapContents = isGridView;
            list.FlowDirection = isGridView ? FlowDirection.LeftToRight : FlowDirection.TopDown;
            Refresh();
        };
        buildSearch.TextChanged += (_, _) => Refresh();
        buildLoaderFilter.SelectedIndexChanged += (_, _) => Refresh();
        buildSort.SelectedIndexChanged += (_, _) => Refresh();
        favoriteOnly.CheckedChanged += (_, _) => Refresh();
        pinnedOnly.CheckedChanged += (_, _) => Refresh();
        groupFilter.SelectedIndexChanged += (_, _) =>
        {
            if (!refreshingGroups)
                Refresh();
        };
        list.SizeChanged += (_, _) =>
        {
            if (isGridView || list.IsDisposed)
                return;

            var targetWidth = Math.Max(620, list.ClientSize.Width - 30);
            foreach (Control child in list.Controls)
            {
                if (child is PremiumSurfacePanel card && card.Width != targetWidth)
                    card.Width = targetWidth;
            }
        };

        void RefreshPendingCopiesButton()
        {
            var pendingCount = instanceStore.ListPending().Count;
            pendingCopiesButton.Text = "Незавершённые копии (" + pendingCount + ")";
            pendingCopiesButton.Visible = pendingCount > 0;
        }

        void RestoreComboSelection(ComboBox combo, string? selected)
        {
            if (combo.IsDisposed)
                return;

            if (string.IsNullOrWhiteSpace(selected))
            {
                combo.SelectedIndex = -1;
                return;
            }

            if (!combo.Items.Contains(selected))
                combo.Items.Add(selected);
            combo.SelectedItem = selected;
        }

        void Persist()
        {
            store.Save(builds);
            saveSettings();
        }

        void LaunchBuild(BuildProfile build)
        {
            if (!version.Items.Contains(build.MinecraftVersion))
                version.Items.Add(build.MinecraftVersion);
            version.SelectedItem = build.MinecraftVersion;

            var loaderLabel = LoaderIds.ToDisplay(build.Loader);
            if (gameLoader.Items.Contains(loaderLabel))
                gameLoader.SelectedItem = loaderLabel;

            if (homeQuickVersion is { IsDisposed: false })
            {
                if (!homeQuickVersion.Items.Contains(build.MinecraftVersion))
                    homeQuickVersion.Items.Add(build.MinecraftVersion);
                homeQuickVersion.SelectedItem = build.MinecraftVersion;
            }

            if (homeQuickLoader is { IsDisposed: false } && homeQuickLoader.Items.Contains(loaderLabel))
                homeQuickLoader.SelectedItem = loaderLabel;

            ram.Value = Math.Clamp(build.MaximumRamMb, (int)ram.Minimum, (int)ram.Maximum);
            boost.Checked = build.FpsBoost;
            gameDir.Text = build.GameDirectory;
            if (widthInput is not null)
                widthInput.Value = Math.Clamp((decimal)build.ScreenWidth, widthInput.Minimum, widthInput.Maximum);
            if (heightInput is not null)
                heightInput.Value = Math.Clamp((decimal)build.ScreenHeight, heightInput.Minimum, heightInput.Maximum);
            if (fullScreenInput is not null)
                fullScreenInput.Checked = build.FullScreen;
            if (javaPathOverrideInput is not null)
                javaPathOverrideInput.Text = build.JavaPathOverride;
            if (jvmArgsInput is not null)
                jvmArgsInput.Text = build.ExtraJvmArguments;

            BuildProfileLaunch.Apply(settings, build);
            refreshProfileSummary?.Invoke();
            Persist();
            Refresh();
        }

        void RefreshPinnedRail(IReadOnlyCollection<BuildProfile> readyBuilds)
        {
            pinnedList.SuspendLayout();
            try
            {
                for (var index = pinnedList.Controls.Count - 1; index >= 0; index--)
                {
                    var child = pinnedList.Controls[index];
                    pinnedList.Controls.RemoveAt(index);
                    child.Dispose();
                }

                var pinned = readyBuilds
                    .Where(build => build.Pinned)
                    .OrderByDescending(build => build.Favorite)
                    .ThenBy(build => build.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToArray();

                pinnedCount.Text = pinned.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (pinned.Length == 0)
                {
                    pinnedList.Controls.Add(new Label
                    {
                        Text = "Здесь появятся сборки, которые ты закрепишь на карточках.",
                        AutoSize = false,
                        Size = new Size(154, 76),
                        ForeColor = Color.FromArgb(132, 148, 173),
                        Font = new Font("Segoe UI", 8.2f),
                        TextAlign = ContentAlignment.TopLeft,
                        Margin = new Padding(2, 8, 2, 4)
                    });
                    return;
                }

                foreach (var build in pinned)
                {
                    var isActive = string.Equals(
                        settings.ActiveBuildId,
                        build.Id,
                        StringComparison.OrdinalIgnoreCase);
                    var loaderAccent = LoaderAccent(build.Loader);
                    var quickSelect = new Button
                    {
                        Text = (isActive ? "●  " : "◆  ") + build.Name + Environment.NewLine +
                               build.MinecraftVersion + " · " + build.DisplayLoader,
                        Size = new Size(160, 62),
                        FlatStyle = FlatStyle.Flat,
                        BackColor = isActive
                            ? Color.FromArgb(40, 45, 70)
                            : Color.FromArgb(24, 33, 51),
                        ForeColor = Color.FromArgb(229, 236, 248),
                        Font = new Font("Segoe UI Semibold", 8.1f, FontStyle.Bold),
                        TextAlign = ContentAlignment.MiddleLeft,
                        Padding = new Padding(8, 3, 5, 3),
                        Margin = new Padding(0, 0, 0, 7),
                        Cursor = Cursors.Hand,
                        UseVisualStyleBackColor = false,
                        AccessibleName = "Выбрать закреплённую сборку " + build.Name,
                        AccessibleDescription = build.MinecraftVersion + " · " + build.DisplayLoader
                    };
                    quickSelect.FlatAppearance.BorderSize = isActive ? 2 : 1;
                    quickSelect.FlatAppearance.BorderColor = isActive
                        ? Color.FromArgb(139, 119, 239)
                        : Color.FromArgb(61, 80, 111);
                    quickSelect.FlatAppearance.MouseOverBackColor = Color.FromArgb(47, 57, 84);
                    quickSelect.Click += (_, _) =>
                    {
                        try
                        {
                            LaunchBuild(build);
                            setStatus("Выбрана сборка «" + build.Name + "». Нажми «Запустить», чтобы открыть Minecraft.");
                        }
                        catch (Exception ex)
                        {
                            setStatus("Не удалось выбрать сборку «" + build.Name + "»: " + ex.Message);
                        }
                    };
                    quickSelect.Paint += (_, e) =>
                    {
                        var bounds = new Rectangle(2, 9, 3, quickSelect.Height - 18);
                        using var brush = new SolidBrush(loaderAccent);
                        e.Graphics.FillRectangle(brush, bounds);
                    };
                    pinnedList.Controls.Add(quickSelect);
                }
            }
            finally
            {
                pinnedList.ResumeLayout();
            }
        }

        static Color LoaderAccent(string loader) => LoaderIds.Normalize(loader) switch
        {
            "fabric" => Color.FromArgb(119, 207, 160),
            "forge" => Color.FromArgb(230, 170, 119),
            "neoforge" => Color.FromArgb(232, 139, 157),
            "quilt" => Color.FromArgb(190, 162, 244),
            _ => Color.FromArgb(171, 194, 224)
        };

        void Refresh()
        {
            list.SuspendLayout();
            try
            {
                for (var index = list.Controls.Count - 1; index >= 0; index--)
                {
                    var child = list.Controls[index];
                    list.Controls.RemoveAt(index);
                    child.Dispose();
                }
            }
            finally
            {
                list.ResumeLayout();
            }

            list.SuspendLayout();

            RefreshGroupFilter();
            var readyBuilds = builds
                .Where(build => !instanceStore.IsPending(build.Id))
                .ToList();
            RefreshPinnedRail(readyBuilds);
            var selectedLoaderId = buildLoaderFilter.SelectedIndex <= 0
                ? null
                : LoaderIds.FromDisplay(buildLoaderFilter.SelectedItem?.ToString() ?? "");
            var selectedGroup = groupFilter.SelectedIndex <= 0
                ? null
                : groupFilter.SelectedItem?.ToString();
            var sortOrder = buildSort.SelectedIndex switch
            {
                1 => BuildSortOrder.Name,
                2 => BuildSortOrder.MinecraftVersion,
                3 => BuildSortOrder.Loader,
                4 => BuildSortOrder.MaximumRam,
                5 => BuildSortOrder.LastPlayed,
                6 => BuildSortOrder.PlayTime,
                _ => BuildSortOrder.FavoritesFirst
            };
            var visible = BuildProfileQuery.FilterAndSort(
                readyBuilds,
                buildSearch.Text,
                selectedLoaderId,
                favoriteOnly.Checked,
                sortOrder,
                selectedGroup,
                pinnedOnly.Checked);

            buildCount.Text = "Показано " + visible.Count + " из " + readyBuilds.Count;

            if (visible.Count == 0)
            {
                var emptyMessage = readyBuilds.Count == 0
                    ? "Сборок пока нет. Создай первую выше."
                    : !string.IsNullOrWhiteSpace(buildSearch.Text)
                        ? "По запросу ничего не найдено."
                        : favoriteOnly.Checked
                            ? "Нет избранных сборок с выбранными условиями."
                            : pinnedOnly.Checked
                                ? "Нет закреплённых сборок с выбранными условиями."
                                : selectedGroup is not null
                                    ? "В этой группе нет сборок с выбранными условиями."
                                    : buildLoaderFilter.SelectedIndex > 0
                                        ? "Сборок с этим загрузчиком не найдено."
                                        : "Нет сборок, подходящих под выбранные фильтры.";

                list.Controls.Add(new Label
                {
                    Text = emptyMessage,
                    AutoSize = true,
                    ForeColor = Color.Silver,
                    Font = new Font("Segoe UI", 11),
                    Padding = new Padding(8, 18, 8, 18)
                });
            }

            foreach (var build in visible)
                list.Controls.Add(CreateCard(build));

            list.ResumeLayout();
        }

        async Task UpdateStorageUsageAsync(
            Control owner,
            Label target,
            string directory,
            string originalText)
        {
            try
            {
                var usage = await BuildStorageUsageService.EstimateAsync(directory);
                if (owner.IsDisposed || !owner.IsHandleCreated)
                    return;

                owner.BeginInvoke(new Action(() =>
                {
                    if (owner.IsDisposed || target.IsDisposed)
                        return;

                    var detail = usage.Complete
                        ? FormatBytes(usage.TotalBytes) + " · " + usage.FilesScanned + " файлов"
                        : FormatBytes(usage.TotalBytes) + " · оценка неполная";
                    target.Text = originalText + Environment.NewLine + "Размер сборки: " + detail;
                }));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!owner.IsDisposed && owner.IsHandleCreated)
                {
                    try
                    {
                        owner.BeginInvoke(new Action(() =>
                        {
                            if (!owner.IsDisposed && !target.IsDisposed)
                                target.Text = originalText + Environment.NewLine + "Размер сборки: ошибка оценки";
                        }));
                    }
                    catch (InvalidOperationException) { }
                }

                setStatus("Не удалось оценить размер сборки: " + ex.Message);
            }
        }

        BuildCloneOptions? ShowCloneOptionsDialog()
        {
            using var dialog = new Form
            {
                Text = "Создание копии сборки",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                Width = 570,
                Height = 650,
                BackColor = Color.FromArgb(17, 21, 34),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f)
            };

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(18),
                BackColor = Color.Transparent
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));

            var intro = new Label
            {
                Dock = DockStyle.Fill,
                Text = "Выбери данные, которые нужно перенести в отдельную папку новой сборки.",
                ForeColor = Color.FromArgb(205, 214, 231),
                Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft
            };

            var optionsPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(8, 10, 8, 8),
                BackColor = Color.FromArgb(22, 29, 46)
            };

            CheckBox AddOption(string text, bool isChecked)
            {
                var option = new CheckBox
                {
                    Text = text,
                    Checked = isChecked,
                    AutoSize = true,
                    MaximumSize = new Size(480, 0),
                    ForeColor = Color.FromArgb(226, 232, 243),
                    Font = new Font("Segoe UI", 9.2f),
                    Margin = new Padding(4, 6, 4, 8),
                    BackColor = Color.Transparent
                };
                optionsPanel.Controls.Add(option);
                return option;
            }

            var mods = AddOption("Моды — папка mods", true);
            var configs = AddOption("Конфигурации — config, defaultconfigs, kubejs и scripts", true);
            var resourcePacks = AddOption("Пакеты ресурсов — resourcepacks", true);
            var shaderPacks = AddOption("Шейдеры — shaderpacks", false);
            var worlds = AddOption("Миры и сохранения — saves, включая датапаки миров", false);
            var screenshots = AddOption("Скриншоты — screenshots", false);
            var clientSettings = AddOption("Настройки клиента — options.txt и настройки графических модов", true);
            var serverList = AddOption("Список серверов — servers.dat (содержит адреса серверов)", false);

            var note = new Label
            {
                Dock = DockStyle.Fill,
                Text = "Исходная сборка не изменяется. Миры и скриншоты могут занимать много места. Список серверов переносится только по отдельному выбору.",
                ForeColor = Color.FromArgb(162, 176, 200),
                Font = new Font("Segoe UI", 8.5f),
                TextAlign = ContentAlignment.MiddleLeft
            };

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                BackColor = Color.Transparent,
                Padding = new Padding(0, 5, 0, 0)
            };
            var create = new Button
            {
                Text = "Создать копию",
                Width = 142,
                Height = 36,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(111, 83, 224),
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
                UseVisualStyleBackColor = false,
                Margin = new Padding(8, 0, 0, 0)
            };
            create.FlatAppearance.BorderSize = 0;
            create.FlatAppearance.MouseOverBackColor = Color.FromArgb(133, 108, 238);
            create.Click += (_, _) =>
            {
                dialog.DialogResult = DialogResult.OK;
                dialog.Close();
            };

            var cancel = new Button
            {
                Text = "Отмена",
                Width = 104,
                Height = 36,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(38, 48, 70),
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
                UseVisualStyleBackColor = false,
                DialogResult = DialogResult.Cancel
            };
            cancel.FlatAppearance.BorderSize = 1;
            cancel.FlatAppearance.BorderColor = Color.FromArgb(76, 91, 119);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(create);

            root.Controls.Add(intro, 0, 0);
            root.Controls.Add(optionsPanel, 0, 1);
            root.Controls.Add(note, 0, 2);
            root.Controls.Add(buttons, 0, 3);
            dialog.Controls.Add(root);
            dialog.AcceptButton = create;
            dialog.CancelButton = cancel;

            var owner = p.FindForm();
            var dialogResult = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (dialogResult != DialogResult.OK)
                return null;

            return new BuildCloneOptions
            {
                CopyMods = mods.Checked,
                CopyConfigs = configs.Checked,
                CopyResourcePacks = resourcePacks.Checked,
                CopyShaderPacks = shaderPacks.Checked,
                CopyWorlds = worlds.Checked,
                CopyScreenshots = screenshots.Checked,
                CopyClientSettings = clientSettings.Checked,
                CopyServerList = serverList.Checked
            };
        }

        (string Name, string Version, string Loader, int RamMb, bool FpsBoost)? ShowCreateBuildDialog()
        {
            (string Name, string Version, string Loader, int RamMb, bool FpsBoost)? result = null;

            using var dialog = new Form
            {
                Text = "Новая сборка · NovaCraft",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                Width = 600,
                Height = 520,
                BackColor = Color.FromArgb(15, 19, 31),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f),
                AutoScaleMode = AutoScaleMode.Dpi
            };

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(16),
                BackColor = Color.Transparent
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));

            var header = new PremiumSurfacePanel
            {
                Dock = DockStyle.Fill,
                TopColor = Color.FromArgb(40, 47, 77),
                BottomColor = Color.FromArgb(24, 31, 51),
                OutlineColor = Color.FromArgb(80, 95, 137),
                CornerRadius = 13,
                Padding = new Padding(15, 7, 15, 6),
                Margin = new Padding(0, 0, 0, 8)
            };
            header.Controls.Add(new Label
            {
                Text = "СОЗДАНИЕ СБОРКИ",
                AutoSize = true,
                Location = new Point(2, 3),
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 12.5f, FontStyle.Bold)
            });
            header.Controls.Add(new Label
            {
                Text = "Выбери конфигурацию Minecraft и параметры запуска.",
                AutoSize = true,
                Location = new Point(4, 31),
                ForeColor = Color.FromArgb(173, 190, 219),
                Font = new Font("Segoe UI", 8.4f)
            });

            var surface = new PremiumSurfacePanel
            {
                Dock = DockStyle.Fill,
                TopColor = Color.FromArgb(29, 38, 58),
                BottomColor = Color.FromArgb(18, 25, 40),
                OutlineColor = Color.FromArgb(55, 72, 103),
                CornerRadius = 13,
                Padding = new Padding(15, 10, 15, 8),
                Margin = new Padding(0, 0, 0, 8)
            };
            var fields = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 5,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 146));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 5; i++)
                fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

            void AddField(string caption, Control control, int row)
            {
                fields.Controls.Add(new Label
                {
                    Text = caption,
                    Dock = DockStyle.Fill,
                    ForeColor = Color.FromArgb(177, 193, 217),
                    Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
                    TextAlign = ContentAlignment.MiddleLeft,
                    Margin = new Padding(0, 0, 8, 3)
                }, 0, row);
                control.Dock = DockStyle.Fill;
                control.Margin = new Padding(0, 3, 0, 5);
                fields.Controls.Add(control, 1, row);
            }

            var buildNameInput = new TextBox
            {
                Text = string.IsNullOrWhiteSpace(name.Text)
                    ? "Моя сборка " + (builds.Count + 1)
                    : name.Text.Trim(),
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(13, 19, 31),
                ForeColor = Color.FromArgb(238, 244, 253),
                Font = new Font("Segoe UI", 9.2f)
            };

            var versionChoice = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(18, 27, 43),
                ForeColor = Color.FromArgb(238, 244, 253),
                Font = new Font("Segoe UI", 9.1f),
                IntegralHeight = false,
                MaxDropDownItems = 18
            };
            var knownVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in version.Items)
            {
                var id = item?.ToString();
                if (!string.IsNullOrWhiteSpace(id) && knownVersions.Add(id))
                    versionChoice.Items.Add(id);
            }

            var suggestedVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
            if (!string.IsNullOrWhiteSpace(suggestedVersion) && knownVersions.Add(suggestedVersion))
                versionChoice.Items.Add(suggestedVersion);
            if (!string.IsNullOrWhiteSpace(suggestedVersion) && versionChoice.Items.Contains(suggestedVersion))
                versionChoice.SelectedItem = suggestedVersion;
            else if (versionChoice.Items.Count > 0)
                versionChoice.SelectedIndex = 0;

            var loaderChoice = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(18, 27, 43),
                ForeColor = Color.FromArgb(238, 244, 253),
                Font = new Font("Segoe UI", 9.1f),
                IntegralHeight = false
            };
            loaderChoice.Items.AddRange(new object[] { "Vanilla", "Fabric", "Forge", "NeoForge", "Quilt" });
            var currentLoader = gameLoader.SelectedItem?.ToString();
            loaderChoice.SelectedItem = new[] { "Vanilla", "Fabric", "Forge", "NeoForge", "Quilt" }
                .FirstOrDefault(item => string.Equals(item, currentLoader, StringComparison.OrdinalIgnoreCase))
                ?? LoaderIds.ToDisplay(LoaderIds.Normalize(settings.ModLoader));

            var ramChoice = new NumericUpDown
            {
                Minimum = ram.Minimum,
                Maximum = ram.Maximum,
                Value = Math.Clamp(settings.MaximumRamMb, (int)ram.Minimum, (int)ram.Maximum),
                Increment = 256,
                ThousandsSeparator = true,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(18, 27, 43),
                ForeColor = Color.FromArgb(238, 244, 253),
                Font = new Font("Segoe UI", 9.1f)
            };
            var fpsChoice = new CheckBox
            {
                Text = "Оптимизированные параметры Java",
                Checked = settings.FpsBoost,
                AutoSize = false,
                ForeColor = Color.FromArgb(225, 233, 247),
                Font = new Font("Segoe UI", 9f),
                TextAlign = ContentAlignment.MiddleLeft
            };

            AddField("НАЗВАНИЕ", buildNameInput, 0);
            AddField("MINECRAFT", versionChoice, 1);
            AddField("ЗАГРУЗЧИК", loaderChoice, 2);
            AddField("ОЗУ · МБ", ramChoice, 3);
            AddField("ПРОИЗВОДИТЕЛЬНОСТЬ", fpsChoice, 4);
            surface.Controls.Add(fields);

            var summary = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Color.FromArgb(185, 202, 228),
                Font = new Font("Segoe UI", 8.3f),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(11, 5, 11, 5)
            };
            void RefreshSummary()
            {
                summary.Text =
                    "Создаётся отдельная папка. Моды, конфиги и миры других сборок не копируются." +
                    Environment.NewLine +
                    "Выбрано: " + (versionChoice.SelectedItem?.ToString() ?? "версия не выбрана") +
                    " · " + (loaderChoice.SelectedItem?.ToString() ?? "загрузчик не выбран") +
                    " · " + (int)ramChoice.Value + " МБ RAM" +
                    (fpsChoice.Checked ? " · Java performance" : "");
            }
            buildNameInput.TextChanged += (_, _) => RefreshSummary();
            versionChoice.SelectedIndexChanged += (_, _) => RefreshSummary();
            loaderChoice.SelectedIndexChanged += (_, _) => RefreshSummary();
            ramChoice.ValueChanged += (_, _) => RefreshSummary();
            fpsChoice.CheckedChanged += (_, _) => RefreshSummary();
            RefreshSummary();

            var note = new PremiumSurfacePanel
            {
                Dock = DockStyle.Fill,
                TopColor = Color.FromArgb(29, 39, 57),
                BottomColor = Color.FromArgb(20, 28, 43),
                OutlineColor = Color.FromArgb(53, 70, 99),
                CornerRadius = 11,
                Padding = new Padding(7, 3, 7, 3),
                Margin = new Padding(0, 0, 0, 7)
            };
            note.Controls.Add(summary);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                BackColor = Color.Transparent,
                Padding = new Padding(0, 3, 0, 0)
            };
            var create = new Button
            {
                Text = "Создать сборку",
                Width = 138,
                Height = 35,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(111, 83, 224),
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 8.9f, FontStyle.Bold),
                UseVisualStyleBackColor = false,
                Margin = new Padding(8, 0, 0, 0)
            };
            create.FlatAppearance.BorderSize = 0;
            create.FlatAppearance.MouseOverBackColor = Color.FromArgb(133, 108, 238);
            create.Click += (_, _) =>
            {
                var cleanName = buildNameInput.Text.Trim();
                if (string.IsNullOrWhiteSpace(cleanName) ||
                    cleanName.Length > 128 ||
                    cleanName.Any(char.IsControl))
                {
                    MessageBox.Show(dialog, "Название должно содержать от 1 до 128 печатных символов.",
                        "Некорректное название", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (versionChoice.SelectedItem is null || loaderChoice.SelectedItem is null)
                {
                    MessageBox.Show(dialog, "Выбери версию Minecraft и загрузчик.",
                        "Не выбрана конфигурация", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                result = (
                    cleanName,
                    versionChoice.SelectedItem.ToString()!,
                    LoaderIds.FromDisplay(loaderChoice.SelectedItem.ToString()),
                    (int)ramChoice.Value,
                    fpsChoice.Checked);
                dialog.DialogResult = DialogResult.OK;
                dialog.Close();
            };

            var cancel = new Button
            {
                Text = "Отмена",
                Width = 100,
                Height = 35,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(38, 48, 70),
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 8.8f, FontStyle.Bold),
                UseVisualStyleBackColor = false,
                DialogResult = DialogResult.Cancel
            };
            cancel.FlatAppearance.BorderSize = 1;
            cancel.FlatAppearance.BorderColor = Color.FromArgb(66, 82, 111);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(create);

            root.Controls.Add(header, 0, 0);
            root.Controls.Add(surface, 0, 1);
            root.Controls.Add(note, 0, 2);
            root.Controls.Add(buttons, 0, 3);
            dialog.Controls.Add(root);
            dialog.AcceptButton = create;
            dialog.CancelButton = cancel;

            var owner = p.FindForm();
            var dialogResult = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            return dialogResult == DialogResult.OK ? result : null;
        }

        Control CreateCard(BuildProfile build)
        {
            var card = new PremiumSurfacePanel
            {
                Width = isGridView ? 376 : Math.Max(620, list.ClientSize.Width - 30),
                Height = 350,
                Margin = new Padding(0, 0, 12, 12),
                BackColor = Color.FromArgb(24, 31, 49),
                TopColor = Color.FromArgb(31, 40, 62),
                BottomColor = Color.FromArgb(20, 27, 43),
                OutlineColor = string.Equals(settings.ActiveBuildId, build.Id, StringComparison.OrdinalIgnoreCase)
                    ? Color.FromArgb(135, 116, 234)
                    : Color.FromArgb(50, 66, 96),
                CornerRadius = 16,
                Padding = new Padding(14)
            };

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 42,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = Color.Transparent
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38));

            var title = new Label
            {
                Text = build.Name,
                Dock = DockStyle.Fill,
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold),
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft
            };
            var star = MakeButton(build.Favorite ? "★" : "☆", SystemIcons.Asterisk, 40);
            star.Click += (_, _) =>
            {
                build.Favorite = !build.Favorite;
                Persist();
                Refresh();
            };
            var pin = MakeButton(build.Pinned ? "◆" : "◇", SystemIcons.Application, 36);
            pin.AccessibleName = build.Pinned ? "Открепить сборку" : "Закрепить сборку";
            pin.Click += (_, _) =>
            {
                build.Pinned = !build.Pinned;
                Persist();
                Refresh();
            };

            header.Controls.Add(title, 0, 0);
            header.Controls.Add(pin, 1, 0);
            header.Controls.Add(star, 2, 0);

            var loaderId = build.Loader.Trim().ToLowerInvariant();
            var loaderIconKey = loaderId switch
            {
                "neoforge" => "neoforge",
                "forge" => "forge",
                "quilt" => "quilt",
                "vanilla" => "vanilla",
                _ => "fabric"
            };
            var loaderAccent = loaderId switch
            {
                "fabric" => Color.FromArgb(119, 207, 160),
                "forge" => Color.FromArgb(230, 170, 119),
                "neoforge" => Color.FromArgb(232, 139, 157),
                "quilt" => Color.FromArgb(190, 162, 244),
                _ => Color.FromArgb(171, 194, 224)
            };

            var loaderRow = new Panel
            {
                Dock = DockStyle.Top,
                Height = 34,
                BackColor = Color.Transparent,
                Margin = Padding.Empty
            };
            var loaderBadge = new PremiumSurfacePanel
            {
                Location = new Point(0, 1),
                Size = new Size(138, 27),
                BackColor = Color.FromArgb(26, 34, 52),
                TopColor = Color.FromArgb(42, loaderAccent),
                BottomColor = Color.FromArgb(20, loaderAccent),
                OutlineColor = Color.FromArgb(100, loaderAccent),
                CornerRadius = 8,
                Padding = new Padding(7, 3, 8, 3),
                Margin = Padding.Empty
            };
            var loaderIcon = new PictureBox
            {
                Image = MainForm.CreateShellIconBitmap(loaderIconKey, loaderAccent, 18),
                Size = new Size(18, 18),
                Location = new Point(7, 4),
                SizeMode = PictureBoxSizeMode.CenterImage,
                BackColor = Color.Transparent
            };
            loaderIcon.Disposed += (_, _) =>
            {
                loaderIcon.Image?.Dispose();
                loaderIcon.Image = null;
            };
            var loaderName = new Label
            {
                Text = build.DisplayLoader.ToUpperInvariant(),
                Location = new Point(31, 2),
                Size = new Size(100, 22),
                ForeColor = loaderAccent,
                Font = new Font("Segoe UI Semibold", 8.1f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.Transparent,
                AutoEllipsis = true
            };
            loaderBadge.Controls.Add(loaderIcon);
            loaderBadge.Controls.Add(loaderName);
            loaderRow.Controls.Add(loaderBadge);
            var groupAccent = BuildGroupPalette.AccentFor(build.Group);
            var groupBadge = new Label
            {
                Text = string.IsNullOrWhiteSpace(build.Group) ? "БЕЗ ГРУППЫ" : build.Group.ToUpperInvariant(),
                AutoEllipsis = true,
                Location = new Point(150, 4),
                Size = new Size(190, 22),
                ForeColor = groupAccent,
                BackColor = BuildGroupPalette.BackgroundFor(build.Group),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI Semibold", 7.7f, FontStyle.Bold)
            };
            loaderRow.Controls.Add(groupBadge);

            var totalMinutes = Math.Max(0, build.TotalPlayTimeSeconds) / 60;
            var playTimeText = totalMinutes >= 1440
                ? $"{totalMinutes / 1440} д. {totalMinutes % 1440 / 60:D2}:{totalMinutes % 60:D2}"
                : $"{totalMinutes / 60:D2}:{totalMinutes % 60:D2}";
            var lastPlayedText = build.LastPlayedUtc is null
                ? "ещё не запускалась"
                : build.LastPlayedUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
            var info = new Label
            {
                Text = $"Minecraft {build.MinecraftVersion}\nОЗУ: {build.MaximumRamMb} МБ  •  Java: {(build.FpsBoost ? "оптимизированная" : "сбалансированная")}\nВ игре: {playTimeText}  •  Последний запуск: {lastPlayedText}\n{build.GameDirectory}",
                Dock = DockStyle.Top,
                Height = 108,
                ForeColor = Color.FromArgb(166, 176, 198),
                AutoEllipsis = true
            };

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 128,
                WrapContents = true,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = Color.Transparent
            };

            var launch = MakeButton("▶  Запустить", SystemIcons.Application, 118);
            launch.Click += async (_, _) =>
            {
                try
                {
                    LaunchBuild(build);
                    setStatus("Запуск сборки «" + build.Name + "»…");
                    await launchAsync();
                }
                catch (Exception ex)
                {
                    setStatus("Не удалось запустить сборку: " + ex.Message);
                }
            };

            var edit = MakeButton("Настроить", SystemIcons.Information, 96);
            edit.Click += (_, _) =>
            {
                var beforeBuilds = builds.Select(item => new BuildProfile
                {
                    Id = item.Id,
                    Name = item.Name,
                    MinecraftVersion = item.MinecraftVersion,
                    Loader = item.Loader,
                    LoaderVersion = item.LoaderVersion,
                    GameDirectory = item.GameDirectory,
                    MaximumRamMb = item.MaximumRamMb,
                    FpsBoost = item.FpsBoost,
                    Favorite = item.Favorite,
                    Pinned = item.Pinned,
                    Group = item.Group,
                    LastPlayedUtc = item.LastPlayedUtc,
                    TotalPlayTimeSeconds = item.TotalPlayTimeSeconds,
                    JavaPathOverride = item.JavaPathOverride,
                    ExtraJvmArguments = item.ExtraJvmArguments,
                    ScreenWidth = item.ScreenWidth,
                    ScreenHeight = item.ScreenHeight,
                    FullScreen = item.FullScreen,
                    RuntimeSettingsInitialized = item.RuntimeSettingsInitialized,
                    AccountProfileId = item.AccountProfileId,
                    AccountProfileInitialized = item.AccountProfileInitialized
                }).ToList();
                var previousIds = beforeBuilds
                    .Select(item => item.Id)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var previousSettings = new
                {
                    settings.ActiveBuildId,
                    settings.ActiveInstanceId,
                    settings.ActiveProfileId,
                    settings.Username,
                    settings.LastVersion,
                    settings.ModLoader,
                    settings.GameDirectory,
                    settings.MaximumRamMb,
                    settings.FpsBoost,
                    settings.JavaPathOverride,
                    settings.ExtraJvmArguments,
                    settings.ScreenWidth,
                    settings.ScreenHeight,
                    settings.FullScreen
                };
                var previousVersion = version.SelectedItem?.ToString();
                var previousLoader = gameLoader.SelectedItem?.ToString();
                var previousHomeVersion = homeQuickVersion is { IsDisposed: false }
                    ? homeQuickVersion.SelectedItem?.ToString()
                    : null;
                var previousHomeLoader = homeQuickLoader is { IsDisposed: false }
                    ? homeQuickLoader.SelectedItem?.ToString()
                    : null;

                if (!EditBuild(build))
                    return;

                try
                {
                    store.Save(builds);
                }
                catch (Exception saveError)
                {
                    var newlyCreatedIds = builds
                        .Select(item => item.Id)
                        .Where(id => !previousIds.Contains(id))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    builds.Clear();
                    builds.AddRange(beforeBuilds);

                    var cleanupFailures = new List<string>();
                    foreach (var id in newlyCreatedIds)
                    {
                        try
                        {
                            instanceStore.Delete(id);
                        }
                        catch (Exception deleteError)
                        {
                            try
                            {
                                instanceStore.Forget(id);
                                cleanupFailures.Add(id + " (папка осталась на диске): " + deleteError.Message);
                            }
                            catch (Exception forgetError)
                            {
                                cleanupFailures.Add(id + " (ошибка очистки): " +
                                                    new AggregateException(deleteError, forgetError).Message);
                            }
                        }
                    }

                    settings.ActiveBuildId = previousSettings.ActiveBuildId;
                    settings.ActiveInstanceId = previousSettings.ActiveInstanceId;
                    settings.ActiveProfileId = previousSettings.ActiveProfileId;
                    settings.Username = previousSettings.Username;
                    settings.LastVersion = previousSettings.LastVersion;
                    settings.ModLoader = previousSettings.ModLoader;
                    settings.GameDirectory = previousSettings.GameDirectory;
                    settings.MaximumRamMb = previousSettings.MaximumRamMb;
                    settings.FpsBoost = previousSettings.FpsBoost;
                    settings.JavaPathOverride = previousSettings.JavaPathOverride;
                    settings.ExtraJvmArguments = previousSettings.ExtraJvmArguments;
                    settings.ScreenWidth = previousSettings.ScreenWidth;
                    settings.ScreenHeight = previousSettings.ScreenHeight;
                    settings.FullScreen = previousSettings.FullScreen;

                    RestoreComboSelection(version, previousVersion);
                    RestoreComboSelection(gameLoader, previousLoader);
                    if (homeQuickVersion is { IsDisposed: false })
                        RestoreComboSelection(homeQuickVersion, previousHomeVersion);
                    if (homeQuickLoader is { IsDisposed: false })
                        RestoreComboSelection(homeQuickLoader, previousHomeLoader);

                    gameDir.Text = settings.GameDirectory;
                    ram.Value = Math.Clamp((decimal)settings.MaximumRamMb, ram.Minimum, ram.Maximum);
                    boost.Checked = settings.FpsBoost;
                    if (widthInput is not null)
                        widthInput.Value = Math.Clamp((decimal)settings.ScreenWidth, widthInput.Minimum, widthInput.Maximum);
                    if (heightInput is not null)
                        heightInput.Value = Math.Clamp((decimal)settings.ScreenHeight, heightInput.Minimum, heightInput.Maximum);
                    if (fullScreenInput is not null)
                        fullScreenInput.Checked = settings.FullScreen;
                    if (javaPathOverrideInput is not null)
                        javaPathOverrideInput.Text = settings.JavaPathOverride;
                    if (jvmArgsInput is not null)
                        jvmArgsInput.Text = settings.ExtraJvmArguments;
                    refreshProfileSummary?.Invoke();
                    Refresh();

                    setStatus(cleanupFailures.Count == 0
                        ? "Изменения не сохранены; предыдущая сборка восстановлена: " + saveError.Message
                        : "Изменения не сохранены, предыдущая сборка восстановлена. " +
                          "Новые пустые экземпляры требуют проверки: " + string.Join(" | ", cleanupFailures));
                    return;
                }

                try
                {
                    saveSettings();
                }
                catch (Exception settingsError)
                {
                    setStatus("Профиль сборки сохранён, но общие настройки не удалось записать: " + settingsError.Message);
                }

                Refresh();
            };

            var folder = MakeButton("Папка", SystemIcons.WinLogo, 76);
            folder.Click += (_, _) =>
            {
                try
                {
                    Directory.CreateDirectory(build.GameDirectory);
                    var explorer = new ProcessStartInfo("explorer.exe")
                    {
                        UseShellExecute = true
                    };
                    explorer.ArgumentList.Add(Path.GetFullPath(build.GameDirectory));
                    Process.Start(explorer);
                }
                catch (Exception ex)
                {
                    setStatus("Не удалось открыть папку: " + ex.Message);
                }
            };

            var manageWorlds = MakeButton("Миры", SystemIcons.Application, 76);
            manageWorlds.AccessibleName = "Управление мирами этой сборки";
            manageWorlds.Click += (_, _) =>
            {
                try
                {
                    using var dialog = new WorldManagementDialog(
                        build.GameDirectory,
                        build.Name,
                        build.MinecraftVersion);
                    dialog.ShowDialog(p.FindForm());
                    Refresh();
                }
                catch (Exception ex)
                {
                    setStatus("Не удалось открыть менеджер миров: " + ex.Message);
                }
            };

            var duplicate = MakeButton("Копия...", SystemIcons.Asterisk, 104);
            duplicate.Click += async (_, _) =>
            {
                if (activeCloneCancellation is not null)
                {
                    setStatus("Уже выполняется копирование другой сборки. Дождись завершения или отмени его.");
                    return;
                }

                var options = ShowCloneOptionsDialog();
                if (options is null)
                    return;

                var cancellation = new CancellationTokenSource();
                activeCloneCancellation = cancellation;
                cancelCloneButton.Visible = true;
                cancelCloneButton.Enabled = true;
                duplicate.Enabled = false;
                pendingCopiesButton.Enabled = false;
                name.Enabled = false;
                add.Enabled = false;
                importPack.Enabled = false;
                importCurseForgePack.Enabled = false;
                favoriteOnly.Enabled = false;
                list.Enabled = false;
                BuildProfile? copy = null;
                var profilePersisted = false;
                var persistedAndReady = false;
                var cloneProgress = new Progress<BuildCloneProgress>(report =>
                {
                    if (p.IsDisposed || cancellation.IsCancellationRequested ||
                        !ReferenceEquals(activeCloneCancellation, cancellation))
                        return;

                    var current = string.IsNullOrWhiteSpace(report.CurrentItem)
                        ? ""
                        : " · " + report.CurrentItem;
                    setStatus(
                        "Копирование " + report.Percent + "% · " +
                        report.FilesCopied + "/" + report.TotalFiles + " файлов · " +
                        FormatBytes(report.BytesCopied) + "/" + FormatBytes(report.TotalBytes) + current);
                });

                try
                {
                    var newCopy = store.DuplicateToNewPendingInstance(builds, build.Id, instanceStore);
                    copy = newCopy;
                    // Keep the pending profile out of builds.json while data is copied.
                    if (!store.Remove(builds, newCopy.Id))
                        throw new InvalidOperationException("Не удалось изолировать временную запись копии.");

                    var sourceGameDirectory = build.GameDirectory;
                    if (!p.IsDisposed)
                        setStatus("Подготовка копии «" + newCopy.Name + "»: проверка файлов и свободного места…");

                    var estimate = await Task.Run(
                        () => BuildInstanceCloner.EstimateSelected(
                            sourceGameDirectory,
                            newCopy.GameDirectory,
                            options,
                            cancellation.Token),
                        cancellation.Token);

                    cancellation.Token.ThrowIfCancellationRequested();
                    if (p.IsDisposed)
                        throw new OperationCanceledException(cancellation.Token);

                    var estimateDetails = estimate.FilesToCopy == 0
                        ? "В выбранных категориях файлов для переноса не найдено."
                        : "Файлов: " + estimate.FilesToCopy + "\nОбъём: " + FormatBytes(estimate.BytesToCopy);
                    var confirmationText =
                        "Новая сборка: " + newCopy.Name + "\n\n" +
                        "Предварительная оценка выбранных данных:\n" + estimateDetails +
                        "\n\nПроверка свободного места пройдена с резервом. " +
                        "Перед фактическим копированием содержимое и свободное место будут проверены повторно. " +
                        "Исходная сборка не изменяется.\n\nПродолжить?";
                    var owner = p.FindForm();
                    var confirmation = owner is null
                        ? MessageBox.Show(
                            confirmationText,
                            "Проверка копирования · NovaCraft",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Information)
                        : MessageBox.Show(
                            owner,
                            confirmationText,
                            "Проверка копирования · NovaCraft",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Information);

                    if (confirmation != DialogResult.Yes)
                    {
                        cancellation.Cancel();
                        cancellation.Token.ThrowIfCancellationRequested();
                    }

                    var copyResult = await Task.Run(() =>
                        BuildInstanceCloner.CopySelected(
                            sourceGameDirectory,
                            newCopy.GameDirectory,
                            options,
                            cancellation.Token,
                            cloneProgress));

                    cancellation.Token.ThrowIfCancellationRequested();

                    // Register and persist only after every selected file has copied successfully.
                    store.Add(builds, newCopy);
                    store.Save(builds);
                    profilePersisted = true;
                    try
                    {
                        instanceStore.CompletePending(newCopy.Id);
                    }
                    catch (Exception completionError)
                    {
                        RefreshPendingCopiesButton();
                        if (!p.IsDisposed)
                        {
                            Refresh();
                            setStatus("Копия сохранена, но не удалось снять маркер подготовки. Её можно восстановить через кнопку незавершённых копий: " + completionError.Message);
                        }
                        return;
                    }

                    persistedAndReady = true;
                    RefreshPendingCopiesButton();
                    if (!p.IsDisposed)
                    {
                        Refresh();
                        setStatus(
                            copyResult.FilesCopied == 0
                                ? "Создана отдельная копия «" + newCopy.Name + "». В выбранных категориях не было файлов для переноса."
                                : "Создана копия «" + newCopy.Name + "». Перенесено файлов: " + copyResult.FilesCopied +
                                  ", объём: " + FormatBytes(copyResult.BytesCopied) + ".");
                    }
                }
                catch (Exception ex)
                {
                    if (copy is not null && !profilePersisted)
                    {
                        store.Remove(builds, copy.Id);
                        try
                        {
                            instanceStore.Delete(copy.Id);
                            RefreshPendingCopiesButton();
                        }
                        catch (Exception cleanupError)
                        {
                            if (!p.IsDisposed)
                                setStatus("Копирование не удалось: " + ex.Message + ". Незавершённый экземпляр оставлен скрытым для диагностики: " + cleanupError.Message);
                            return;
                        }
                    }

                    if (!p.IsDisposed)
                        setStatus(
                            persistedAndReady
                                ? "Копия сохранена, но не удалось обновить интерфейс: " + ex.Message
                                : profilePersisted
                                    ? "Копия записана, но осталась в состоянии подготовки. Открой восстановление незавершённых копий: " + ex.Message
                                    : cancellation.IsCancellationRequested || ex is OperationCanceledException
                                        ? "Копирование отменено. Исходная сборка не изменена."
                                        : "Не удалось создать копию: " + ex.Message);
                }
                finally
                {
                    if (ReferenceEquals(activeCloneCancellation, cancellation))
                        activeCloneCancellation = null;
                    cancellation.Dispose();

                    if (!p.IsDisposed)
                    {
                        name.Enabled = true;
                        add.Enabled = true;
                        importPack.Enabled = true;
                        importCurseForgePack.Enabled = true;
                        favoriteOnly.Enabled = true;
                        list.Enabled = true;
                        if (!pendingCopiesButton.IsDisposed)
                        {
                            pendingCopiesButton.Enabled = true;
                            RefreshPendingCopiesButton();
                        }
                    }
                    if (!duplicate.IsDisposed)
                        duplicate.Enabled = true;
                    if (!cancelCloneButton.IsDisposed)
                    {
                        cancelCloneButton.Enabled = true;
                        cancelCloneButton.Visible = false;
                    }
                }
            };

            var exportPack = MakeButton("Экспорт .mrpack", SystemIcons.WinLogo, 136);
            var createBackup = MakeButton("Резервная копия", SystemIcons.Application, 142);
            createBackup.Click += async (_, _) =>
            {
                using var dialog = new SaveFileDialog
                {
                    Title = "Создать резервную копию данных сборки",
                    Filter = "Архив NovaCraft (*.zip)|*.zip",
                    DefaultExt = "zip",
                    AddExtension = true,
                    OverwritePrompt = true,
                    FileName = string.Concat(build.Name.Select(character =>
                        Path.GetInvalidFileNameChars().Contains(character) ? '_' : character)).Trim() +
                        "_" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".zip"
                };
                if (dialog.ShowDialog(p.FindForm()) != DialogResult.OK)
                    return;

                createBackup.Enabled = false;
                try
                {
                    var progress = new Progress<(int Completed, int Total, string CurrentFile)>(value =>
                        setStatus("Резервная копия «" + build.Name + "»: " +
                                  value.Completed + "/" + value.Total + " · " + value.CurrentFile));
                    var result = await BuildBackupService.CreateAsync(
                        build.GameDirectory,
                        build.Name,
                        build.MinecraftVersion,
                        build.Loader,
                        dialog.FileName,
                        progress);

                    setStatus("Резервная копия создана: " + result.FileCount +
                              " файлов, " + FormatBytes(result.UncompressedBytes) +
                              ", архив " + FormatBytes(result.ArchiveBytes) + ".");
                    MessageBox.Show(
                        p.FindForm(),
                        "Резервная копия создана.\n\nФайлов: " + result.FileCount +
                        "\nДанные: " + FormatBytes(result.UncompressedBytes) +
                        "\nРазмер ZIP: " + FormatBytes(result.ArchiveBytes) +
                        "\n\nОбщие библиотеки, версии Minecraft и Java runtime в архив не включаются.",
                        "NovaCraft · резервная копия",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    setStatus("Не удалось создать резервную копию: " + ex.Message);
                    MessageBox.Show(p.FindForm(), ex.Message, "Ошибка резервного копирования",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    if (!createBackup.IsDisposed)
                        createBackup.Enabled = true;
                }
            };

            var restoreBackup = MakeButton("Восстановить ZIP", SystemIcons.Warning, 142);
            restoreBackup.Click += async (_, _) =>
            {
                using var dialog = new OpenFileDialog
                {
                    Title = "Выбери резервную копию NovaCraft",
                    Filter = "Архив NovaCraft (*.zip)|*.zip",
                    CheckFileExists = true,
                    Multiselect = false
                };
                if (dialog.ShowDialog(p.FindForm()) != DialogResult.OK)
                    return;

                restoreBackup.Enabled = false;
                try
                {
                    setStatus("Проверяю манифест резервной копии…");
                    var inspection = await BuildBackupService.InspectAsync(dialog.FileName);
                    var answer = MessageBox.Show(
                        p.FindForm(),
                        "Резервная копия: " + inspection.BuildName + "\n" +
                        "Minecraft: " + inspection.MinecraftVersion + " · " + inspection.Loader + "\n" +
                        "Создана: " + inspection.CreatedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm") + "\n" +
                        "Файлов: " + inspection.FileCount + " · данные: " + FormatBytes(inspection.UncompressedBytes) +
                        "\n\nВосстановление заменит только mods, config, saves, resourcepacks, shaderpacks и перечисленные игровые настройки. " +
                        "Текущие версии этих папок будут перемещены в отдельную папку страховки рядом с папкой сборки. " +
                        "Версия Minecraft и загрузчик самой сборки не изменятся. Продолжить?",
                        "Проверка резервной копии",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);
                    if (answer != DialogResult.Yes)
                        return;

                    var progress = new Progress<(int Completed, int Total, string CurrentFile)>(value =>
                        setStatus("Восстановление «" + build.Name + "»: " +
                                  value.Completed + "/" + value.Total + " · " + value.CurrentFile));
                    var result = await BuildBackupService.RestoreAsync(
                        dialog.FileName, build.GameDirectory, progress);
                    Refresh();
                    var safety = result.PreviousDataPath is null
                        ? "Существующие данные не требовали перемещения."
                        : "Предыдущие данные сохранены здесь:\n" + result.PreviousDataPath;
                    setStatus("Резервная копия восстановлена: " + result.FileCount + " файлов.");
                    MessageBox.Show(
                        p.FindForm(),
                        "Восстановлено файлов: " + result.FileCount +
                        "\nДанные: " + FormatBytes(result.RestoredBytes) +
                        "\n\n" + safety,
                        "Восстановление завершено",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    setStatus("Не удалось восстановить резервную копию: " + ex.Message);
                    MessageBox.Show(p.FindForm(), ex.Message, "Ошибка восстановления",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    if (!restoreBackup.IsDisposed)
                        restoreBackup.Enabled = true;
                }
            };
            exportPack.Click += async (_, _) =>
            {
                try { await exportMrpackAsync(build); }
                catch (Exception ex) { setStatus("Не удалось экспортировать .mrpack: " + ex.Message); }
            };

            var remove = MakeButton("Удалить", SystemIcons.Warning, 76);
            remove.Click += (_, _) =>
            {
                if (MessageBox.Show(
                    "Удалить сборку «" + build.Name + "» из списка? Файлы игры, моды и миры останутся на диске, но эта сборка больше не будет автоматически возвращаться в список.",
                    "Удаление сборки",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) != DialogResult.Yes)
                    return;

                var removedIndex = builds.IndexOf(build);
                if (removedIndex < 0)
                    return;

                var wasActive = string.Equals(settings.ActiveBuildId, build.Id, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(settings.ActiveInstanceId, build.Id, StringComparison.OrdinalIgnoreCase);
                InstanceInfo? instanceInfo = null;
                var instanceForgotten = false;

                try
                {
                    instanceInfo = instanceStore.Load(build.Id);
                    if (instanceInfo is not null)
                    {
                        instanceForgotten = instanceStore.Forget(build.Id);
                        if (!instanceForgotten)
                            throw new IOException("Не удалось снять регистрацию экземпляра Minecraft.");
                    }

                    if (!store.Remove(builds, build.Id))
                        throw new InvalidOperationException("Сборка уже отсутствует в списке.");

                    try
                    {
                        store.Save(builds);
                    }
                    catch
                    {
                        builds.Insert(Math.Clamp(removedIndex, 0, builds.Count), build);
                        throw;
                    }
                }
                catch (Exception removeError)
                {
                    if (instanceForgotten && instanceInfo is not null)
                    {
                        try
                        {
                            instanceStore.Save(instanceInfo);
                        }
                        catch (Exception restoreError)
                        {
                            setStatus("Не удалось завершить удаление и восстановить регистрацию экземпляра: " +
                                      new AggregateException(removeError, restoreError).Message);
                            return;
                        }
                    }

                    setStatus("Не удалось удалить сборку: " + removeError.Message);
                    return;
                }

                if (wasActive)
                {
                    try
                    {
                        var replacement = builds.FirstOrDefault();
                        if (replacement is not null)
                        {
                            LaunchBuild(replacement);
                        }
                        else
                        {
                            settings.ActiveBuildId = "";
                            settings.ActiveInstanceId = "";
                            settings.GameDirectory = Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                "NovaCraft",
                                "minecraft");
                            gameDir.Text = settings.GameDirectory;
                            Directory.CreateDirectory(settings.GameDirectory);
                            saveSettings();
                        }
                    }
                    catch (Exception selectionError)
                    {
                        Refresh();
                        setStatus("Сборка удалена, файлы сохранены, но не удалось переключить активный экземпляр: " +
                                  selectionError.Message);
                        return;
                    }
                }

                Refresh();
                setStatus("Сборка удалена из списка. Её игровые файлы и миры сохранены.");
            };

            actions.Controls.AddRange(new Control[]
            {
                launch, edit, folder, manageWorlds, duplicate, remove, exportPack, createBackup, restoreBackup
            });
            card.Controls.Add(actions);
            card.Controls.Add(info);
            card.Controls.Add(loaderRow);
            card.Controls.Add(header);
            _ = UpdateStorageUsageAsync(card, info, build.GameDirectory, info.Text);
            return card;
        }

        bool EditBuild(BuildProfile build)
        {
            using var dialog = new Form
            {
                Text = "Настройки сборки · NovaCraft",
                Width = 660,
                Height = 940,
                MinimumSize = new Size(650, 860),
                StartPosition = FormStartPosition.CenterParent,
                BackColor = Color.FromArgb(13, 16, 25),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.2f),
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                AutoScaleMode = AutoScaleMode.Dpi
            };

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(14),
                ColumnCount = 1,
                RowCount = 3,
                BackColor = Color.Transparent,
                Margin = Padding.Empty
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));

            var header = new PremiumSurfacePanel
            {
                Dock = DockStyle.Fill,
                TopColor = Color.FromArgb(34, 43, 66),
                BottomColor = Color.FromArgb(22, 30, 47),
                OutlineColor = Color.FromArgb(65, 82, 116),
                CornerRadius = 16,
                Padding = new Padding(18, 9, 18, 8),
                Margin = new Padding(0, 0, 0, 10)
            };
            header.Controls.Add(new Label
            {
                Text = "ПАРАМЕТРЫ СБОРКИ",
                AutoSize = true,
                Location = new Point(2, 5),
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 15, FontStyle.Bold)
            });
            header.Controls.Add(new Label
            {
                Text = "Изменения профиля не удаляют прежнюю папку, миры и моды.",
                AutoSize = true,
                Location = new Point(4, 37),
                ForeColor = Color.FromArgb(164, 181, 207),
                Font = new Font("Segoe UI", 8.6f)
            });

            var fieldsSurface = new PremiumSurfacePanel
            {
                Dock = DockStyle.Fill,
                TopColor = Color.FromArgb(28, 37, 56),
                BottomColor = Color.FromArgb(18, 25, 40),
                OutlineColor = Color.FromArgb(54, 70, 99),
                CornerRadius = 16,
                Padding = new Padding(18, 14, 18, 12),
                Margin = new Padding(0, 0, 0, 10)
            };

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(2),
                ColumnCount = 2,
                RowCount = 13,
                BackColor = Color.Transparent,
                Margin = Padding.Empty
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 142));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

            void StyleEntry(TextBox input)
            {
                input.Dock = DockStyle.Fill;
                input.Margin = new Padding(0, 4, 0, 7);
                input.BorderStyle = BorderStyle.FixedSingle;
                input.BackColor = Color.FromArgb(14, 20, 33);
                input.ForeColor = Color.FromArgb(239, 244, 252);
                input.Font = new Font("Segoe UI", 9.2f);
            }

            void StyleChoice(ComboBox choice)
            {
                choice.Dock = DockStyle.Fill;
                choice.Margin = new Padding(0, 4, 0, 7);
                choice.FlatStyle = FlatStyle.Flat;
                choice.BackColor = Color.FromArgb(20, 28, 44);
                choice.ForeColor = Color.FromArgb(239, 244, 252);
                choice.Font = new Font("Segoe UI", 9.1f);
                choice.IntegralHeight = false;
            }

            var buildName = new TextBox { Text = build.Name };
            StyleEntry(buildName);

            var versionChoice = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                MaxDropDownItems = 18,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend,
                AutoCompleteSource = AutoCompleteSource.ListItems
            };
            StyleChoice(versionChoice);
            foreach (var item in version.Items)
            {
                var id = item?.ToString();
                if (!string.IsNullOrWhiteSpace(id) && !versionChoice.Items.Contains(id))
                    versionChoice.Items.Add(id);
            }
            if (!versionChoice.Items.Contains(build.MinecraftVersion))
                versionChoice.Items.Add(build.MinecraftVersion);
            versionChoice.SelectedItem = build.MinecraftVersion;

            var loaderChoice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            StyleChoice(loaderChoice);
            loaderChoice.Items.AddRange(new object[] { "Fabric", "Forge", "NeoForge", "Quilt", "Vanilla" });
            var currentLoader = build.Loader.Trim().ToLowerInvariant();
            var supportedCurrentLoader = new[] { "vanilla", "fabric", "forge", "quilt", "neoforge" }
                .Contains(currentLoader, StringComparer.Ordinal);
            var unsupportedLoaderLabel = "Не подключён: " + build.DisplayLoader;
            if (supportedCurrentLoader)
                loaderChoice.SelectedItem = LoaderIds.ToDisplay(currentLoader);
            else
            {
                loaderChoice.Items.Add(unsupportedLoaderLabel);
                loaderChoice.SelectedItem = unsupportedLoaderLabel;
            }

            var loaderWarning = new Label
            {
                Text = supportedCurrentLoader
                    ? "Смена версии или загрузчика создаст отдельную папку. Текущие миры, моды и настройки останутся в прежней сборке."
                    : "Этот профиль использует загрузчик, для которого пока нет рабочего пути установки. Его можно оставить без изменений или явно выбрать поддерживаемый загрузчик.",
                Dock = DockStyle.Fill,
                ForeColor = Color.FromArgb(228, 184, 119),
                Font = new Font("Segoe UI", 8.4f),
                AutoEllipsis = true,
                Margin = new Padding(0, 1, 0, 4)
            };
            var warningSurface = new PremiumSurfacePanel
            {
                Dock = DockStyle.Fill,
                TopColor = Color.FromArgb(55, 46, 35),
                BottomColor = Color.FromArgb(36, 32, 30),
                OutlineColor = Color.FromArgb(110, 82, 52),
                CornerRadius = 9,
                Padding = new Padding(10, 6, 10, 5),
                Margin = new Padding(0, 1, 0, 5)
            };
            warningSurface.Controls.Add(loaderWarning);

            var ramInput = new NumericUpDown
            {
                Minimum = 512,
                Maximum = 32768,
                Increment = 256,
                Value = Math.Clamp(build.MaximumRamMb, 512, 32768),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 4, 0, 7),
                BackColor = Color.FromArgb(14, 20, 33),
                ForeColor = Color.FromArgb(239, 244, 252),
                Font = new Font("Segoe UI", 9.1f),
                BorderStyle = BorderStyle.FixedSingle,
                ThousandsSeparator = true
            };
            var fps = new CheckBox
            {
                Text = "Оптимизировать параметры Java",
                Checked = build.FpsBoost,
                AutoSize = true,
                ForeColor = Color.FromArgb(227, 235, 248),
                Font = new Font("Segoe UI", 9),
                Margin = new Padding(0, 8, 0, 5)
            };
            var path = new TextBox
            {
                Text = build.GameDirectory,
                ReadOnly = true
            };
            var groupInput = new TextBox
            {
                Text = build.Group,
                PlaceholderText = "Например: Выживание, Тесты, PvP"
            };
            StyleEntry(groupInput);
            var pinnedInput = new CheckBox
            {
                Text = "Закрепить сборку вверху списка",
                Checked = build.Pinned,
                AutoSize = true,
                ForeColor = Color.FromArgb(227, 235, 248),
                Font = new Font("Segoe UI", 9),
                Margin = new Padding(0, 8, 0, 5)
            };
            var javaPathInput = new TextBox
            {
                Text = build.JavaPathOverride,
                PlaceholderText = "Пусто — автоматический выбор Java"
            };
            StyleEntry(javaPathInput);
            var javaPathPanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 2, 0, 4)
            };
            var browseBuildJava = new Button
            {
                Text = "Обзор…",
                Width = 88,
                Height = 30,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(38, 48, 70),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            var javaPathLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            javaPathLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            javaPathLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            javaPathLayout.Controls.Add(javaPathInput, 0, 0);
            javaPathLayout.Controls.Add(browseBuildJava, 1, 0);
            javaPathPanel.Controls.Add(javaPathLayout);
            browseBuildJava.Click += (_, _) =>
            {
                using var javaDialog = new OpenFileDialog
                {
                    Title = "Выбери Java runtime для этой сборки",
                    Filter = "Java runtime (javaw.exe;java.exe)|javaw.exe;java.exe|Исполняемые файлы (*.exe)|*.exe",
                    CheckFileExists = true,
                    Multiselect = false
                };
                if (javaDialog.ShowDialog(dialog) == DialogResult.OK)
                    javaPathInput.Text = javaDialog.FileName;
            };

            var extraJvmArgumentsInput = new TextBox
            {
                Text = build.ExtraJvmArguments,
                Multiline = true,
                AcceptsReturn = true,
                AcceptsTab = true,
                ScrollBars = ScrollBars.Vertical,
                MaxLength = 4096,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 4, 0, 7),
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(14, 20, 33),
                ForeColor = Color.FromArgb(239, 244, 252),
                Font = new Font("Consolas", 9f)
            };

            var resolutionPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = new Padding(0, 3, 0, 0)
            };
            var widthBuildInput = new NumericUpDown
            {
                Minimum = 800,
                Maximum = 7680,
                Increment = 80,
                Value = Math.Clamp(build.ScreenWidth, 800, 7680),
                Width = 112,
                BackColor = Color.FromArgb(14, 20, 33),
                ForeColor = Color.White,
                ThousandsSeparator = true
            };
            var heightBuildInput = new NumericUpDown
            {
                Minimum = 600,
                Maximum = 4320,
                Increment = 60,
                Value = Math.Clamp(build.ScreenHeight, 600, 4320),
                Width = 112,
                BackColor = Color.FromArgb(14, 20, 33),
                ForeColor = Color.White,
                ThousandsSeparator = true
            };
            resolutionPanel.Controls.Add(new Label
            {
                Text = "Ширина",
                AutoSize = true,
                ForeColor = Color.FromArgb(174, 190, 213),
                Padding = new Padding(0, 7, 5, 0)
            });
            resolutionPanel.Controls.Add(widthBuildInput);
            resolutionPanel.Controls.Add(new Label
            {
                Text = "Высота",
                AutoSize = true,
                ForeColor = Color.FromArgb(174, 190, 213),
                Padding = new Padding(12, 7, 5, 0)
            });
            resolutionPanel.Controls.Add(heightBuildInput);

            var fullScreenBuildInput = new CheckBox
            {
                Text = "Запускать Minecraft в полноэкранном режиме",
                Checked = build.FullScreen,
                AutoSize = true,
                ForeColor = Color.FromArgb(227, 235, 248),
                Font = new Font("Segoe UI", 9),
                Margin = new Padding(0, 8, 0, 5)
            };
            StyleEntry(path);
            path.BackColor = Color.FromArgb(20, 27, 42);
            path.ForeColor = Color.FromArgb(155, 171, 197);

            void AddRow(string caption, Control control, int row)
            {
                var label = new Label
                {
                    Text = caption,
                    AutoSize = false,
                    Dock = DockStyle.Fill,
                    ForeColor = Color.FromArgb(182, 196, 218),
                    Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold),
                    TextAlign = ContentAlignment.MiddleLeft,
                    Margin = new Padding(0, 0, 10, 4)
                };
                layout.Controls.Add(label, 0, row);
                layout.Controls.Add(control, 1, row);
            }

            AddRow("НАЗВАНИЕ", buildName, 0);
            AddRow("MINECRAFT", versionChoice, 1);
            AddRow("ЗАГРУЗЧИК", loaderChoice, 2);
            layout.Controls.Add(warningSurface, 1, 3);
            AddRow("ОЗУ · МБ", ramInput, 4);
            AddRow("ПРОИЗВОДИТЕЛЬНОСТЬ", fps, 5);
            AddRow("ПАПКА ИГРЫ", path, 6);
            AddRow("ГРУППА", groupInput, 7);
            AddRow("ЗАКРЕПЛЕНИЕ", pinnedInput, 8);
            AddRow("JAVA ДЛЯ СБОРКИ", javaPathPanel, 9);
            AddRow("ДОП. JVM-АРГУМЕНТЫ", extraJvmArgumentsInput, 10);
            AddRow("РАЗРЕШЕНИЕ", resolutionPanel, 11);
            AddRow("ЭКРАН", fullScreenBuildInput, 12);
            fieldsSurface.Controls.Add(layout);

            var footer = new PremiumSurfacePanel
            {
                Dock = DockStyle.Fill,
                TopColor = Color.FromArgb(27, 36, 55),
                BottomColor = Color.FromArgb(18, 25, 40),
                OutlineColor = Color.FromArgb(50, 66, 94),
                CornerRadius = 14,
                Padding = new Padding(10, 8, 10, 8),
                Margin = Padding.Empty
            };
            var footerLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 232));
            footerLayout.Controls.Add(new Label
            {
                Text = "Настройки применяются только к этой сборке.",
                Dock = DockStyle.Fill,
                ForeColor = Color.FromArgb(150, 168, 195),
                Font = new Font("Segoe UI", 8.2f),
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = Padding.Empty
            }, 0, 0);

            var buttonRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            Button StyleDialogButton(string text, Color back, Color border)
            {
                var button = new Button
                {
                    Text = text,
                    Width = 106,
                    Height = 36,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = back,
                    ForeColor = Color.White,
                    Font = new Font("Segoe UI Semibold", 8.7f, FontStyle.Bold),
                    Cursor = Cursors.Hand,
                    Margin = new Padding(6, 0, 0, 0),
                    UseVisualStyleBackColor = false
                };
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.BorderColor = border;
                button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.08f);
                return button;
            }

            var ok = StyleDialogButton("Сохранить", Color.FromArgb(111, 83, 224), Color.FromArgb(145, 120, 245));
            var cancel = StyleDialogButton("Отмена", Color.FromArgb(38, 48, 70), Color.FromArgb(66, 82, 111));
            cancel.DialogResult = DialogResult.Cancel;

            ok.Click += (_, _) =>
            {
                var validatedBuildName = buildName.Text.Trim();
                if (string.IsNullOrWhiteSpace(validatedBuildName) ||
                    validatedBuildName.Length > 128 ||
                    validatedBuildName.Any(char.IsControl))
                {
                    MessageBox.Show(
                        dialog,
                        "Название должно содержать от 1 до 128 печатных символов.",
                        "Некорректное название",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }
                if (versionChoice.SelectedItem is null || loaderChoice.SelectedItem is null)
                {
                    MessageBox.Show(dialog, "Выбери версию Minecraft и загрузчик.", "NovaCraft", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                var selectedLoaderLabel = loaderChoice.SelectedItem.ToString() ?? "";
                var keepsUnsupportedLoader = selectedLoaderLabel == unsupportedLoaderLabel;
                var selectedVersion = versionChoice.SelectedItem.ToString()!;
                var pairingChanged = !string.Equals(selectedVersion, build.MinecraftVersion, StringComparison.OrdinalIgnoreCase) ||
                                     (!keepsUnsupportedLoader &&
                                      !string.Equals(LoaderIds.FromDisplay(selectedLoaderLabel), currentLoader, StringComparison.Ordinal));

                if (keepsUnsupportedLoader && pairingChanged)
                {
                    MessageBox.Show(
                        dialog,
                        "Нельзя менять версию, сохраняя неподдерживаемый загрузчик: NovaCraft пока не умеет устанавливать его. Выбери Fabric, Forge, Quilt или Vanilla.",
                        "Загрузчик не поддерживается",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                try
                {
                    var previousId = build.Id;
                    if (pairingChanged)
                    {
                        var selectedLoader = keepsUnsupportedLoader
                            ? currentLoader
                            : LoaderIds.FromDisplay(selectedLoaderLabel);
                        store.ChangeVersionAndLoader(
                            builds,
                            build,
                            selectedVersion,
                            selectedLoader,
                            instanceStore,
                            validatedBuildName);

                        var wasActive = string.Equals(settings.ActiveBuildId, previousId, StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(settings.ActiveInstanceId, previousId, StringComparison.OrdinalIgnoreCase);
                        if (wasActive)
                        {
                            if (!version.Items.Contains(build.MinecraftVersion))
                                version.Items.Add(build.MinecraftVersion);
                            version.SelectedItem = build.MinecraftVersion;

                            var loaderDisplay = LoaderIds.ToDisplay(build.Loader);
                            if (gameLoader.Items.Contains(loaderDisplay))
                                gameLoader.SelectedItem = loaderDisplay;
                            if (homeQuickVersion is { IsDisposed: false })
                            {
                                if (!homeQuickVersion.Items.Contains(build.MinecraftVersion))
                                    homeQuickVersion.Items.Add(build.MinecraftVersion);
                                homeQuickVersion.SelectedItem = build.MinecraftVersion;
                            }
                            if (homeQuickLoader is { IsDisposed: false } && homeQuickLoader.Items.Contains(loaderDisplay))
                                homeQuickLoader.SelectedItem = loaderDisplay;
                            gameDir.Text = build.GameDirectory;
                        }
                    }
                    else
                    {
                        build.Name = validatedBuildName;
                    }

                    build.MaximumRamMb = (int)ramInput.Value;
                    build.FpsBoost = fps.Checked;
                    var group = groupInput.Text.Trim();
                    if (group.Length > 64 || group.Any(char.IsControl))
                    {
                        MessageBox.Show(
                            dialog,
                            "Название группы должно содержать не более 64 печатных символов.",
                            "Некорректная группа",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        return;
                    }
                    build.Group = group;
                    build.Pinned = pinnedInput.Checked;

                    var customJavaPath = javaPathInput.Text.Trim();
                    if (customJavaPath.Length > 2048 ||
                        (customJavaPath.Length > 0 && !Path.IsPathRooted(customJavaPath)) ||
                        customJavaPath.Any(char.IsControl))
                    {
                        MessageBox.Show(
                            dialog,
                            "Путь к Java должен быть абсолютным и не длиннее 2048 символов. Оставь поле пустым для автоматического выбора.",
                            "Некорректный путь Java",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        return;
                    }

                    if (extraJvmArgumentsInput.Text.Length > 4096 ||
                        extraJvmArgumentsInput.Text.Contains('\0'))
                    {
                        MessageBox.Show(
                            dialog,
                            "Дополнительные JVM-аргументы не должны превышать 4096 символов.",
                            "Слишком длинные аргументы",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        return;
                    }

                    build.JavaPathOverride = customJavaPath;
                    build.ExtraJvmArguments = extraJvmArgumentsInput.Text.Trim();
                    build.ScreenWidth = (int)widthBuildInput.Value;
                    build.ScreenHeight = (int)heightBuildInput.Value;
                    build.FullScreen = fullScreenBuildInput.Checked;
                    build.RuntimeSettingsInitialized = true;

                    var isActiveAfterEdit =
                        string.Equals(settings.ActiveBuildId, previousId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(settings.ActiveInstanceId, previousId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(settings.ActiveBuildId, build.Id, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(settings.ActiveInstanceId, build.Id, StringComparison.OrdinalIgnoreCase);
                    if (isActiveAfterEdit)
                    {
                        BuildProfileLaunch.Apply(settings, build);
                        refreshProfileSummary?.Invoke();
                        gameDir.Text = build.GameDirectory;
                        ram.Value = Math.Clamp((decimal)build.MaximumRamMb, ram.Minimum, ram.Maximum);
                        boost.Checked = build.FpsBoost;
                        if (widthInput is not null)
                            widthInput.Value = Math.Clamp((decimal)build.ScreenWidth, widthInput.Minimum, widthInput.Maximum);
                        if (heightInput is not null)
                            heightInput.Value = Math.Clamp((decimal)build.ScreenHeight, heightInput.Minimum, heightInput.Maximum);
                        if (fullScreenInput is not null)
                            fullScreenInput.Checked = build.FullScreen;
                        if (javaPathOverrideInput is not null)
                            javaPathOverrideInput.Text = build.JavaPathOverride;
                        if (jvmArgsInput is not null)
                            jvmArgsInput.Text = build.ExtraJvmArguments;
                    }

                    dialog.DialogResult = DialogResult.OK;
                    dialog.Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        dialog,
                        "Не удалось изменить сборку. Старая папка не удалялась.\n\n" + ex.Message,
                        "NovaCraft",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            };

            buttonRow.Controls.Add(cancel);
            buttonRow.Controls.Add(ok);
            footerLayout.Controls.Add(buttonRow, 1, 0);
            footer.Controls.Add(footerLayout);

            root.Controls.Add(header, 0, 0);
            root.Controls.Add(fieldsSurface, 0, 1);
            root.Controls.Add(footer, 0, 2);
            dialog.Controls.Add(root);
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;

            return dialog.ShowDialog(p.FindForm()) == DialogResult.OK;
        }

        void MigrateLegacyProfiles()
        {
            var changed = false;

            // One-time migration: existing profiles inherit the current common runtime
            // settings before becoming independent per-build settings.
            var defaultAccountId = settings.OfflineProfiles?
                .FirstOrDefault(profile => string.Equals(
                    profile.Id, settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase))?.Id
                ?? settings.OfflineProfiles?.FirstOrDefault()?.Id
                ?? "";

            foreach (var build in builds)
            {
                if (!build.RuntimeSettingsInitialized)
                {
                    build.JavaPathOverride = settings.JavaPathOverride;
                    build.ExtraJvmArguments = settings.ExtraJvmArguments;
                    build.ScreenWidth = settings.ScreenWidth;
                    build.ScreenHeight = settings.ScreenHeight;
                    build.FullScreen = settings.FullScreen;
                    build.RuntimeSettingsInitialized = true;
                    changed = true;
                }

                if (!build.AccountProfileInitialized)
                {
                    build.AccountProfileId = defaultAccountId;
                    build.AccountProfileInitialized = true;
                    changed = true;
                }
            }

            // Adopt any legacy game directory not already represented by a saved build.
            if (Directory.Exists(settings.GameDirectory) &&
                Directory.EnumerateFileSystemEntries(settings.GameDirectory).Any())
            {
                var requestedPath = Path.GetFullPath(settings.GameDirectory);
                var alreadyTracked = builds.Any(build =>
                    !string.IsNullOrWhiteSpace(build.GameDirectory) &&
                    string.Equals(
                        Path.GetFullPath(build.GameDirectory),
                        requestedPath,
                        StringComparison.OrdinalIgnoreCase));

                if (!alreadyTracked)
                {
                    var legacyMain = instanceStore.MigrateLegacy(
                        settings.GameDirectory, settings.LastVersion, settings.ModLoader);
                    if (legacyMain is not null &&
                        !builds.Any(build => string.Equals(build.Id, legacyMain.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        builds.Add(new BuildProfile
                        {
                            Id = legacyMain.Id,
                            Name = "Старая основная папка",
                            MinecraftVersion = legacyMain.MinecraftVersion,
                            Loader = legacyMain.Loader,
                            GameDirectory = instanceStore.GameDir(legacyMain),
                            MaximumRamMb = settings.MaximumRamMb,
                            FpsBoost = settings.FpsBoost,
                            JavaPathOverride = settings.JavaPathOverride,
                            ExtraJvmArguments = settings.ExtraJvmArguments,
                            ScreenWidth = settings.ScreenWidth,
                            ScreenHeight = settings.ScreenHeight,
                            FullScreen = settings.FullScreen,
                            RuntimeSettingsInitialized = true,
                            AccountProfileId = defaultAccountId,
                            AccountProfileInitialized = true
                        });
                        changed = true;
                    }
                }
            }

            // Previously auto-created instances may exist without a visible BuildProfile
            // (for example after the first launch from Quick Play). Surface them in the list.
            foreach (var instance in instanceStore.List())
            {
                if (builds.Any(build =>
                    string.Equals(build.Id, instance.Id, StringComparison.OrdinalIgnoreCase)))
                    continue;

                try
                {
                    if (string.IsNullOrWhiteSpace(instance.MinecraftVersion))
                        continue;

                    var instanceDirectory = instanceStore.GameDir(instance);
                    var pathAlreadyUsed = builds.Any(build =>
                        !string.IsNullOrWhiteSpace(build.GameDirectory) &&
                        string.Equals(
                            Path.GetFullPath(build.GameDirectory),
                            Path.GetFullPath(instanceDirectory),
                            StringComparison.OrdinalIgnoreCase));
                    if (pathAlreadyUsed)
                        continue;

                    builds.Add(new BuildProfile
                    {
                        Id = instance.Id,
                        Name = string.IsNullOrWhiteSpace(instance.Name)
                            ? LoaderIds.ToDisplay(instance.Loader) + " " + instance.MinecraftVersion
                            : instance.Name,
                        MinecraftVersion = instance.MinecraftVersion,
                        Loader = LoaderIds.Normalize(instance.Loader),
                        GameDirectory = instanceDirectory,
                        MaximumRamMb = settings.MaximumRamMb,
                        FpsBoost = settings.FpsBoost,
                        JavaPathOverride = settings.JavaPathOverride,
                        ExtraJvmArguments = settings.ExtraJvmArguments,
                        ScreenWidth = settings.ScreenWidth,
                        ScreenHeight = settings.ScreenHeight,
                        FullScreen = settings.FullScreen,
                        RuntimeSettingsInitialized = true,
                        AccountProfileId = defaultAccountId,
                        AccountProfileInitialized = true
                    });
                    changed = true;
                }
                catch (Exception ex)
                {
                    setStatus("Не удалось добавить экземпляр " + instance.Id + ": " + ex.Message);
                }
            }

            foreach (var saved in settings.SavedBuilds)
            {
                var parts = saved.Split('|');
                var buildName = parts.Length >= 3 ? parts[0].Trim() : saved.Trim();
                var buildVersion = parts.Length >= 3 ? parts[1].Trim() : settings.LastVersion;
                var loader = parts.Length >= 3 ? parts[2].Trim() : settings.ModLoader;
                if (string.IsNullOrWhiteSpace(buildName) || string.IsNullOrWhiteSpace(buildVersion))
                    continue;

                var normalizedLoader = LoaderIds.Normalize(loader);
                if (builds.Any(build =>
                    string.Equals(build.Name, buildName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(build.MinecraftVersion, buildVersion, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(LoaderIds.Normalize(build.Loader), normalizedLoader, StringComparison.Ordinal)))
                    continue;

                var instance = instanceStore.Create(buildName, buildVersion, normalizedLoader);
                builds.Add(new BuildProfile
                {
                    Id = instance.Id,
                    Name = buildName,
                    MinecraftVersion = buildVersion,
                    Loader = normalizedLoader,
                    GameDirectory = instanceStore.GameDir(instance),
                    MaximumRamMb = settings.MaximumRamMb,
                    FpsBoost = settings.FpsBoost
                });
                changed = true;
            }

            if (settings.SavedBuilds.Count > 0)
            {
                settings.SavedBuilds.Clear();
                saveSettings();
                changed = true;
            }

            if (changed)
                store.Save(builds);
        }

        importPack.Click += async (_, _) =>
        {
            try
            {
                var imported = await importMrpackAsync();
                if (imported is null) return;
                imported.JavaPathOverride = settings.JavaPathOverride;
                imported.ExtraJvmArguments = settings.ExtraJvmArguments;
                imported.ScreenWidth = settings.ScreenWidth;
                imported.ScreenHeight = settings.ScreenHeight;
                imported.FullScreen = settings.FullScreen;
                imported.RuntimeSettingsInitialized = true;
                imported.AccountProfileId = settings.ActiveProfileId;
                imported.AccountProfileInitialized = true;
                store.AddImportedAndSave(builds, imported, instanceStore);

                try
                {
                    saveSettings();
                }
                catch (Exception settingsError)
                {
                    Refresh();
                    setStatus("MRPack импортирован и сохранён, но общие настройки не удалось записать: " + settingsError.Message);
                    return;
                }

                Refresh();
                setStatus("Импортирована сборка: " + imported.Name);
            }
            catch (Exception ex)
            {
                setStatus("Не удалось импортировать .mrpack: " + ex.Message);
            }
        };

        importCurseForgePack.Click += async (_, _) =>
        {
            try
            {
                var imported = await importCurseForgePackAsync();
                if (imported is null) return;
                imported.JavaPathOverride = settings.JavaPathOverride;
                imported.ExtraJvmArguments = settings.ExtraJvmArguments;
                imported.ScreenWidth = settings.ScreenWidth;
                imported.ScreenHeight = settings.ScreenHeight;
                imported.FullScreen = settings.FullScreen;
                imported.RuntimeSettingsInitialized = true;
                imported.AccountProfileId = settings.ActiveProfileId;
                imported.AccountProfileInitialized = true;
                store.AddImportedAndSave(builds, imported, instanceStore);

                try
                {
                    saveSettings();
                }
                catch (Exception settingsError)
                {
                    Refresh();
                    setStatus("CurseForge-сборка импортирована и сохранена, но общие настройки не удалось записать: " + settingsError.Message);
                    return;
                }

                Refresh();
                setStatus("Импортирована CurseForge-сборка: " + imported.Name);
            }
            catch (Exception ex)
            {
                setStatus("Не удалось импортировать CurseForge .zip: " + ex.Message);
            }
        };

        add.Click += (_, _) =>
        {
            var selection = ShowCreateBuildDialog();
            if (selection is null)
                return;

            InstanceInfo? createdInstance = null;
            BuildProfile? createdProfile = null;
            var profilePersisted = false;

            try
            {
                createdInstance = instanceStore.Create(
                    selection.Value.Name,
                    selection.Value.Version,
                    selection.Value.Loader);

                createdProfile = new BuildProfile
                {
                    Id = createdInstance.Id,
                    Name = selection.Value.Name,
                    MinecraftVersion = selection.Value.Version,
                    Loader = selection.Value.Loader,
                    LoaderVersion = createdInstance.LoaderVersion,
                    GameDirectory = instanceStore.GameDir(createdInstance),
                    MaximumRamMb = selection.Value.RamMb,
                    FpsBoost = selection.Value.FpsBoost,
                    JavaPathOverride = settings.JavaPathOverride,
                    ExtraJvmArguments = settings.ExtraJvmArguments,
                    ScreenWidth = settings.ScreenWidth,
                    ScreenHeight = settings.ScreenHeight,
                    FullScreen = settings.FullScreen,
                    RuntimeSettingsInitialized = true,
                    AccountProfileId = settings.ActiveProfileId,
                    AccountProfileInitialized = true
                };

                store.Add(builds, createdProfile);
                try
                {
                    store.Save(builds);
                    profilePersisted = true;
                }
                catch
                {
                    store.Remove(builds, createdProfile.Id);
                    throw;
                }

                name.Clear();
                Refresh();

                try
                {
                    saveSettings();
                    setStatus(
                        "Создана сборка «" + createdProfile.Name + "» · Minecraft " +
                        createdProfile.MinecraftVersion + " · " + createdProfile.DisplayLoader + ".");
                }
                catch (Exception settingsError)
                {
                    setStatus("Сборка сохранена, но общие настройки не обновлены: " + settingsError.Message);
                }
            }
            catch (Exception ex)
            {
                if (!profilePersisted && createdProfile is not null)
                    store.Remove(builds, createdProfile.Id);

                if (!profilePersisted && createdInstance is not null)
                {
                    try
                    {
                        instanceStore.Delete(createdInstance.Id);
                    }
                    catch (Exception cleanupError)
                    {
                        setStatus(
                            "Не удалось создать сборку: " + ex.Message +
                            ". Пустой новый экземпляр не удалось очистить: " + cleanupError.Message);
                        return;
                    }
                }

                setStatus(profilePersisted
                    ? "Сборка сохранена, но произошла ошибка после сохранения: " + ex.Message
                    : "Не удалось создать сборку: " + ex.Message);
            }
        };

        pendingCopiesButton.Click += (_, _) =>
        {
            var pending = instanceStore.ListPending();
            if (pending.Count == 0)
            {
                RefreshPendingCopiesButton();
                setStatus("Незавершённых копий нет.");
                return;
            }

            // A profile is persisted only after all selected files were copied.
            // Such an instance can be safely promoted to ready instead of deleted.
            var referencedIds = builds
                .Select(build => build.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var referencedPending = pending.Where(item => referencedIds.Contains(item.Id)).ToList();
            var promoted = 0;
            var promotionFailures = new List<string>();
            foreach (var item in referencedPending)
            {
                try
                {
                    instanceStore.CompletePending(item.Id);
                    promoted++;
                }
                catch (Exception ex)
                {
                    promotionFailures.Add(item.Name + ": " + ex.Message);
                }
            }

            if (promoted > 0)
                Refresh();

            var incomplete = pending
                .Where(item => !referencedIds.Contains(item.Id))
                .ToList();

            if (incomplete.Count == 0)
            {
                RefreshPendingCopiesButton();
                setStatus(promotionFailures.Count == 0
                    ? "Восстановлены полностью скопированные экземпляры: " + promoted + "."
                    : "Восстановлено " + promoted + " экземпляров. Не удалось завершить: " + string.Join(" | ", promotionFailures));
                return;
            }

            var details = string.Join(
                Environment.NewLine + Environment.NewLine,
                incomplete.Take(6).Select(item =>
                    "• " + item.Name + Environment.NewLine + instanceStore.InstanceDir(item.Id)));
            if (incomplete.Count > 6)
                details += Environment.NewLine + "…и ещё " + (incomplete.Count - 6) + ".";

            const string prompt =
                "Найдены частичные копии без сохранённого профиля. Они не отображаются среди рабочих сборок и не затрагивают исходные папки.\n\n" +
                "Да — удалить только эти незавершённые экземпляры.\n" +
                "Нет — оставить файлы на диске.\n\n";
            var message = prompt + details;
            var owner = p.FindForm();
            var choice = owner is null
                ? MessageBox.Show(message, "Восстановление копий", MessageBoxButtons.YesNo, MessageBoxIcon.Warning)
                : MessageBox.Show(owner, message, "Восстановление копий", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);

            if (choice == DialogResult.Yes)
            {
                var removed = 0;
                var failures = new List<string>();
                foreach (var item in incomplete)
                {
                    try
                    {
                        instanceStore.Delete(item.Id);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        failures.Add(item.Name + ": " + ex.Message);
                    }
                }

                RefreshPendingCopiesButton();
                setStatus(failures.Count == 0
                    ? "Удалены незавершённые копии: " + removed + ". Исходные сборки и их данные не затронуты."
                    : "Удалено " + removed + " незавершённых копий. Ошибки: " + string.Join(" | ", failures));
            }
            else
            {
                RefreshPendingCopiesButton();
                setStatus("Незавершённые копии оставлены на диске без изменений.");
            }
        };

        favoriteOnly.CheckedChanged += (_, _) => Refresh();
        buildSearch.TextChanged += (_, _) => Refresh();
        buildLoaderFilter.SelectedIndexChanged += (_, _) => Refresh();
        buildSort.SelectedIndexChanged += (_, _) => Refresh();
        p.Disposed += (_, _) => activeCloneCancellation?.Cancel();

        RefreshPendingCopiesButton();
        Refresh();
        return p;
    }

    static string FormatBytes(long bytes)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        var value = (double)Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }

    static Button MakeButton(string text, Icon? _, int width)
    {
        var lower = text.ToLowerInvariant();
        var iconKey =
            lower.Contains("создать") ? "plus" :
            lower.Contains("импорт") ? "import" :
            lower.Contains("запустить") ? "play" :
            lower.Contains("настроить") ? "settings" :
            lower.Contains("папка") ? "folder" :
            lower.Contains("копия") ? "copy" :
            lower.Contains("незаверш") ? "diagnostics" :
            lower.Contains("отменить") ? "close" :
            lower.Contains("экспорт") ? "download" :
            lower.Contains("удалить") ? "trash" :
            lower.Contains("★") || lower.Contains("☆") ? "star" :
            "plugin";
        var isDanger = lower.Contains("удалить");
        var back = isDanger ? Color.FromArgb(48, 42, 54) : Color.FromArgb(34, 43, 63);
        var button = new Button
        {
            Text = text,
            Width = width,
            Height = 36,
            FlatStyle = FlatStyle.Flat,
            BackColor = back,
            ForeColor = Color.FromArgb(237, 242, 251),
            Font = new Font("Segoe UI Semibold", 8.7f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 0, 7, 7),
            TextImageRelation = TextImageRelation.ImageBeforeText,
            ImageAlign = ContentAlignment.MiddleLeft,
            Image = MainForm.CreateShellIconBitmap(iconKey, Color.FromArgb(185, 199, 225), 17),
            Padding = new Padding(8, 0, 7, 0),
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(57, 73, 101);
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(
            Math.Min(255, back.R + 12),
            Math.Min(255, back.G + 13),
            Math.Min(255, back.B + 16));
        button.Disposed += (_, _) =>
        {
            button.Image?.Dispose();
            button.Image = null;
        };
        return button;
    }
}
