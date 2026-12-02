using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.IO.Compression;
using System.Diagnostics;
using CmlLib.Core;
using CmlLib.Core.FileExtractors;
using CmlLib.Core.Files;
using CmlLib.Core.Version;
using CmlLib.Core.VersionLoader;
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

string? FindOfflineVersionId(string vanillaVersion)
    {
        var loader = LoaderIds.Normalize(settings.ModLoader);
        if (loader == "vanilla")
            return HasLocalVersionMetadata(vanillaVersion, expectedParent: null)
                ? vanillaVersion
                : null;

        var storedLoaderVersion = GetActiveBuildLoaderVersion(vanillaVersion, loader);
        if (!string.IsNullOrWhiteSpace(storedLoaderVersion))
        {
            var storedId = loader switch
            {
                "fabric" => $"fabric-loader-{storedLoaderVersion}-{vanillaVersion}",
                "quilt" => $"quilt-loader-{storedLoaderVersion}-{vanillaVersion}",
                "forge" => $"{vanillaVersion}-forge-{storedLoaderVersion}",
                "neoforge" => $"{vanillaVersion}-neoforge-{storedLoaderVersion}",
                _ => null
            };

            if (storedId is not null && HasLocalVersionMetadata(storedId, vanillaVersion))
                return storedId;
        }

        var versionsDirectory = GetMinecraftPath().Versions;
        if (!Directory.Exists(versionsDirectory))
            return null;

        var prefix = loader switch
        {
            "fabric" => "fabric-loader-",
            "quilt" => "quilt-loader-",
            "forge" => vanillaVersion + "-forge-",
            "neoforge" => vanillaVersion + "-neoforge-",
            _ => null
        };
        if (prefix is null)
            return null;

        var matches = new List<string>();
        foreach (var directory in Directory.EnumerateDirectories(versionsDirectory))
        {
            var versionId = Path.GetFileName(directory);
            if (!versionId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (HasLocalVersionMetadata(versionId, vanillaVersion))
                matches.Add(versionId);
            if (matches.Count > 1)
                return null;
        }

        return matches.Count == 1 ? matches[0] : null;
    }

    bool HasLocalVersionMetadata(string versionId, string? expectedParent)
    {
        if (string.IsNullOrWhiteSpace(versionId) ||
            versionId.Length > 128 ||
            !string.Equals(Path.GetFileName(versionId), versionId, StringComparison.Ordinal))
            return false;

        try
        {
            var jsonPath = Path.Combine(
                GetMinecraftPath().Versions, versionId, versionId + ".json");
            var info = new FileInfo(jsonPath);
            if (!info.Exists || info.Length is <= 0 or > 2 * 1024 * 1024)
                return false;

            using var stream = new FileStream(
                jsonPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (!root.TryGetProperty("id", out var idElement) ||
                !string.Equals(idElement.GetString(), versionId, StringComparison.Ordinal))
                return false;

            if (expectedParent is not null)
            {
                if (!root.TryGetProperty("inheritsFrom", out var parentElement) ||
                    !string.Equals(parentElement.GetString(), expectedParent, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            WriteLog("Локальный профиль версии " + versionId + " пропущен: " + ex.Message);
            return false;
        }
    }

    async Task<Process> BuildExistingOfflineProcessAsync(string versionId)
    {
        var gamePath = GetMinecraftPath();
        var parameters = MinecraftLauncherParameters.CreateDefault(gamePath, http);
        var rules = parameters.RulesEvaluator
            ?? throw new InvalidOperationException("CmlLib не создал проверку правил платформы.");
        var javaResolver = parameters.JavaPathResolver
            ?? throw new InvalidOperationException("CmlLib не создал поиск Java.");

        // Do not request the Java runtime manifest in offline mode. An existing Java binary
        // is checked directly below; installing a missing runtime requires the online path.
        var extractors = DefaultFileExtractors.CreateDefault(http, rules, javaResolver);
        extractors.Java = null;
        parameters.FileExtractors = extractors.ToExtractorCollection();
        parameters.VersionLoader = new LocalJsonVersionLoader(gamePath);

        var localLauncher = new MinecraftLauncher(parameters);
        var versions = await localLauncher.GetAllVersionsAsync();
        if (!versions.Contains(versionId))
            throw new InvalidOperationException("Локальный JSON версии " + versionId + " не найден.");

        var localVersion = await localLauncher.GetVersionAsync(versionId);
        var versionChain = localVersion.EnumerateToParent().ToArray();

        // AssetFileExtractor downloads a missing/broken asset index. Check it first so
        // an offline attempt never makes that network request.
        foreach (var part in versionChain)
        {
            var assetIndex = part.AssetIndex;
            if (string.IsNullOrWhiteSpace(assetIndex?.Id))
                continue;

            var indexFile = gamePath.GetIndexFilePath(assetIndex.Id);
            var indexValidation = await OfflineGameFilesValidator.ValidateAsync(
                new[]
                {
                    new GameFile("asset-index-" + assetIndex.Id)
                    {
                        Path = indexFile,
                        Hash = assetIndex.GetSha1(),
                        Size = assetIndex.Size
                    }
                },
                new[]
                {
                    settings.GameDirectory,
                    gamePath.Library,
                    gamePath.Versions,
                    gamePath.Assets,
                    gamePath.Runtime
                });

            if (!indexValidation.CanLaunch)
                throw new InvalidDataException(
                    "Индекс ресурсов Minecraft отсутствует или повреждён: " +
                    string.Join("; ", indexValidation.Issues.Select(issue => issue.Reason)));
        }

        var requiredFiles = new List<GameFile>();
        foreach (var part in versionChain)
        {
            var files = await localLauncher.ExtractFiles(part);
            requiredFiles.AddRange(files);
        }

        var validation = await OfflineGameFilesValidator.ValidateAsync(
            requiredFiles,
            new[]
            {
                settings.GameDirectory,
                gamePath.Library,
                gamePath.Versions,
                gamePath.Assets,
                gamePath.Runtime
            });
        if (!validation.CanLaunch)
        {
            var details = string.Join(
                Environment.NewLine,
                validation.Issues.Take(8).Select(issue => issue.FileName + ": " + issue.Reason));
            throw new InvalidDataException(
                "Установленная версия неполная или повреждена. " +
                "Для офлайн-запуска должны быть на месте все клиентские JAR, библиотеки и ресурсы." +
                Environment.NewLine + details);
        }

        var options = CreateLaunchOptions();
        var javaPath = options.JavaPath ??
                       localLauncher.GetJavaPath(localVersion) ??
                       localLauncher.GetDefaultJavaPath();
        if (string.IsNullOrWhiteSpace(javaPath) || !File.Exists(javaPath))
            throw new FileNotFoundException(
                "Для выбранной версии не найден уже установленный Java runtime. " +
                "Для первого запуска или восстановления Java потребуется интернет.");

        options.JavaPath = javaPath;
        return localLauncher.BuildProcess(localVersion, options);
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
        if (!string.IsNullOrWhiteSpace(settings.JavaPathOverride))
            option.JavaPath = JavaRuntimePathService.ValidateCustomPath(settings.JavaPathOverride);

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
            // Resolve the selected build before inspecting its mods directory.
            // Isolated instances must never inherit renderer checks from another build.
            ResolveActiveInstance();

            var memory = HardwareDiagnosticsService.GetPhysicalMemoryStatus();
            if (memory.Available)
            {
                var safeHeap = HardwareDiagnosticsService.CalculateSuggestedHeapMb(
                    memory.TotalBytes, memory.AvailableBytes);
                if (safeHeap == 0)
                    throw new InvalidOperationException(
                        $"Сейчас доступно только {memory.AvailableMb} МБ ОЗУ. Для безопасного запуска Windows и лаунчера не хватает свободной памяти; закрой другие программы и повтори попытку.");

                if (settings.MaximumRamMb > safeHeap)
                {
                    var previousHeap = settings.MaximumRamMb;
                    settings.MaximumRamMb = safeHeap;
                    ram.Value = Math.Clamp(safeHeap, (int)ram.Minimum, (int)ram.Maximum);
                    SettingsService.Save(settings);
                    MessageBox.Show(
                        $"Свободной памяти сейчас {memory.AvailableMb} МБ. Лимит Java уменьшен с {previousHeap} до {safeHeap} МБ, чтобы оставить резерв Windows и NovaCraft.",
                        "Защита ОЗУ",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
            }

            var modsDirectory = Path.Combine(settings.GameDirectory, "mods");
            var recovery = await ModrinthModUpdateRecoveryService.RecoverAsync(
                modsDirectory, v, settings.ModLoader);
            foreach (var recoveryMessage in recovery.Messages)
                WriteLog("Восстановление Modrinth перед запуском: " + recoveryMessage);
            if (recovery.RecoveredTransactions > 0 || recovery.FinalizedTransactions > 0)
            {
                status.Text =
                    "Восстановлено транзакций: " + recovery.RecoveredTransactions +
                    "; завершено: " + recovery.FinalizedTransactions + ".";
            }

            var rendererMods = HardwareDiagnosticsService.FindModernRendererMods(modsDirectory);
            if (rendererMods.Count > 0)
            {
                var hardware = HardwareDiagnosticsService.Detect();
                var compatibilityIssue = HardwareDiagnosticsService.GetModernRendererCompatibilityIssue(hardware);
                if (compatibilityIssue is not null)
                    throw new InvalidOperationException(
                        compatibilityIssue + Environment.NewLine +
                        "Найденные рендер-моды: " + string.Join(", ", rendererMods) +
                        Environment.NewLine + "Они не будут загружены на неподтверждённой графике. Удали их из папки mods, если хочешь запустить игру без них.");
            }

            var offlineVersionId = FindOfflineVersionId(v);
            if (offlineVersionId is not null)
            {
                try
                {
                    SetBusy(true, "Проверяю локальные файлы для запуска без сети…");
                    var offlineProcess = await BuildExistingOfflineProcessAsync(offlineVersionId);
                    launchVersion = offlineVersionId;
                    offlineProcess.EnableRaisingEvents = true;
                    offlineProcess.Exited += (_, _) => BeginInvoke(new Action(() =>
                    {
                        status.Text = offlineProcess.ExitCode == 0
                            ? "Minecraft завершён"
                            : "Minecraft завершился с кодом " + offlineProcess.ExitCode;
                        WriteLog("Minecraft завершился. ExitCode=" + offlineProcess.ExitCode);
                    }));
                    offlineProcess.Start();
                    WriteLog("Minecraft запущен из проверенных локальных файлов без сетевой загрузки: " + launchVersion);
                    status.Text = "Игра запущена из локальных файлов. Интернет для этого запуска не нужен.";
                    if (settings.CloseAfterLaunch) BeginInvoke(new Action(Close));
                    return;
                }
                catch (Exception offlineError) when (offlineError is not OperationCanceledException)
                {
                    WriteLog("Локальный запуск без сети недоступен; пробую обычную проверку/восстановление: " + offlineError);
                }
            }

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
}
