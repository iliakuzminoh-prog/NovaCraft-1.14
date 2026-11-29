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
        ComboBox? homeQuickVersion,
        ComboBox? homeQuickLoader,
        Action saveSettings,
        Action<string> setStatus,
        Func<Task> launchAsync,
        Func<Task<BuildProfile?>> importMrpackAsync,
        Func<Task<BuildProfile?>> importCurseForgePackAsync,
        Func<BuildProfile, Task> exportMrpackAsync)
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
            RowCount = 4,
            BackColor = Color.Transparent
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var heading = new Label
        {
            Text = "Мои сборки",
            AutoSize = true,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 26, FontStyle.Bold),
            Margin = new Padding(4, 0, 4, 4)
        };
        var description = new Label
        {
            Text = "Отдельные профили Minecraft, загрузчика, памяти и папки игры. Каждая сборка запускается из своей папки.",
            AutoSize = true,
            ForeColor = Color.FromArgb(151, 161, 183),
            Margin = new Padding(6, 0, 6, 14)
        };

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
        var favoriteOnly = new CheckBox
        {
            Text = "Только избранные",
            AutoSize = true,
            ForeColor = Color.Gainsboro,
            Margin = new Padding(8, 8, 0, 0)
        };

        toolbar.Controls.Add(name);
        toolbar.Controls.Add(add);
        toolbar.Controls.Add(importPack);
        toolbar.Controls.Add(importCurseForgePack);
        toolbar.Controls.Add(favoriteOnly);

        var list = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 0, 8, 20),
            BackColor = Color.Transparent
        };

        root.Controls.Add(heading, 0, 0);
        root.Controls.Add(description, 0, 1);
        root.Controls.Add(toolbar, 0, 2);
        root.Controls.Add(list, 0, 3);
        p.Controls.Add(root);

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

            BuildProfileLaunch.Apply(settings, build);
            Persist();
        }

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

            var visible = builds
                .OrderByDescending(x => x.Favorite)
                .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .Where(x => !favoriteOnly.Checked || x.Favorite)
                .ToList();

            if (visible.Count == 0)
            {
                list.Controls.Add(new Label
                {
                    Text = favoriteOnly.Checked
                        ? "Избранных сборок пока нет."
                        : "Сборок пока нет. Создай первую выше.",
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

        Control CreateCard(BuildProfile build)
        {
            var card = new PremiumSurfacePanel
            {
                Width = 376,
                Height = 274,
                Margin = new Padding(0, 0, 12, 12),
                BackColor = Color.FromArgb(24, 31, 49),
                TopColor = Color.FromArgb(31, 40, 62),
                BottomColor = Color.FromArgb(20, 27, 43),
                OutlineColor = Color.FromArgb(50, 66, 96),
                CornerRadius = 16,
                Padding = new Padding(14)
            };

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 42,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Color.Transparent
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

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

            header.Controls.Add(title, 0, 0);
            header.Controls.Add(star, 1, 0);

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

            var info = new Label
            {
                Text = $"Minecraft {build.MinecraftVersion}\nОЗУ: {build.MaximumRamMb} МБ  •  FPS Boost: {(build.FpsBoost ? "вкл." : "выкл.")}\n{build.GameDirectory}",
                Dock = DockStyle.Top,
                Height = 68,
                ForeColor = Color.FromArgb(166, 176, 198),
                AutoEllipsis = true
            };

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 92,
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
                if (EditBuild(build))
                {
                    Persist();
                    Refresh();
                }
            };

            var folder = MakeButton("Папка", SystemIcons.WinLogo, 76);
            folder.Click += (_, _) =>
            {
                try
                {
                    Directory.CreateDirectory(build.GameDirectory);
                    Process.Start(new ProcessStartInfo("explorer.exe", """ + build.GameDirectory + """)
                    {
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    setStatus("Не удалось открыть папку: " + ex.Message);
                }
            };

            var duplicate = MakeButton("Копия", SystemIcons.Asterisk, 76);
            duplicate.Click += (_, _) =>
            {
                try
                {
                    var copy = store.Duplicate(builds, build.Id);
                    var copyInstance = instanceStore.Create(copy.Name, copy.MinecraftVersion, copy.Loader);
                    copy.Id = copyInstance.Id;
                    copy.GameDirectory = instanceStore.GameDir(copyInstance);
                    Persist();
                    Refresh();
                }
                catch (Exception ex)
                {
                    setStatus("Не удалось создать копию: " + ex.Message);
                }
            };

            var exportPack = MakeButton("Экспорт .mrpack", SystemIcons.WinLogo, 136);
            exportPack.Click += async (_, _) =>
            {
                try { await exportMrpackAsync(build); }
                catch (Exception ex) { setStatus("Не удалось экспортировать .mrpack: " + ex.Message); }
            };

            var remove = MakeButton("Удалить", SystemIcons.Warning, 76);
            remove.Click += (_, _) =>
            {
                if (MessageBox.Show(
                    "Удалить профиль «" + build.Name + "»? Файлы игры в его папке останутся.",
                    "Удаление сборки",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) != DialogResult.Yes)
                    return;

                store.Remove(builds, build.Id);
                Persist();
                Refresh();
            };

            actions.Controls.AddRange(new Control[] { launch, edit, folder, duplicate, remove, exportPack });
            card.Controls.Add(actions);
            card.Controls.Add(info);
            card.Controls.Add(loaderRow);
            card.Controls.Add(header);
            return card;
        }

        bool EditBuild(BuildProfile build)
        {
            using var dialog = new Form
            {
                Text = "Настройки сборки",
                Width = 560,
                Height = 430,
                MinimumSize = new Size(520, 390),
                StartPosition = FormStartPosition.CenterParent,
                BackColor = Color.FromArgb(18, 20, 31),
                ForeColor = Color.White,
                MinimizeBox = false,
                MaximizeBox = false
            };

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(18),
                ColumnCount = 2,
                RowCount = 7,
                BackColor = Color.Transparent
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var row = 0; row < 6; row++)
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var buildName = new TextBox { Text = build.Name, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 10) };

            var versionChoice = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Top,
                IntegralHeight = false,
                MaxDropDownItems = 18,
                Margin = new Padding(0, 0, 0, 10),
                AutoCompleteMode = AutoCompleteMode.SuggestAppend,
                AutoCompleteSource = AutoCompleteSource.ListItems
            };
            foreach (var item in version.Items)
            {
                var id = item?.ToString();
                if (!string.IsNullOrWhiteSpace(id) && !versionChoice.Items.Contains(id))
                    versionChoice.Items.Add(id);
            }
            if (!versionChoice.Items.Contains(build.MinecraftVersion))
                versionChoice.Items.Add(build.MinecraftVersion);
            versionChoice.SelectedItem = build.MinecraftVersion;

            var loaderChoice = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Top,
                IntegralHeight = false,
                Margin = new Padding(0, 0, 0, 10)
            };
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
                AutoSize = true,
                MaximumSize = new Size(360, 0),
                ForeColor = Color.FromArgb(218, 180, 118),
                Margin = new Padding(0, 0, 0, 10)
            };

            var ramInput = new NumericUpDown
            {
                Minimum = 512,
                Maximum = 32768,
                Increment = 256,
                Value = Math.Clamp(build.MaximumRamMb, 512, 32768),
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 10)
            };
            var fps = new CheckBox
            {
                Text = "Включить FPS Boost",
                Checked = build.FpsBoost,
                AutoSize = true,
                ForeColor = Color.White,
                Margin = new Padding(0, 3, 0, 10)
            };
            var path = new TextBox
            {
                Text = build.GameDirectory,
                ReadOnly = true,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 10)
            };

            void AddRow(string caption, Control control, int row)
            {
                var label = new Label
                {
                    Text = caption,
                    AutoSize = true,
                    ForeColor = Color.FromArgb(184, 194, 212),
                    Margin = new Padding(0, 7, 8, 10),
                    Anchor = AnchorStyles.Left
                };
                layout.Controls.Add(label, 0, row);
                layout.Controls.Add(control, 1, row);
            }

            AddRow("Название", buildName, 0);
            AddRow("Minecraft", versionChoice, 1);
            AddRow("Загрузчик", loaderChoice, 2);
            layout.Controls.Add(loaderWarning, 1, 3);
            AddRow("ОЗУ, МБ", ramInput, 4);
            AddRow("Производительность", fps, 5);
            AddRow("Папка игры", path, 6);

            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 48,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Padding = new Padding(0, 7, 0, 0),
                BackColor = Color.Transparent
            };
            var ok = new Button { Text = "Сохранить", Width = 112, Height = 32, FlatStyle = FlatStyle.Flat };
            var cancel = new Button { Text = "Отмена", Width = 92, Height = 32, FlatStyle = FlatStyle.Flat, DialogResult = DialogResult.Cancel };
            ok.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(buildName.Text))
                {
                    MessageBox.Show("Название не может быть пустым.", "NovaCraft", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (versionChoice.SelectedItem is null || loaderChoice.SelectedItem is null)
                {
                    MessageBox.Show("Выбери версию Minecraft и загрузчик.", "NovaCraft", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                            buildName.Text.Trim());

                        if (string.Equals(settings.ActiveBuildId, previousId, StringComparison.OrdinalIgnoreCase))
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
                            BuildProfileLaunch.Apply(settings, build);
                        }
                    }
                    else
                    {
                        build.Name = buildName.Text.Trim();
                    }

                    build.MaximumRamMb = (int)ramInput.Value;
                    build.FpsBoost = fps.Checked;
                    dialog.DialogResult = DialogResult.OK;
                    dialog.Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        "Не удалось изменить сборку. Старая папка не удалялась.\n\n" + ex.Message,
                        "NovaCraft",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            };
            footer.Controls.Add(cancel);
            footer.Controls.Add(ok);
            dialog.Controls.Add(layout);
            dialog.Controls.Add(footer);
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;

            return dialog.ShowDialog(p.FindForm()) == DialogResult.OK;
        }

        void MigrateLegacyProfiles()
        {
            var changed = false;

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
                            FpsBoost = settings.FpsBoost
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
                        FpsBoost = settings.FpsBoost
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
                store.Add(builds, imported);
                Persist();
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
                store.Add(builds, imported);
                Persist();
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
            try
            {
                var selectedVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
                var selectedLoader = LoaderIds.Normalize(gameLoader.SelectedItem?.ToString() ?? settings.ModLoader);
                if (string.IsNullOrWhiteSpace(selectedVersion))
                {
                    setStatus("Сначала выбери версию Minecraft.");
                    return;
                }

                var buildName = string.IsNullOrWhiteSpace(name.Text)
                    ? "Моя сборка " + (builds.Count + 1)
                    : name.Text.Trim();

                var instance = instanceStore.Create(buildName, selectedVersion, selectedLoader);
                var build = new BuildProfile
                {
                    Name = buildName,
                    MinecraftVersion = selectedVersion,
                    Loader = selectedLoader,
                    GameDirectory = instanceStore.GameDir(instance),
                    MaximumRamMb = settings.MaximumRamMb,
                    FpsBoost = settings.FpsBoost
                };

                build.Id = instance.Id;
                store.Add(builds, build);
                Persist();
                name.Clear();
                Refresh();
                setStatus("Сборка создана: " + buildName);
            }
            catch (Exception ex)
            {
                setStatus("Не удалось создать сборку: " + ex.Message);
            }
        };

        favoriteOnly.CheckedChanged += (_, _) => Refresh();
        Refresh();
        return p;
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
