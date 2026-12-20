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

        var pageHeader = CreatePremiumPageHeader(
            "Профили и скины",
            "Офлайн-профили с постоянным UUID и локальными скинами.",
            "profile");
        pageHeader.Location = new Point(24, 8);
        pageHeader.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        p.Controls.Add(pageHeader);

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

        var renderingProfiles = false;

        void RenderProfiles()
        {
            EnsureProfiles();
            renderingProfiles = true;
            try
            {
                profileList.BeginUpdate();
                profileList.Items.Clear();
                foreach (var profile in settings.OfflineProfiles)
                    profileList.Items.Add(profile.Username + "  ·  " + profile.Uuid[..8]);
                var activeIndex = settings.OfflineProfiles.FindIndex(x => x.Id == settings.ActiveProfileId);
                profileList.SelectedIndex = Math.Max(0, activeIndex);
            }
            finally
            {
                profileList.EndUpdate();
                renderingProfiles = false;
            }

            SelectProfile(updateActiveBuild: false);
            SettingsService.Save(settings);
        }

        void SelectProfile(bool updateActiveBuild = true)
        {
            if (profileList.SelectedIndex < 0 || profileList.SelectedIndex >= settings.OfflineProfiles.Count) return;
            var profile = settings.OfflineProfiles[profileList.SelectedIndex];
            settings.ActiveProfileId = profile.Id;
            settings.Username = profile.Username;
            username.Text = profile.Username;
            uuidLabel.Text = "Постоянный UUID:\n" + profile.Uuid + "\nСмена ника не создаёт новый профиль автоматически.";
            RefreshShellProfileSummary();

            if (updateActiveBuild && !string.IsNullOrWhiteSpace(settings.ActiveBuildId))
            {
                try
                {
                    var store = new BuildProfileStore(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "NovaCraft", "builds.json"));
                    var builds = store.Load().ToList();
                    var activeBuild = builds.FirstOrDefault(build =>
                        string.Equals(build.Id, settings.ActiveBuildId, StringComparison.OrdinalIgnoreCase));
                    if (activeBuild is not null)
                    {
                        activeBuild.AccountProfileId = profile.Id;
                        activeBuild.AccountProfileInitialized = true;
                        store.Save(builds);
                    }
                }
                catch (Exception ex)
                {
                    WriteLog("Не удалось сохранить аккаунт выбранной сборки: " + ex);
                    status.Text = "Профиль выбран, но привязку к сборке не удалось сохранить.";
                }
            }

            SettingsService.Save(settings);
        }

        profileList.SelectedIndexChanged += (_, _) =>
        {
            if (!renderingProfiles)
                SelectProfile();
        };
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

        var appRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft");
        var skinLibraryStore = new SkinLibraryStore(appRoot);
        List<SkinLibraryEntry> libraryEntries = new();

        var skinCard = ModernCard(860, 305, "СКИН ПРОФИЛЯ · JAVA EDITION", Color.FromArgb(22, 25, 39));
        skinCard.Location = new Point(24, 320);
        skinCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        var preview = new MinecraftSkinPreviewControl
        {
            Location = new Point(18, 42),
            Size = new Size(220, 245),
            AccessibleName = "Интерактивный 3D-просмотр скина Minecraft"
        };
        var skinStatus = new Label
        {
            Location = new Point(260, 48),
            Size = new Size(560, 48),
            ForeColor = Color.FromArgb(175, 185, 205),
            Text = "Скин можно скачать по публичному Java-нику Mojang или импортировать PNG 64×64 / 64×32."
        };
        var skinLookupName = new TextBox
        {
            PlaceholderText = "Публичный Java-ник, например Steve",
            Location = new Point(260, 106),
            Width = 350,
            Height = 34
        };
        var downloadByNick = ModernButton("Скачать по нику", 180, 36);
        downloadByNick.Location = new Point(620, 104);
        var choose = ModernButton("Импорт PNG…", 160, 38);
        choose.Location = new Point(260, 158);
        var bridge = ModernButton("Установить Skin Bridge", 210, 38);
        bridge.Location = new Point(430, 158);
        var model = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(260, 215),
            Width = 190,
            Height = 36
        };
        model.Items.AddRange(new object[] { "Classic · 4px", "Slim · 3px" });
        model.SelectedIndex = 0;
        var openFolder = ModernButton("Папка Skin Bridge", 190, 36);
        openFolder.Location = new Point(470, 213);

        void ClearPreview() => preview.ClearSkin();

        void LoadPreview(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is < 1 or > 2_000_000)
                throw new InvalidDataException("Файл скина отсутствует или превышает 2 МБ.");

            var bytes = File.ReadAllBytes(path);
            MinecraftSkinService.ValidateSkinPng(bytes);
            using var stream = new MemoryStream(bytes, writable: false);
            using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            preview.SetSkin(image, model.SelectedIndex == 1);
        }

        string GetSkinDestination(OfflineProfile profile)
        {
            var folder = Path.Combine(appRoot, "skins");
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, profile.Id + ".png");
        }

        var libraryCard = ModernCard(860, 210, "БИБЛИОТЕКА СКИНОВ", Color.FromArgb(22, 25, 39));
        libraryCard.Location = new Point(24, 645);
        libraryCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        var libraryList = new ListBox
        {
            Location = new Point(18, 48),
            Size = new Size(360, 140),
            BackColor = Color.FromArgb(16, 21, 33),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.None,
            Font = new Font("Segoe UI", 9f),
            IntegralHeight = false
        };
        var libraryCount = new Label
        {
            Text = "0 / 500",
            AutoSize = true,
            Location = new Point(18, 190),
            ForeColor = Color.FromArgb(145, 164, 194),
            Font = new Font("Segoe UI", 8f)
        };
        var saveLibrarySkin = ModernButton("Сохранить текущий", 185, 36);
        saveLibrarySkin.Location = new Point(400, 48);
        var applyLibrarySkin = ModernButton("Применить к профилю", 205, 36);
        applyLibrarySkin.Location = new Point(400, 94);
        var deleteLibrarySkin = ModernButton("Удалить из библиотеки", 205, 36);
        deleteLibrarySkin.Location = new Point(400, 140);
        deleteLibrarySkin.BackColor = Color.FromArgb(42, 46, 62);

        void RefreshSkinLibrary()
        {
            libraryEntries = skinLibraryStore.Load().ToList();
            libraryList.Items.Clear();
            foreach (var entry in libraryEntries)
            {
                var source = string.IsNullOrWhiteSpace(entry.SourceUsername)
                    ? "локальный"
                    : entry.SourceUsername;
                libraryList.Items.Add(entry.Name + "  ·  " + (entry.Slim ? "Slim" : "Classic") + "  ·  " + source);
            }

            libraryCount.Text = libraryEntries.Count + " / 500";
            var selected = libraryEntries.FindIndex(entry =>
                profileList.SelectedIndex >= 0 &&
                string.Equals(
                    entry.Sha256,
                    HashFileOrEmpty(settings.OfflineProfiles[profileList.SelectedIndex].SkinPath),
                    StringComparison.OrdinalIgnoreCase));
            libraryList.SelectedIndex = selected;
            applyLibrarySkin.Enabled = libraryEntries.Count > 0;
            deleteLibrarySkin.Enabled = libraryEntries.Count > 0;
        }

        static string HashFileOrEmpty(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return string.Empty;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return string.Empty;
            }
        }

        void SaveCurrentSkinToLibrary()
        {
            if (profileList.SelectedIndex < 0)
                return;
            var profile = settings.OfflineProfiles[profileList.SelectedIndex];
            if (string.IsNullOrWhiteSpace(profile.SkinPath) || !File.Exists(profile.SkinPath))
            {
                MessageBox.Show(this, "Сначала скачай скин или импортируй PNG для выбранного профиля.",
                    "Библиотека скинов", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var label = profile.Username + " · " + DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            var entry = skinLibraryStore.Add(profile.SkinPath, label, profile.Slim, profile.Username);
            RefreshSkinLibrary();
            skinStatus.Text = "Скин добавлен в библиотеку: " + entry.Name;
            status.Text = "Библиотека скинов обновлена";
        }

        EnsureProfiles();
        RenderProfiles();

        choose.Click += (_, _) =>
        {
            if (profileList.SelectedIndex < 0) return;
            using var dialog = new OpenFileDialog
            {
                Title = "Выбери PNG-скин Minecraft Java",
                Filter = "Minecraft skin (*.png)|*.png",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            try
            {
                var profile = settings.OfflineProfiles[profileList.SelectedIndex];
                var sourceInfo = new FileInfo(dialog.FileName);
                if (!sourceInfo.Exists || sourceInfo.Length is < 1 or > 2_000_000)
                    throw new InvalidDataException("PNG должен занимать от 1 байта до 2 МБ.");
                var bytes = File.ReadAllBytes(dialog.FileName);
                MinecraftSkinService.ValidateSkinPng(bytes);
                var destination = GetSkinDestination(profile);
                MinecraftSkinService.SavePngAtomically(bytes, destination);

                profile.SkinPath = destination;
                profile.Slim = model.SelectedIndex == 1;
                settings.ActiveProfileId = profile.Id;
                settings.Username = profile.Username;
                SettingsService.Save(settings);
                LoadPreview(destination);
                RefreshSkinLibrary();
                skinStatus.Text = "PNG установлен для «" + profile.Username + "». " +
                                  (profile.Slim ? "Модель Slim." : "Модель Classic.");
                status.Text = "Локальный скин сохранён";
            }
            catch (Exception ex)
            {
                Fail("Не удалось импортировать скин", ex);
            }
        };

        downloadByNick.Click += async (_, _) =>
        {
            if (profileList.SelectedIndex < 0)
                return;
            var requestedName = skinLookupName.Text.Trim();
            if (!MinecraftSkinService.IsValidUsername(requestedName))
            {
                MessageBox.Show(
                    this,
                    "Введи Java-ник из 3–16 латинских букв, цифр или подчёркиваний.",
                    "Поиск скина",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            downloadByNick.Enabled = false;
            choose.Enabled = false;
            try
            {
                skinStatus.Text = "Запрашиваю публичный профиль Mojang…";
                var downloaded = await MinecraftSkinService.DownloadByUsernameAsync(http, requestedName);
                var profile = settings.OfflineProfiles[profileList.SelectedIndex];
                var destination = GetSkinDestination(profile);

                MinecraftSkinService.SavePngAtomically(downloaded.PngBytes, destination);
                profile.SkinPath = destination;
                profile.Slim = downloaded.Slim;
                settings.ActiveProfileId = profile.Id;
                settings.Username = profile.Username;
                SettingsService.Save(settings);

                model.SelectedIndex = downloaded.Slim ? 1 : 0;
                LoadPreview(destination);
                var libraryName = downloaded.ProfileName + " · Mojang";
                skinLibraryStore.Add(downloaded.PngBytes, libraryName, downloaded.Slim, downloaded.ProfileName);
                RefreshSkinLibrary();

                skinStatus.Text = "Скин публичного профиля «" + downloaded.ProfileName +
                                  "» скачан и привязан к «" + profile.Username + "». " +
                                  (downloaded.Slim ? "Модель Slim · 3px." : "Модель Classic · 4px.");
                status.Text = "Скин получен с официального Texture Server";
            }
            catch (KeyNotFoundException ex)
            {
                skinStatus.Text = ex.Message;
                MessageBox.Show(this, ex.Message, "Публичный скин не найден",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                skinStatus.Text = "Не удалось скачать скин: " + ex.Message;
                Fail("Не удалось скачать публичный скин", ex);
            }
            finally
            {
                downloadByNick.Enabled = true;
                choose.Enabled = true;
            }
        };

        model.SelectedIndexChanged += (_, _) =>
        {
            if (profileList.SelectedIndex < 0) return;
            var profile = settings.OfflineProfiles[profileList.SelectedIndex];
            profile.Slim = model.SelectedIndex == 1;
            preview.SetSlim(profile.Slim);
            SettingsService.Save(settings);
        };

        bridge.Click += async (_, _) => await InstallCustomSkinLoaderAsync(skinStatus);
        openFolder.Click += (_, _) =>
        {
            try
            {
                var skinDirectory = Path.Combine(settings.GameDirectory, "CustomSkinLoader", "LocalSkin", "skins");
                Directory.CreateDirectory(skinDirectory);
                var explorer = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                explorer.ArgumentList.Add(Path.GetFullPath(skinDirectory));
                Process.Start(explorer);
            }
            catch (Exception ex)
            {
                Fail("Не удалось открыть папку Skin Bridge", ex);
            }
        };

        profileList.SelectedIndexChanged += (_, _) =>
        {
            if (profileList.SelectedIndex < 0) return;
            var profile = settings.OfflineProfiles[profileList.SelectedIndex];
            skinLookupName.Text = profile.Username;
            model.SelectedIndex = profile.Slim ? 1 : 0;
            if (!string.IsNullOrWhiteSpace(profile.SkinPath) && File.Exists(profile.SkinPath))
            {
                try
                {
                    LoadPreview(profile.SkinPath);
                    skinStatus.Text = "Скин загружен для «" + profile.Username + "». Перетащи модель, чтобы повернуть.";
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
                    ? "Для этого профиля скин ещё не выбран. Можно скачать его по нику или импортировать PNG."
                    : "Файл скина не найден. Выбери PNG заново.";
            }

            try { RefreshSkinLibrary(); }
            catch (Exception ex)
            {
                libraryEntries.Clear();
                libraryList.Items.Clear();
                libraryCount.Text = "Ошибка";
                skinStatus.Text += Environment.NewLine + "Библиотека: " + ex.Message;
            }
        };


        saveLibrarySkin.Click += (_, _) =>
        {
            try { SaveCurrentSkinToLibrary(); }
            catch (Exception ex) { Fail("Не удалось сохранить скин в библиотеку", ex); }
        };

        applyLibrarySkin.Click += (_, _) =>
        {
            if (profileList.SelectedIndex < 0 ||
                libraryList.SelectedIndex < 0 ||
                libraryList.SelectedIndex >= libraryEntries.Count)
                return;

            try
            {
                var profile = settings.OfflineProfiles[profileList.SelectedIndex];
                var entry = libraryEntries[libraryList.SelectedIndex];
                var destination = GetSkinDestination(profile);
                var applied = skinLibraryStore.Apply(entry.Id, destination);
                profile.SkinPath = destination;
                profile.Slim = applied.Slim;
                settings.ActiveProfileId = profile.Id;
                settings.Username = profile.Username;
                SettingsService.Save(settings);
                model.SelectedIndex = applied.Slim ? 1 : 0;
                LoadPreview(destination);
                skinStatus.Text = "Применён скин «" + applied.Name + "» к профилю «" + profile.Username + "».";
                status.Text = "Скин из библиотеки применён";
                RefreshSkinLibrary();
            }
            catch (Exception ex) { Fail("Не удалось применить скин из библиотеки", ex); }
        };

        deleteLibrarySkin.Click += (_, _) =>
        {
            if (libraryList.SelectedIndex < 0 || libraryList.SelectedIndex >= libraryEntries.Count)
                return;
            var entry = libraryEntries[libraryList.SelectedIndex];
            if (MessageBox.Show(
                    this,
                    "Удалить «" + entry.Name + "» из библиотеки? Активные копии скина в профилях останутся.",
                    "Удаление скина",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            try
            {
                skinLibraryStore.Delete(entry.Id);
                RefreshSkinLibrary();
                skinStatus.Text = "Скин удалён из библиотеки. Активные копии профилей не затронуты.";
            }
            catch (Exception ex) { Fail("Не удалось удалить скин из библиотеки", ex); }
        };

        libraryList.SelectedIndexChanged += (_, _) =>
        {
            applyLibrarySkin.Enabled = libraryList.SelectedIndex >= 0;
            deleteLibrarySkin.Enabled = libraryList.SelectedIndex >= 0;
        };

        var info = new Label
        {
            Text = "Публичные скины скачиваются по нику через Mojang Session Server и textures.minecraft.net. Для показа локального PNG в игре нужен CustomSkinLoader в конкретной сборке. Другие игроки увидят этот локальный скин только при поддержке CustomSkinLoader на их стороне. Загрузка скина по нику не меняет скин владельца аккаунта.",
            AutoSize = false,
            Size = new Size(850, 72),
            Location = new Point(24, 870),
            ForeColor = Color.FromArgb(145, 155, 178)
        };

        skinCard.Controls.AddRange(new Control[]
        {
            preview, skinStatus, skinLookupName, downloadByNick,
            choose, bridge, model, openFolder
        });
        libraryCard.Controls.AddRange(new Control[]
        {
            libraryList, libraryCount, saveLibrarySkin, applyLibrarySkin, deleteLibrarySkin
        });
        p.Controls.Add(skinCard);
        p.Controls.Add(libraryCard);
        p.Controls.Add(info);

        profileList.SelectedIndex = settings.OfflineProfiles.FindIndex(profile =>
            string.Equals(profile.Id, settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        if (profileList.SelectedIndex >= 0)
        {
            var active = settings.OfflineProfiles[profileList.SelectedIndex];
            skinLookupName.Text = active.Username;
            model.SelectedIndex = active.Slim ? 1 : 0;
            if (!string.IsNullOrWhiteSpace(active.SkinPath) && File.Exists(active.SkinPath))
            {
                try { LoadPreview(active.SkinPath); }
                catch (Exception ex) { skinStatus.Text = "Не удалось открыть скин профиля: " + ex.Message; }
            }
        }
        try { RefreshSkinLibrary(); }
        catch (Exception ex)
        {
            libraryCount.Text = "Ошибка";
            skinStatus.Text = "Не удалось прочитать библиотеку скинов: " + ex.Message;
        }

        void LayoutAccountCards()
        {
            var width = Math.Max(620, p.ClientSize.Width - 48);
            pageHeader.Width = width;
            profileCard.Width = width;
            skinCard.Width = width;
            libraryCard.Width = width;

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

            var skinWidth = skinCard.ClientSize.Width;
            preview.SetBounds(18, 42, 220, 245);
            skinStatus.SetBounds(260, 48, Math.Max(180, skinWidth - 282), 48);
            skinLookupName.SetBounds(260, 106, Math.Max(170, skinWidth - 470), 34);
            downloadByNick.Location = new Point(skinWidth - 198, 104);
            choose.Location = new Point(260, 158);
            bridge.Location = new Point(430, 158);
            model.SetBounds(260, 215, 190, 34);
            openFolder.Location = new Point(470, 213);

            var libraryWidth = libraryCard.ClientSize.Width;
            var buttonX = Math.Max(390, libraryWidth - 238);
            libraryList.SetBounds(18, 48, Math.Max(220, buttonX - 34), 135);
            libraryCount.Location = new Point(18, 188);
            saveLibrarySkin.Location = new Point(buttonX, 48);
            applyLibrarySkin.Location = new Point(buttonX, 94);
            deleteLibrarySkin.Location = new Point(buttonX, 140);
            info.SetBounds(24, 870, Math.Max(520, width - 48), 72);
        }

        refreshAccountProfileSelection = () =>
        {
            EnsureProfiles();
            var activeIndex = settings.OfflineProfiles.FindIndex(profile =>
                string.Equals(profile.Id, settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
            if (activeIndex < 0 && settings.OfflineProfiles.Count > 0)
                activeIndex = 0;

            renderingProfiles = true;
            try
            {
                if (profileList.SelectedIndex != activeIndex)
                    profileList.SelectedIndex = activeIndex;
            }
            finally
            {
                renderingProfiles = false;
            }

            // The skin-preview listener has already reacted to SelectedIndexChanged.
            // Refresh the profile labels without writing the selection back to a build.
            SelectProfile(updateActiveBuild: false);
        };

        var elyCard = ModernCard(860, 150, "ELY.BY · ВХОД", Color.FromArgb(22, 25, 39));
        elyCard.Location = new Point(24, 871);
        elyCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        var elyStatus = new Label { AutoSize = false, Location = new Point(18, 48), Size = new Size(600, 48), ForeColor = Color.FromArgb(156, 168, 191) };
        var elyLogin = ModernButton("Войти в Ely.by", 180, 38);
        elyLogin.Location = new Point(18, 100);
        var elyLogout = ModernButton("Выйти", 120, 38);
        elyLogout.Location = new Point(210, 100);
        elyLogout.BackColor = Color.FromArgb(42, 46, 62);
        elyCard.Controls.AddRange(new Control[] { elyStatus, elyLogin, elyLogout });
        p.Controls.Add(elyCard);

        void RefreshElyStatus()
        {
            try
            {
                var store = new ElySessionStore();
                var session = store.HasSession ? store.Read() : null;
                if (session is null)
                {
                    elyStatus.Text = "Не выполнен вход. Нужен только для серверов, которые поддерживают Ely.by. Пароль не сохраняется.";
                    elyLogout.Enabled = false;
                    return;
                }
                elyStatus.Text = "Вход выполнен: " + (session.SelectedProfile?.Name ?? "профиль не выбран") + ". Токены сохранены под вашей учётной записью Windows.";
                elyLogout.Enabled = true;
            }
            catch (Exception ex)
            {
                WriteLog("Сессия Ely.by не прочитана: " + ex.Message);
                elyStatus.Text = "Сохранённая сессия Ely.by повреждена. Войдите заново.";
                elyLogout.Enabled = true;
            }
        }

        elyLogin.Click += (_, _) =>
        {
            try
            {
                var store = new ElySessionStore();
                var previous = store.HasSession ? store.Read() : null;
                var clientToken = previous?.ClientToken ?? Guid.NewGuid().ToString("N");
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                using var dialog = new ElyByLoginDialog(new ElyByAuthClient(http), clientToken);
                if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Session is not null)
                {
                    store.Save(dialog.Session);
                    RefreshElyStatus();
                }
            }
            catch (Exception ex)
            {
                WriteLog("Вход в Ely.by не выполнен: " + ex);
                MessageBox.Show("Не удалось выполнить вход в Ely.by. Подробности записаны в журнал.", "Ely.by", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };

        elyLogout.Click += async (_, _) =>
        {
            var store = new ElySessionStore();
            string? serverNote = null;
            try
            {
                var session = store.HasSession ? store.Read() : null;
                if (session is not null)
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                    try
                    {
                        await new ElyByAuthClient(http).InvalidateAsync(session);
                    }
                    catch (Exception ex)
                    {
                        WriteLog("Ely.by не отозвал сессию: " + ex.Message);
                        serverNote = "Локально вы вышли, но Ely.by не подтвердил отзыв сессии. Проверьте позже или смените пароль на сайте.";
                    }
                }
                store.Delete();
                RefreshElyStatus();
                if (serverNote is not null) elyStatus.Text = serverNote;
            }
            catch (Exception ex)
            {
                WriteLog("Не удалось удалить сессию Ely.by: " + ex.Message);
                MessageBox.Show("Не удалось удалить сохранённую сессию Ely.by.", "Ely.by", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };

        p.Resize += (_, _) => elyCard.Width = Math.Max(620, p.ClientSize.Width - 48);
        elyCard.Width = Math.Max(620, p.ClientSize.Width - 48);
        RefreshElyStatus();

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
        var pageHeader = CreatePremiumPageHeader(
            "Сервера",
            "Избранное, проверка доступности и быстрый запуск Minecraft.",
            "server");
        pageHeader.Location = new Point(24, 8);
        pageHeader.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        p.Controls.Add(pageHeader);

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
            pageHeader.Width = width;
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
        var pageHeader = CreatePremiumPageHeader(
            "Проверка и автоисправление",
            "Папка игры, доступ на запись, память, Java и целостность файлов Minecraft.",
            "diagnostics");
        pageHeader.Location = new Point(24, 8);
        pageHeader.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        p.Controls.Add(pageHeader);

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
            pageHeader.Width = width;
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
