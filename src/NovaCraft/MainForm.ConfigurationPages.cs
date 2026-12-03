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
    TabPage JavaPage()
        {
            var page = new TabPage("Java")
            {
                BackColor = Color.FromArgb(13, 15, 25),
                Padding = new Padding(24),
                AutoScroll = true
            };
    
            var pageHeader = CreatePremiumPageHeader(
                "Java runtime",
                "Подготовка и проверка подходящей версии Java для Minecraft.",
                "java");
            pageHeader.Location = new Point(24, 12);
            pageHeader.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            page.Controls.Add(pageHeader);

            var runtimeCard = ModernCard(860, 280, "ВЫБРАННАЯ JAVA И ПОДГОТОВКА", Color.FromArgb(22, 25, 39));
            runtimeCard.Location = new Point(24, 115);
            runtimeCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
    
            var selected = new Label
            {
                Text = "Выбранная версия: " + (version.SelectedItem?.ToString() ?? settings.LastVersion),
                AutoSize = true,
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
                Location = new Point(18, 50)
            };
            runtimeCard.Controls.Add(selected);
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
                Location = new Point(18, 86),
                BackColor = Color.FromArgb(31, 35, 44),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            runtimeCard.Controls.Add(javaPath);
    
            var details = new Label
            {
                Text = "Нажми «Проверить runtime». Если нужной Java ещё нет, используй подготовку выбранной версии.",
                AutoSize = false,
                Size = new Size(820, 58),
                ForeColor = Color.FromArgb(176, 188, 207),
                Location = new Point(18, 132)
            };
            runtimeCard.Controls.Add(details);
    
            var actions = new FlowLayoutPanel
            {
                Location = new Point(18, 205),
                Width = 820,
                Height = 58,
                WrapContents = true,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = Color.Transparent
            };
    
            var inspect = ModernButton("Проверить runtime", 170, 42);
            var prepare = ModernButton("Подготовить Minecraft + Java", 225, 42);
            var manage = ModernButton("Управление Java", 180, 42);
            var open = ModernButton("Открыть папку", 135, 42);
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
                    var autoJava = activeLauncher.GetJavaPath(metadata);
    
                    if (string.IsNullOrWhiteSpace(autoJava) || !File.Exists(autoJava))
                        autoJava = activeLauncher.GetDefaultJavaPath();
    
                    var resolvedJava = JavaRuntimePathService.ResolveForLaunch(
                        settings.JavaPathOverride, autoJava);
    
                    var runtime = await JavaRuntimePathService.ProbeAsync(
                        resolvedJava,
                        timeout: TimeSpan.FromSeconds(8));
                    var requirement = JavaRuntimePathService.ResolveRequirement(
                        JsonSerializer.Serialize(metadata),
                        launchVersion);
                    var compatibility = JavaRuntimePathService.EvaluateCompatibility(
                        runtime,
                        requirement);

                    javaPath.Text = Path.GetFullPath(resolvedJava);
                    open.Enabled = true;
                    details.Text =
                        $"Java {runtime.Version} · {runtime.Vendor} · {runtime.Architecture}" +
                        (runtime.DataModelBits is int bits ? $" · {bits}-bit" : string.Empty) +
                        Environment.NewLine +
                        compatibility.Message +
                        Environment.NewLine +
                        (string.IsNullOrWhiteSpace(settings.JavaPathOverride)
                            ? "Runtime выбран автоматически через CmlLib."
                            : "Используется пользовательский runtime.");

                    if (runtime.DataModelBits == 32)
                        details.Text += Environment.NewLine +
                            "32-битная Java ограничивает доступный размер heap.";

                    status.Text = compatibility.Level == JavaRuntimeCompatibilityLevel.Exact
                        ? "Java runtime проверен: версия совпадает"
                        : compatibility.Level == JavaRuntimeCompatibilityLevel.TooOld
                            ? "Внимание: выбранная Java старее требования Minecraft"
                            : "Java runtime проверен с предупреждением";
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
    
            async Task ManageJavaAsync()
            {
                try
                {
                    var selectedVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
                    if (string.IsNullOrWhiteSpace(selectedVersion))
                        throw new InvalidOperationException("Сначала выбери версию Minecraft.");

                    SaveSettings();
                    ResolveActiveInstance();
                    SetBusy(true, "Получаю требование Java для выбранного Minecraft…");

                    var activeLauncher = GetLauncher();
                    var metadata = await activeLauncher.GetVersionAsync(selectedVersion);
                    var automaticJava = activeLauncher.GetJavaPath(metadata);

                    if (string.IsNullOrWhiteSpace(automaticJava) || !File.Exists(automaticJava))
                        automaticJava = activeLauncher.GetDefaultJavaPath();

                    var requirement = JavaRuntimePathService.ResolveRequirement(
                        JsonSerializer.Serialize(metadata),
                        selectedVersion);

                    SetBusy(false);

                    using var manager = new JavaRuntimeManagerDialog(
                        requirement,
                        settings.JavaPathOverride,
                        automaticJava);

                    if (manager.ShowDialog(this) != DialogResult.OK)
                        return;

                    var chosenPath = manager.SelectedJavaPath ?? string.Empty;
                    settings.JavaPathOverride = chosenPath;

                    if (javaPathOverrideInput is not null)
                        javaPathOverrideInput.Text = chosenPath;

                    SaveSettings();

                    javaPath.Text = string.IsNullOrWhiteSpace(chosenPath)
                        ? automaticJava ?? string.Empty
                        : chosenPath;
                    open.Enabled = !string.IsNullOrWhiteSpace(javaPath.Text) && File.Exists(javaPath.Text);

                    details.Text = string.IsNullOrWhiteSpace(chosenPath)
                        ? "Для активной сборки восстановлен автоматический выбор Java через CmlLib."
                        : "Для активной сборки назначена проверенная Java:" +
                          Environment.NewLine + chosenPath;

                    status.Text = string.IsNullOrWhiteSpace(chosenPath)
                        ? "Java: автоматический выбор CmlLib"
                        : "Java сохранена в активной сборке";
                }
                catch (Exception ex)
                {
                    Fail("Не удалось открыть или сохранить менеджер Java", ex);
                }
                finally
                {
                    SetBusy(false);
                }
            }

            inspect.Click += async (_, _) => await InspectJavaAsync(false);
            prepare.Click += async (_, _) => await InspectJavaAsync(true);
            manage.Click += async (_, _) => await ManageJavaAsync();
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
    
            actions.Controls.AddRange(new Control[] { inspect, prepare, manage, open });
            runtimeCard.Controls.Add(actions);

            void LayoutJavaCard()
            {
                var width = Math.Max(620, page.ClientSize.Width - 48);
                runtimeCard.Width = width;
                var innerWidth = Math.Max(300, runtimeCard.ClientSize.Width - 36);
                javaPath.Width = innerWidth;
                details.Width = innerWidth;
                actions.Width = innerWidth;
                pageHeader.Width = width;
            }

            page.Controls.Add(runtimeCard);
            page.Resize += (_, _) => LayoutJavaCard();
            LayoutJavaCard();
            return page;
        }

    TabPage PerformancePage()
        {
            var p = new TabPage("Производительность") { BackColor = Color.FromArgb(13,15,25), Padding = new Padding(24), AutoScroll = true };
            var pageHeader = CreatePremiumPageHeader(
                "Производительность",
                "Профили Java, проверка оборудования и обратимый графический профиль для старых видеокарт.",
                "performance");
            pageHeader.Location = new Point(24, 12);
            pageHeader.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            p.Controls.Add(pageHeader);
            var active = new Label { Text = "Профиль Java: " + (settings.FpsBoost ? "Оптимизированный" : "Сбалансированный"), AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold), Location = new Point(28,105) };
            p.Controls.Add(active);
            var balanced = ModernCard(410, 180, "СБАЛАНСИРОВАННЫЙ", Color.FromArgb(23, 27, 42));
            balanced.Location = new Point(24, 145);
            balanced.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            var balancedDescription = new Label
            {
                Text = "Для обычной игры и слабых ПК.\nДо 2 ГБ; лимит зависит от свободной ОЗУ.\nОптимизированный профиль Java: выключен",
                AutoSize = false,
                ForeColor = Color.FromArgb(190, 198, 215),
                Location = new Point(18, 50),
                Size = new Size(374, 64)
            };
            balanced.Controls.Add(balancedDescription);
            void ApplyJavaPreset(bool optimized)
            {
                try
                {
                    var memory = HardwareDiagnosticsService.GetPhysicalMemoryStatus();
                    var suggested = memory.Available
                        ? HardwareDiagnosticsService.CalculateSuggestedHeapMb(
                            memory.TotalBytes,
                            memory.AvailableBytes)
                        : 0;

                    var maximumHeap = optimized ? 3072 : 2048;
                    settings.MaximumRamMb = suggested > 0
                        ? Math.Min(maximumHeap, suggested)
                        : maximumHeap;
                    settings.FpsBoost = optimized;

                    ram.Value = Math.Clamp(
                        settings.MaximumRamMb,
                        (int)ram.Minimum,
                        (int)ram.Maximum);
                    boost.Checked = optimized;

                    // SaveSettings also captures the runtime options into the active
                    // BuildProfile. A global-only save would let the next build switch
                    // restore stale FpsBoost/RAM values over this preset.
                    SaveSettings();

                    active.Text = optimized
                        ? "Профиль Java: Оптимизированный"
                        : "Текущий профиль: Сбалансированный";
                    status.Text = optimized
                        ? "Оптимизированный профиль Java сохранён для активной сборки"
                        : "Сбалансированный профиль Java сохранён для активной сборки";
                }
                catch (Exception ex)
                {
                    Fail("Не удалось сохранить профиль Java", ex);
                }
            }

            p.VisibleChanged += (_, _) =>
            {
                if (p.Visible)
                {
                    active.Text = "Профиль Java: " +
                        (settings.FpsBoost ? "Оптимизированный" : "Сбалансированный");
                }
            };

            var b1 = ModernButton("Применить", 130, 38);
            b1.Location = new Point(18, 125);
            b1.Click += (_, _) => ApplyJavaPreset(optimized: false);
            balanced.Controls.Add(b1);
            var boostCard = ModernCard(410, 180, "JAVA PERFORMANCE", Color.FromArgb(27, 25, 45));
            boostCard.Location = new Point(455, 145);
            boostCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            var boostDescription = new Label
            {
                Text = "Параметры JVM для совместимых сборок.\nДо 3 ГБ; лимит зависит от свободной ОЗУ.\nЭто меняет параметры Java и сборщика мусора, но само по себе не увеличивает FPS.",
                AutoSize = false,
                ForeColor = Color.FromArgb(190, 198, 215),
                Location = new Point(18, 50),
                Size = new Size(374, 64)
            };
            boostCard.Controls.Add(boostDescription);
            var b2 = ModernButton("Включить", 130, 38);
            b2.Location = new Point(18, 125);
            b2.Click += (_, _) => ApplyJavaPreset(optimized: true);
            boostCard.Controls.Add(b2);
            var safe = ModernCard(841, 175, "БЕЗОПАСНОСТЬ", Color.FromArgb(22, 25, 39));
            safe.Location = new Point(24, 345);
            safe.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            var safeDescription = new Label
            {
                Text = "Профиль Java настраивает память и сборщик мусора. Кнопка ниже устанавливает совместимые оптимизации из Modrinth; файлы проверяются по SHA-512 и добавляются в список обновлений.",
                AutoSize = false,
                Size = new Size(800, 44),
                ForeColor = Color.FromArgb(181, 190, 207),
                Location = new Point(18, 48)
            };
            safe.Controls.Add(safeDescription);
            var installMod = ModernButton("Установить набор оптимизаций", 220, 38);
            installMod.Location = new Point(18, 112);
            installMod.Click += async (_, _) => await InstallPerformanceModAsync();
            safe.Controls.Add(installMod);
    

            var graphicsCard = ModernCard(841, 184, "LEGACY OPENGL · ГРАФИКА", Color.FromArgb(25, 29, 45));
            graphicsCard.Location = new Point(24, 735);
            graphicsCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            var graphicsDescription = new Label
            {
                Text = "Для старых видеокарт: 6 чанков прорисовки, минимум частиц, быстрые эффекты, отключённые тени и меньшая дальность симуляции. Меняется только options.txt; миры, моды, серверный список и драйверы не затрагиваются. Закрой Minecraft перед применением.",
                AutoSize = false,
                Size = new Size(800, 58),
                ForeColor = Color.FromArgb(181, 190, 207),
                Location = new Point(18, 48)
            };
            graphicsCard.Controls.Add(graphicsDescription);

            var applyGraphics = ModernButton("Применить профиль", 165, 36);
            applyGraphics.Location = new Point(18, 126);
            applyGraphics.Click += (_, _) =>
            {
                try
                {
                    var gameVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
                    if (string.IsNullOrWhiteSpace(gameVersion))
                        throw new InvalidOperationException("Сначала выбери версию Minecraft.");

                    var approval = MessageBox.Show(
                        this,
                        "Перед изменением закрой Minecraft. NovaCraft сохранит первую исходную копию options.txt рядом с файлом, изменит только графические параметры и сохранит остальные настройки. " +
                        "Профиль рассчитан на снижение нагрузки, но не гарантирует конкретный прирост FPS. Продолжить?",
                        "Профиль графики для старой видеокарты",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);
                    if (approval != DialogResult.Yes)
                        return;

                    ResolveActiveInstance();
                    var result = LegacyGraphicsPresetService.Apply(settings.GameDirectory, gameVersion);
                    var backupState = File.Exists(result.BackupPath)
                        ? "Исходная копия: " + result.BackupPath
                        : "До применения options.txt отсутствовал; резервная копия не требовалась.";
                    status.Text = "Графический профиль применён. Изменено параметров: " + result.UpdatedSettings;
                    MessageBox.Show(
                        this,
                        "Изменено параметров: " + result.UpdatedSettings + Environment.NewLine + backupState +
                        Environment.NewLine + Environment.NewLine +
                        "Вернуть исходные настройки можно кнопкой «Восстановить».",
                        "Legacy OpenGL",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    Fail("Не удалось применить графический профиль", ex);
                }
            };
            graphicsCard.Controls.Add(applyGraphics);

            var restoreGraphics = ModernButton("Восстановить", 145, 36);
            restoreGraphics.Location = new Point(194, 126);
            restoreGraphics.BackColor = Color.FromArgb(49, 57, 78);
            restoreGraphics.Click += (_, _) =>
            {
                try
                {
                    var approval = MessageBox.Show(
                        this,
                        "Minecraft должен быть закрыт. Восстановить исходный options.txt из резервной копии NovaCraft?",
                        "Восстановление графики",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);
                    if (approval != DialogResult.Yes)
                        return;

                    ResolveActiveInstance();
                    if (!LegacyGraphicsPresetService.Restore(settings.GameDirectory))
                    {
                        MessageBox.Show(
                            this,
                            "Резервная копия не найдена. NovaCraft не изменил options.txt.",
                            "Восстановление",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                        return;
                    }

                    status.Text = "Исходные графические настройки восстановлены.";
                    MessageBox.Show(
                        this,
                        "Исходный options.txt восстановлен. Резервная копия сохранена для повторного восстановления.",
                        "Восстановление завершено",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    Fail("Не удалось восстановить исходные настройки", ex);
                }
            };
            graphicsCard.Controls.Add(restoreGraphics);

            var hardwareCard = ModernCard(841, 172, "ОБОРУДОВАНИЕ И ДРАЙВЕР", Color.FromArgb(22, 25, 39));
            hardwareCard.Location = new Point(24, 540);
            hardwareCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            var hardwareDetails = new Label
            {
                Text = "Оборудование ещё не проверено. Проверка не меняет драйверы и настройки Windows.",
                AutoSize = false,
                Size = new Size(625, 78),
                ForeColor = Color.FromArgb(181,190,207),
                Location = new Point(18, 48)
            };
            var inspectHardware = ModernButton("Проверить", 128, 36);
            inspectHardware.Location = new Point(670, 104);
            inspectHardware.Click += (_, _) =>
            {
                var snapshot = HardwareDiagnosticsService.Detect();
                var adapters = snapshot.DisplayAdapters.Count == 0
                    ? "видеокарта не определена"
                    : string.Join(", ", snapshot.DisplayAdapters);
                var gl = snapshot.OpenGlVersion?.ToString() ?? "не определён";
                var memory = snapshot.Memory.Available
                    ? $"{snapshot.Memory.TotalMb} МБ всего, {snapshot.Memory.AvailableMb} МБ свободно"
                    : "ОЗУ не определена: " + snapshot.Memory.Error;
                var suggested = snapshot.SuggestedHeapMb > 0
                    ? snapshot.SuggestedHeapMb + " МБ"
                    : "не рекомендован (свободной памяти недостаточно)";
                hardwareDetails.Text =
                    "Видеокарта: " + adapters + Environment.NewLine +
                    "OpenGL: " + gl + " · " + (snapshot.OpenGlRenderer ?? snapshot.GraphicsError ?? "renderer не определён") + Environment.NewLine +
                    "ОЗУ: " + memory + Environment.NewLine +
                    "Расчётный лимит Java: " + suggested;
                var issue = HardwareDiagnosticsService.GetModernRendererCompatibilityIssue(snapshot);
                if (issue is not null)
                    hardwareDetails.Text += Environment.NewLine + "Sodium/Embeddium: заблокированы — " + issue;
                WriteLog("Проверка оборудования: " + hardwareDetails.Text.Replace(Environment.NewLine, " | "));
            };
            hardwareCard.Controls.Add(hardwareDetails);
            hardwareCard.Controls.Add(inspectHardware);
    
            void LayoutPerformanceCards()
            {
                var width = Math.Max(620, p.ClientSize.Width - 48);
                pageHeader.Width = width;
                var stack = width < 820;
                var firstWidth = stack ? width : (width - 20) / 2;
                var secondX = stack ? 24 : 24 + firstWidth + 20;

                balanced.Width = firstWidth;
                balanced.Location = new Point(24, 145);
                boostCard.Width = firstWidth;
                boostCard.Location = new Point(secondX, stack ? 340 : 145);

                balancedDescription.Width = Math.Max(220, balanced.ClientSize.Width - 36);
                boostDescription.Width = Math.Max(220, boostCard.ClientSize.Width - 36);

                safe.Width = width;
                safe.Location = new Point(24, stack ? 535 : 345);
                safeDescription.Width = Math.Max(300, safe.ClientSize.Width - 36);

                hardwareCard.Width = width;
                hardwareCard.Location = new Point(24, stack ? 730 : 540);
                hardwareDetails.Width = Math.Max(260, hardwareCard.ClientSize.Width - 190);
                inspectHardware.Location = new Point(hardwareCard.ClientSize.Width - 146, 104);

                graphicsCard.Width = width;
                graphicsCard.Location = new Point(24, stack ? 925 : 735);
                graphicsDescription.Width = Math.Max(300, graphicsCard.ClientSize.Width - 36);
            }

            p.Controls.AddRange(new Control[] { balanced, boostCard, safe, hardwareCard, graphicsCard });
            p.Resize += (_, _) => LayoutPerformanceCards();
            LayoutPerformanceCards();
            return p;
        }

    TabPage SettingsPage()
        {
            var p = new TabPage("Настройки") { BackColor = Color.FromArgb(13,15,25), Padding = new Padding(24), AutoScroll = true };
            var pageHeader = CreatePremiumPageHeader(
                "Настройки",
                "Игровая папка, параметры запуска и подключение источников контента.",
                "settings");
            pageHeader.Location = new Point(24, 12);
            pageHeader.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            p.Controls.Add(pageHeader);
    
            void StyleSettingsText(TextBox input)
            {
                input.BorderStyle = BorderStyle.FixedSingle;
                input.BackColor = Color.FromArgb(16, 22, 35);
                input.ForeColor = Color.FromArgb(235, 241, 250);
                input.Font = new Font("Segoe UI", 9.1f);
            }

            var game = ModernCard(720, 190, "ИГРА", Color.FromArgb(25, 28, 45));
            game.Location = new Point(24, 105);
            game.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            game.Controls.Add(new Label{Text="Папка Minecraft",AutoSize=true,ForeColor=Color.Silver,Location=new Point(18,44)});
            gameDir.Text = settings.GameDirectory;
            gameDir.SetBounds(18, 68, 520, 34);
            StyleSettingsText(gameDir);
            var browse = ModernButton("Выбрать…", 105, 34);
            browse.Location = new Point(548, 68);
            browse.BackColor = Color.FromArgb(38, 48, 70);
            browse.Image = CreateShellIconBitmap("folder", Color.White, 16);
            browse.ImageAlign = ContentAlignment.MiddleLeft;
            browse.TextImageRelation = TextImageRelation.ImageBeforeText;
            browse.Disposed += (_, _) => { browse.Image?.Dispose(); browse.Image = null; };
            browse.Click+=(_,_)=>{using var d=new FolderBrowserDialog{Description="Выберите папку Minecraft",SelectedPath=gameDir.Text};if(d.ShowDialog()==DialogResult.OK)gameDir.Text=d.SelectedPath;};
            game.Controls.AddRange(new Control[]{gameDir,browse});
            game.Controls.Add(new Label{Text="Оперативная память",AutoSize=true,ForeColor=Color.Silver,Location=new Point(18,116)});
            ram.Minimum = 512;ram.Maximum=32768;ram.Increment=256;ram.Value=Math.Clamp(settings.MaximumRamMb,512,32768);ram.SetBounds(150,112,170,34);game.Controls.Add(ram);
            game.Controls.Add(new Label{Text="МБ",AutoSize=true,ForeColor=Color.Silver,Location=new Point(325,120)});
            game.Controls.Add(new Label{Text="Разрешение",AutoSize=true,ForeColor=Color.Silver,Location=new Point(390,116)});
            widthInput=new NumericUpDown{Minimum=800,Maximum=7680,Value=Math.Clamp(settings.ScreenWidth,800,7680),Width=85,Location=new Point(470,112)};
            heightInput=new NumericUpDown{Minimum=600,Maximum=4320,Value=Math.Clamp(settings.ScreenHeight,600,4320),Width=85,Location=new Point(565,112)};
            game.Controls.AddRange(new Control[]{widthInput,heightInput});
    
            var launch = ModernCard(720, 300, "ЗАПУСК", Color.FromArgb(25, 28, 45));
            launch.Location = new Point(24, 310);
            launch.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            fullScreenInput=new CheckBox{Text="Полный экран",Checked=settings.FullScreen,AutoSize=true,Location=new Point(18,48),ForeColor=Color.White};
            closeAfterLaunchInput=new CheckBox{Text="Закрывать NovaCraft после запуска Minecraft",Checked=settings.CloseAfterLaunch,AutoSize=true,Location=new Point(18,82),ForeColor=Color.White};
            autoRepairInput=new CheckBox{Text="Автоисправление типовых ошибок",Checked=settings.AutoRepair,AutoSize=true,Location=new Point(18,116),ForeColor=Color.White};
            launch.Controls.AddRange(new Control[]{fullScreenInput,closeAfterLaunchInput,autoRepairInput});
            launch.Controls.Add(new Label{Text="Дополнительные аргументы Java",AutoSize=true,ForeColor=Color.Silver,Location=new Point(18,151)});
            jvmArgsInput = new TextBox { Text = settings.ExtraJvmArguments, Width = 650, Location = new Point(18, 174) };
            StyleSettingsText(jvmArgsInput);
            launch.Controls.Add(jvmArgsInput);
    
            launch.Controls.Add(new Label
            {
                Text = "Путь к Java (пусто — автоматический выбор CmlLib)",
                AutoSize = true,
                ForeColor = Color.Silver,
                Location = new Point(18, 213)
            });
            javaPathOverrideInput = new TextBox
            {
                Text = settings.JavaPathOverride,
                PlaceholderText = "Путь к javaw.exe или java.exe",
                Width = 520,
                Location = new Point(18, 238),
            };
            StyleSettingsText(javaPathOverrideInput);
            var browseJava = ModernButton("Обзор…", 110, 30);
            browseJava.Location = new Point(548, 236);
            browseJava.Click += (_, _) =>
            {
                using var dialog = new OpenFileDialog
                {
                    Title = "Выбери Java runtime",
                    Filter = "Java runtime (javaw.exe;java.exe)|javaw.exe;java.exe|Исполняемые файлы (*.exe)|*.exe",
                    CheckFileExists = true,
                    Multiselect = false
                };
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    javaPathOverrideInput.Text = dialog.FileName;
            };
            launch.Controls.AddRange(new Control[] { javaPathOverrideInput, browseJava });
    
            var curseForge = ModernCard(720, 190, "CURSEFORGE API", Color.FromArgb(25, 28, 45));
            curseForge.Location = new Point(24, 610);
            curseForge.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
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
            };
            StyleSettingsText(curseForgeKeyInput);
            var curseForgeKeyStatus = new Label
            {
                Text = curseForgeApiKeyStore.HasKey ? "Ключ сохранён в зашифрованном виде" : "Ключ не настроен",
                AutoSize = true,
                Location = new Point(18, 135),
                ForeColor = Color.FromArgb(173, 185, 204)
            };
            var saveCurseForgeKey = ModernButton("Проверить и сохранить", 205, 34);
            saveCurseForgeKey.Location = new Point(475, 91);
            saveCurseForgeKey.BackColor = Color.FromArgb(87, 65, 178);
            saveCurseForgeKey.Image = CreateShellIconBitmap("check", Color.White, 16);
            saveCurseForgeKey.ImageAlign = ContentAlignment.MiddleLeft;
            saveCurseForgeKey.TextImageRelation = TextImageRelation.ImageBeforeText;
            saveCurseForgeKey.Disposed += (_, _) =>
            {
                saveCurseForgeKey.Image?.Dispose();
                saveCurseForgeKey.Image = null;
            };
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
                    RefreshShellProviderSummary();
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
            var removeCurseForgeKey = ModernButton("Удалить", 95, 30);
            removeCurseForgeKey.Location = new Point(475, 132);
            removeCurseForgeKey.BackColor = Color.FromArgb(48, 37, 47);
            removeCurseForgeKey.Image = CreateShellIconBitmap("trash", Color.FromArgb(255, 205, 211), 14);
            removeCurseForgeKey.ImageAlign = ContentAlignment.MiddleLeft;
            removeCurseForgeKey.TextImageRelation = TextImageRelation.ImageBeforeText;
            removeCurseForgeKey.Disposed += (_, _) =>
            {
                removeCurseForgeKey.Image?.Dispose();
                removeCurseForgeKey.Image = null;
            };
            removeCurseForgeKey.Click += (_, _) =>
            {
                try
                {
                    curseForgeApiKeyStore.Delete();
                    curseForgeKeyInput.Clear();
                    curseForgeKeyStatus.Text = "Ключ удалён";
                    status.Text = "Ключ CurseForge удалён";
                    RefreshShellProviderSummary();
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
    
            var save = ModernButton("Сохранить настройки", 210, 42);
            save.Location = new Point(24, 825);
            save.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            save.Click += (_, _) =>
            {
                try
                {
                    SaveSettings();
                    status.Text = "Настройки сохранены";
                }
                catch (Exception ex)
                {
                    Fail("Не удалось сохранить настройки", ex);
                }
            };

            void LayoutSettingsCards()
            {
                var width = Math.Max(620, p.ClientSize.Width - 48);
                pageHeader.Width = width;
                game.Width = width;
                launch.Width = width;
                curseForge.Width = width;

                var gameWidth = game.ClientSize.Width;
                gameDir.Width = Math.Max(260, gameWidth - 151);
                browse.Location = new Point(gameWidth - 123, 68);

                var launchWidth = launch.ClientSize.Width;
                jvmArgsInput!.Width = Math.Max(300, launchWidth - 36);
                javaPathOverrideInput!.Width = Math.Max(260, launchWidth - 160);
                browseJava.Location = new Point(launchWidth - 128, 236);

                var providerWidth = curseForge.ClientSize.Width;
                curseForgeInfo.Width = Math.Max(300, providerWidth - 36);
                curseForgeKeyInput.Width = Math.Max(220, providerWidth - 253);
                saveCurseForgeKey.Location = new Point(providerWidth - 223, 91);
                removeCurseForgeKey.Location = new Point(providerWidth - 118, 132);

                save.Location = new Point(Math.Max(24, width - save.Width + 24), 825);
            }

            p.Controls.AddRange(new Control[] { game, launch, curseForge, save });
            p.Resize += (_, _) => LayoutSettingsCards();
            LayoutSettingsCards();
            return p;
        }
}
