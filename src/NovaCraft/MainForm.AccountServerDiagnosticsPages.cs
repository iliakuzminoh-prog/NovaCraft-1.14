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
TabPage AccountPage()
    {
        var p = new TabPage("Скины") { BackColor = Color.FromArgb(13, 15, 25), Padding = new Padding(24), AutoScroll = true };

        p.Controls.Add(new Label { Text = "ПРОФИЛИ И СКИНЫ", Font = new Font("Segoe UI Semibold", 25, FontStyle.Bold), AutoSize = true, ForeColor = Color.White, Location = new Point(24, 20) });
        p.Controls.Add(new Label { Text = "Офлайн-профили с постоянным UUID и локальными скинами. Никакой Microsoft-авторизации.", AutoSize = true, ForeColor = Color.FromArgb(151, 161, 183), Location = new Point(27, 61) });

        var profileCard = ModernCard(860, 205, "ОФЛАЙН-ПРОФИЛИ", Color.FromArgb(22, 25, 39));
        profileCard.Location = new Point(24, 98);
        profileCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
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
            RefreshShellProfileSummary();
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
        skinCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        var preview = new PictureBox { Location = new Point(18, 48), Size = new Size(220, 220), BackColor = Color.FromArgb(15,18,29), SizeMode = PictureBoxSizeMode.Zoom };
        var skinStatus = new Label { Location = new Point(260, 55), Size = new Size(560, 70), ForeColor = Color.FromArgb(175,185,205), Text = "Выбери PNG. NovaCraft сохранит его в формате LocalSkin, который может использовать CustomSkinLoader." };
        var choose = ModernButton("Выбрать PNG…", 160, 40); choose.Location = new Point(260, 140);
        var bridge = ModernButton("Установить Skin Bridge", 210, 40); bridge.Location = new Point(430, 140);
        var model = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(260, 195), Width = 190, Height = 36 };
        model.Items.AddRange(new object[] { "Classic · 4px", "Slim · 3px" }); model.SelectedIndex = 0;
        var openFolder = ModernButton("Открыть папку скинов", 190, 38); openFolder.Location = new Point(260, 240);

        void ClearPreview()
        {
            var old = preview.Image;
            preview.Image = null;
            old?.Dispose();
        }

        void LoadPreview(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is < 1 or > 8_000_000)
                throw new InvalidDataException("Файл скина отсутствует или превышает 8 МБ.");

            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var image = Image.FromStream(stream, false, true);
            if (!((image.Width == 64 && image.Height == 64) ||
                  (image.Width == 64 && image.Height == 32)))
                throw new InvalidDataException("Сохранённый скин имеет неверный размер. Нужен PNG 64×64 или 64×32.");

            var copy = new Bitmap(image);
            var old = preview.Image;
            preview.Image = copy;
            old?.Dispose();
        }

        preview.Disposed += (_, _) =>
        {
            preview.Image?.Dispose();
            preview.Image = null;
        };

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
                try
                {
                    LoadPreview(profile.SkinPath);
                    skinStatus.Text = "Локальный скин загружен для «" + profile.Username + "».";
                }
                catch (Exception ex)
                {
                    ClearPreview();
                    skinStatus.Text = "Не удалось открыть сохранённый скин: " + ex.Message;
                }
            }
            else
            {
                ClearPreview();
                skinStatus.Text = string.IsNullOrWhiteSpace(profile.SkinPath)
                    ? "Для этого профиля локальный скин ещё не выбран."
                    : "Файл скина не найден. Выбери PNG заново.";
            }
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

        void LayoutAccountCards()
        {
            var width = Math.Max(620, p.ClientSize.Width - 48);
            profileCard.Width = width;
            skinCard.Width = width;

            var cardWidth = profileCard.ClientSize.Width;
            var actionX = cardWidth - 138;
            var listWidth = Math.Clamp((cardWidth - 80) * 43 / 100, 230, 330);
            profileList.SetBounds(18, 48, listWidth, 130);

            var detailsX = profileList.Right + 22;
            var detailsWidth = Math.Max(160, actionX - detailsX - 12);
            profileName.SetBounds(detailsX, 48, detailsWidth, 36);
            uuidLabel.SetBounds(detailsX, 105, detailsWidth, 54);
            addProfile.Location = new Point(actionX, 47);
            renameProfile.Location = new Point(actionX, 91);
            deleteProfile.Location = new Point(actionX, 135);

            skinStatus.SetBounds(260, 55, Math.Max(180, skinCard.ClientSize.Width - 290), 70);
            info.SetBounds(24, 645, Math.Max(520, width - 48), 90);
        }

        p.Resize += (_, _) => LayoutAccountCards();
        LayoutAccountCards();
        return p;
    }

TabPage ServersPage()
    {
        var p = new TabPage("Сервера")
        {
            BackColor = Color.FromArgb(13, 15, 25),
            Padding = new Padding(24),
            AutoScroll = true
        };
        p.Controls.Add(new Label
        {
            Text = "СЕРВЕРА",
            AutoSize = true,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 25, FontStyle.Bold),
            Location = new Point(24, 18)
        });
        p.Controls.Add(new Label
        {
            Text = "Избранное, проверка доступности и быстрый запуск.",
            AutoSize = true,
            ForeColor = Color.FromArgb(151, 161, 183),
            Location = new Point(27, 62)
        });

        var serverCard = ModernCard(900, 490, "ИЗБРАННЫЕ СЕРВЕРЫ", Color.FromArgb(22, 27, 42));
        serverCard.Location = new Point(24, 102);
        serverCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        var address = new TextBox
        {
            PlaceholderText = "play.example.net:25565",
            Location = new Point(18, 48),
            Width = 620,
            Height = 38
        };
        var add = ModernButton("+ Добавить", 150, 38);
        add.Location = new Point(650, 48);
        var list = new ListBox
        {
            Location = new Point(18, 100),
            Size = new Size(864, 250),
            BackColor = Color.FromArgb(16, 21, 33),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.None,
            Font = new Font("Segoe UI", 10),
            IntegralHeight = false
        };
        foreach (var server in settings.FavoriteServers) list.Items.Add(server);

        var statusLabel = new Label
        {
            Text = "Выбери сервер и нажми «Проверить».",
            AutoSize = false,
            Size = new Size(864, 40),
            Location = new Point(18, 358),
            ForeColor = Color.FromArgb(165, 177, 199),
            Font = new Font("Segoe UI", 9)
        };
        var ping = ModernButton("Проверить сервер", 175, 40);
        ping.Location = new Point(18, 420);
        var launch = ModernButton("Запустить Minecraft", 205, 40);
        launch.Image = CreateShellIconBitmap("play", Color.White, 18);
        launch.ImageAlign = ContentAlignment.MiddleLeft;
        launch.TextImageRelation = TextImageRelation.ImageBeforeText;
        launch.Padding = new Padding(12, 0, 8, 0);
        launch.Location = new Point(205, 420);
        var remove = ModernButton("Удалить выбранный", 185, 40);
        remove.BackColor = Color.FromArgb(42, 46, 62);
        remove.Location = new Point(423, 420);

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

        add.Click += (_, _) =>
        {
            try
            {
                var value = address.Text.Trim();
                _ = ParseAddress(value);
                if (!list.Items.Cast<string>().Contains(value, StringComparer.OrdinalIgnoreCase)) list.Items.Add(value);
                address.Clear();
                SaveServers();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Адрес сервера", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };

        ping.Click += async (_, _) =>
        {
            if (list.SelectedItem is not string value) return;
            try
            {
                var (host, port) = ParseAddress(value);
                statusLabel.Text = "Проверяю " + host + ":" + port + "…";
                var result = await QueryMinecraftServerAsync(host, port);
                statusLabel.Text = result;
            }
            catch (Exception ex)
            {
                statusLabel.Text = "Сервер недоступен: " + ex.Message;
            }
        };

        launch.Click += async (_, _) =>
        {
            if (list.SelectedItem is not string value) return;
            try
            {
                var (host, port) = ParseAddress(value);
                var selectedVersion = version.SelectedItem?.ToString() ?? settings.LastVersion;
                if (string.IsNullOrWhiteSpace(selectedVersion))
                    throw new InvalidOperationException("Сначала выбери версию Minecraft.");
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
            catch (Exception ex)
            {
                Fail("Не удалось запустить сервер", ex);
            }
            finally
            {
                SetBusy(false);
            }
        };

        remove.Click += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
            {
                list.Items.RemoveAt(list.SelectedIndex);
                SaveServers();
                statusLabel.Text = "Сервер удалён из избранного.";
            }
        };

        serverCard.Controls.AddRange(new Control[] { address, add, list, statusLabel, ping, launch, remove });

        void LayoutServers()
        {
            var width = Math.Max(620, p.ClientSize.Width - 48);
            serverCard.Width = width;
            var innerWidth = Math.Max(300, serverCard.ClientSize.Width - 36);
            address.Width = Math.Max(180, innerWidth - add.Width - 12);
            add.Location = new Point(serverCard.ClientSize.Width - add.Width - 18, 48);
            list.SetBounds(18, 100, innerWidth, 250);
            statusLabel.SetBounds(18, 358, innerWidth, 40);

            var compact = innerWidth < 650;
            ping.Width = compact ? 145 : 175;
            launch.Width = compact ? 165 : 205;
            remove.Width = compact ? 150 : 185;
            ping.Location = new Point(18, 420);
            launch.Location = new Point(ping.Right + 10, 420);
            remove.Location = new Point(Math.Max(18, serverCard.ClientSize.Width - remove.Width - 18), 420);
        }

        p.Controls.Add(serverCard);
        p.Resize += (_, _) => LayoutServers();
        LayoutServers();
        return p;
    }

TabPage DiagnosticsPage()
    {
        var p = new TabPage("Исправление")
        {
            BackColor = Color.FromArgb(13, 15, 25),
            Padding = new Padding(24),
            AutoScroll = true
        };
        p.Controls.Add(new Label
        {
            Text = "ПРОВЕРКА И АВТОИСПРАВЛЕНИЕ",
            Font = new Font("Segoe UI Semibold", 24, FontStyle.Bold),
            AutoSize = true,
            ForeColor = Color.White,
            Location = new Point(24, 18)
        });
        p.Controls.Add(new Label
        {
            Text = "Проверяются папка игры, доступ на запись, память, Java и файлы выбранной версии. Ошибки не замалчиваются: подробности попадают в журнал NovaCraft.",
            AutoSize = false,
            Size = new Size(890, 58),
            ForeColor = Color.FromArgb(160, 172, 193),
            Location = new Point(27, 62)
        });

        var diagnosticsCard = ModernCard(900, 310, "СОСТОЯНИЕ ПРОВЕРКИ", Color.FromArgb(22, 27, 42));
        diagnosticsCard.Location = new Point(24, 140);
        diagnosticsCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        var resultSurface = new PremiumSurfacePanel
        {
            Location = new Point(18, 48),
            Size = new Size(864, 125),
            BackColor = Color.FromArgb(16, 21, 33),
            TopColor = Color.FromArgb(19, 26, 42),
            BottomColor = Color.FromArgb(16, 21, 33),
            OutlineColor = Color.FromArgb(48, 63, 91),
            CornerRadius = 12,
            Padding = new Padding(12)
        };
        var result = new Label
        {
            Text = "Проверка ещё не запускалась.",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(202, 213, 232),
            Font = new Font("Segoe UI", 9.2f),
            AutoEllipsis = true
        };
        resultSurface.Controls.Add(result);

        var repair = ModernButton("Проверить и исправить", 220, 44);
        repair.Click += async (_, _) => await RunAutoRepairAsync(result);

        var java = ModernButton("Проверить Java", 160, 44);
        java.Click += async (_, _) => result.Text = await CheckJavaAsync();

        var copy = ModernButton("Скопировать отчёт", 190, 44);
        copy.BackColor = Color.FromArgb(42, 46, 62);
        copy.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(log.Text)) Clipboard.SetText(log.Text);
            status.Text = "Технический отчёт скопирован";
        };

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 112,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoScroll = false,
            Padding = new Padding(18, 8, 8, 2),
            Margin = Padding.Empty,
            BackColor = Color.Transparent
        };
        repair.Margin = new Padding(0, 0, 10, 8);
        java.Margin = new Padding(0, 0, 10, 8);
        copy.Margin = new Padding(0, 0, 10, 8);
        actions.Controls.AddRange(new Control[] { repair, java, copy });

        void LayoutDiagnostics()
        {
            var width = Math.Max(620, p.ClientSize.Width - 48);
            diagnosticsCard.Width = width;
            resultSurface.Width = Math.Max(300, diagnosticsCard.ClientSize.Width - 36);
        }

        diagnosticsCard.Controls.Add(resultSurface);
        diagnosticsCard.Controls.Add(actions);
        p.Controls.Add(diagnosticsCard);
        p.Resize += (_, _) => LayoutDiagnostics();
        LayoutDiagnostics();
        return p;
    }
}
