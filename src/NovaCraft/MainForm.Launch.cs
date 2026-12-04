using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.IO.Compression;
using System.Diagnostics;
using System.Net.NetworkInformation;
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
string? GetActiveBuildLoaderVersion(string minecraftVersion, string loader)
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft");
        var normalizedLoader = LoaderIds.Normalize(loader);

        if (!string.IsNullOrWhiteSpace(settings.ActiveBuildId))
        {
            var buildStore = new BuildProfileStore(Path.Combine(root, "builds.json"));
            var build = buildStore.Load().FirstOrDefault(item =>
                string.Equals(item.Id, settings.ActiveBuildId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.MinecraftVersion, minecraftVersion, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(LoaderIds.Normalize(item.Loader), normalizedLoader, StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(build?.LoaderVersion))
                return build.LoaderVersion.Trim();
        }

        // Automatic instances are not represented in builds.json. Keep their loader version
        // in instance.json too, otherwise every launch has to contact the loader provider.
        var instanceId = !string.IsNullOrWhiteSpace(settings.ActiveInstanceId)
            ? settings.ActiveInstanceId
            : settings.ActiveBuildId;
        if (!string.IsNullOrWhiteSpace(instanceId))
        {
            var instance = new InstanceStore(root).Load(instanceId);
            if (instance is not null &&
                InstanceStore.Matches(instance, minecraftVersion, normalizedLoader) &&
                !string.IsNullOrWhiteSpace(instance.LoaderVersion))
            {
                return instance.LoaderVersion.Trim();
            }
        }

        return null;
    }

void RecordActiveBuildLoaderVersion(string minecraftVersion, string loader, string installedId, string? requestedVersion)
    {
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

        if (!string.IsNullOrWhiteSpace(settings.ActiveBuildId))
        {
            var buildStore = new BuildProfileStore(Path.Combine(root, "builds.json"));
            var builds = buildStore.Load().ToList();
            var activeBuild = builds.FirstOrDefault(item =>
                string.Equals(item.Id, settings.ActiveBuildId, StringComparison.OrdinalIgnoreCase));
            if (activeBuild is not null)
            {
                activeBuild.LoaderVersion = actualVersion.Trim();
                buildStore.Save(builds);
            }
        }

        var instanceId = !string.IsNullOrWhiteSpace(settings.ActiveInstanceId)
            ? settings.ActiveInstanceId
            : settings.ActiveBuildId;
        if (!string.IsNullOrWhiteSpace(instanceId))
        {
            var instanceStore = new InstanceStore(root);
            var instance = instanceStore.Load(instanceId);
            if (instance is not null &&
                InstanceStore.Matches(instance, minecraftVersion, loader))
            {
                instance.LoaderVersion = actualVersion.Trim();
                instanceStore.Save(instance);
            }
        }
    }

    string? ComposeInstalledLoaderVersionId(string minecraftVersion, string loader)
    {
        var loaderName = LoaderIds.Normalize(loader);
        if (loaderName == "vanilla")
            return minecraftVersion;

        var loaderVersion = GetActiveBuildLoaderVersion(minecraftVersion, loaderName);
        if (string.IsNullOrWhiteSpace(loaderVersion))
            return null;

        return loaderName switch
        {
            "fabric" => "fabric-loader-" + loaderVersion + "-" + minecraftVersion,
            "quilt" => "quilt-loader-" + loaderVersion + "-" + minecraftVersion,
            "forge" => minecraftVersion + "-forge-" + loaderVersion,
            "neoforge" => minecraftVersion + "-neoforge-" + loaderVersion,
            _ => null
        };
    }

    IReadOnlyList<string> FindLocalLoaderVersionCandidates(string minecraftVersion, string loader)
    {
        var loaderName = LoaderIds.Normalize(loader);
        if (loaderName == "vanilla")
            return Array.Empty<string>();

        var versionsDirectory = GetMinecraftPath().Versions;
        if (!Directory.Exists(versionsDirectory))
            return Array.Empty<string>();

        bool MatchesId(string id) => loaderName switch
        {
            "fabric" => id.StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase) &&
                        id.EndsWith("-" + minecraftVersion, StringComparison.OrdinalIgnoreCase),
            "quilt" => id.StartsWith("quilt-loader-", StringComparison.OrdinalIgnoreCase) &&
                       id.EndsWith("-" + minecraftVersion, StringComparison.OrdinalIgnoreCase),
            "forge" => id.StartsWith(minecraftVersion + "-forge-", StringComparison.OrdinalIgnoreCase),
            "neoforge" => id.StartsWith(minecraftVersion + "-neoforge-", StringComparison.OrdinalIgnoreCase),
            _ => false
        };

        var candidates = new List<(string Id, DateTime LastWriteUtc)>();
        foreach (var directory in Directory.EnumerateDirectories(versionsDirectory))
        {
            var id = Path.GetFileName(directory);
            if (!MatchesId(id))
                continue;

            var metadataPath = Path.Combine(directory, id + ".json");
            if (!File.Exists(metadataPath))
                continue;

            try
            {
                var info = new FileInfo(metadataPath);
                if (info.Length is <= 0 or > 2 * 1024 * 1024)
                    continue;

                using var document = JsonDocument.Parse(File.ReadAllText(metadataPath));
                var json = document.RootElement;
                if (json.ValueKind != JsonValueKind.Object)
                    continue;

                if (json.TryGetProperty("id", out var idElement) &&
                    idElement.ValueKind == JsonValueKind.String &&
                    !string.Equals(idElement.GetString(), id, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (json.TryGetProperty("inheritsFrom", out var parentElement) &&
                    parentElement.ValueKind == JsonValueKind.String &&
                    !string.Equals(parentElement.GetString(), minecraftVersion, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                candidates.Add((id, info.LastWriteTimeUtc));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                WriteLog("Не удалось прочитать локальный профиль загрузчика " + id + ": " + ex.Message);
            }
        }

        return candidates
            .OrderByDescending(item => item.LastWriteUtc)
            .Select(item => item.Id)
            .ToArray();
    }

    async Task<OfflineGameReadiness?> InspectLocalVersionAsync(string versionId)
    {
        try
        {
            var activeLauncher = GetLauncher();
            var metadata = await activeLauncher.GetVersionAsync(versionId);
            var gameFiles = await activeLauncher.ExtractFiles(metadata, CancellationToken.None);
            var requirements = gameFiles
                .Select(file => new OfflineGameFileRequirement(file.Path, file.Hash, file.Size))
                .ToArray();

            var readiness = await OfflineGameReadinessService.CheckAsync(requirements);
            WriteLog(
                "Офлайн-проверка " + versionId + ": файлов " + readiness.TotalFileCount +
                ", отсутствует " + readiness.MissingFileCount +
                ", повреждено/некорректно " + readiness.InvalidFileCount + ".");
            foreach (var detail in readiness.Diagnostics)
                WriteLog("Проблема локального файла: " + detail);
            return readiness;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            WriteLog("Локальная версия " + versionId + " не готова к офлайн-запуску: " + ex.Message);
            return null;
        }
    }

    async Task<string> EnsureSelectedVersionReadyAsync(string minecraftVersion)
    {
        var loaderName = LoaderIds.Normalize(settings.ModLoader);
        var candidates = new List<string>();

        var knownId = ComposeInstalledLoaderVersionId(minecraftVersion, loaderName);
        if (!string.IsNullOrWhiteSpace(knownId))
            candidates.Add(knownId);

        if (loaderName != "vanilla")
        {
            foreach (var candidate in FindLocalLoaderVersionCandidates(minecraftVersion, loaderName))
            {
                if (!candidates.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(candidate);
            }
        }

        OfflineGameReadiness? lastReadiness = null;
        foreach (var candidate in candidates)
        {
            var readiness = await InspectLocalVersionAsync(candidate);
            if (readiness?.IsReady == true)
            {
                if (loaderName != "vanilla")
                    RecordActiveBuildLoaderVersion(minecraftVersion, loaderName, candidate, null);

                WriteLog("Локальная версия " + candidate + " полностью подготовлена. Установщик и сеть пропущены.");
                return candidate;
            }

            if (readiness is not null)
                lastReadiness = readiness;
        }

        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            var detail = lastReadiness is null
                ? "Выбранная версия ещё не установлена в этой папке игры."
                : "Отсутствует файлов: " + lastReadiness.MissingFileCount +
                  "; повреждено или не совпадает с манифестом: " + lastReadiness.InvalidFileCount + ".";

            throw new InvalidOperationException(
                "Офлайн-запуск невозможен: " + detail + Environment.NewLine +
                "Для первой установки или восстановления файлов один раз подключись к интернету, установи выбранную версию, затем её можно запускать без сети.");
        }

        var installedId = await InstallSelectedLoaderAsync(minecraftVersion);
        var installedReadiness = await InspectLocalVersionAsync(installedId);
        if (installedReadiness?.IsReady != true)
        {
            var detail = installedReadiness is null
                ? "CmlLib не смог прочитать локальные метаданные установленной версии."
                : "Отсутствует файлов: " + installedReadiness.MissingFileCount +
                  "; повреждено или не совпадает с манифестом: " + installedReadiness.InvalidFileCount + ".";

            throw new InvalidOperationException(
                "Проверка после установки не пройдена для " + installedId + ". " + detail +
                " Игра не будет запущена с неполным набором файлов.");
        }

        return installedId;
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
            ResolveActiveInstance();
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
        try
        {
            SyncActiveProfileSkinToGame();
        }
        catch (Exception skinError)
        {
            // A missing or invalid local skin must not prevent a normal game launch.
            WriteLog("Локальный скин не удалось синхронизировать с активной сборкой: " + skinError);
        }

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
        if (settings.FpsBoost)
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

async Task<bool> ConfirmConfiguredJavaCompatibilityAsync(string launchVersion)
    {
        if (string.IsNullOrWhiteSpace(settings.JavaPathOverride))
            return true;

        var runtime = await JavaRuntimePathService.ProbeAsync(
            settings.JavaPathOverride,
            timeout: TimeSpan.FromSeconds(8));

        var metadata = await GetLauncher().GetVersionAsync(launchVersion);
        var requirement = JavaRuntimePathService.ResolveRequirement(
            System.Text.Json.JsonSerializer.Serialize(metadata),
            launchVersion);
        var compatibility = JavaRuntimePathService.EvaluateCompatibility(
            runtime,
            requirement);

        var architectureWarning = runtime.DataModelBits == 32
            ? Environment.NewLine + "Внимание: 32-битная Java ограничивает доступный размер heap."
            : string.Empty;

        WriteLog(
            "Java runtime перед запуском: " + runtime.Version +
            "; " + runtime.Vendor +
            "; " + runtime.Architecture +
            "; " + compatibility.Level + ".");

        if (!compatibility.CanUse)
        {
            MessageBox.Show(
                this,
                compatibility.Message + Environment.NewLine +
                "Открой менеджер Java и назначь runtime не ниже требуемой версии." +
                architectureWarning,
                "Java несовместима с Minecraft",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return false;
        }

        if (compatibility.RequiresConfirmation || runtime.DataModelBits == 32)
        {
            var message = compatibility.Message + architectureWarning +
                Environment.NewLine + Environment.NewLine +
                "Продолжить запуск Minecraft с этой Java?";

            return MessageBox.Show(
                this,
                message,
                "Подтверждение Java runtime",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) == DialogResult.Yes;
        }

        return true;
    }

    async Task LaunchAsync()
    {
        if (version.SelectedItem is not string v) { MessageBox.Show("Сначала выбери версию Minecraft."); return; }
        var activeProfile = settings.OfflineProfiles?.FirstOrDefault(x => x.Id == settings.ActiveProfileId);
        var nickname = activeProfile?.Username;
        if (string.IsNullOrWhiteSpace(nickname))
            nickname = settings.Username;
        if (string.IsNullOrWhiteSpace(nickname))
            nickname = "NovaPlayer";
        var nicknameValidation = NickValidator.Validate(nickname);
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

            SetBusy(true, "Подготовка игры…");
            launchVersion = await EnsureSelectedVersionReadyAsync(v);
            if (!await ConfirmConfiguredJavaCompatibilityAsync(launchVersion))
                return;

            var process = await GetLauncher().BuildProcessAsync(launchVersion, CreateLaunchOptions());
            StartTrackedBuildProcess(process, launchVersion);
            if (settings.CloseAfterLaunch) BeginInvoke(new Action(Close));
        }
        catch (Exception ex)
        {
            WriteLog("Ошибка запуска: " + ex);
            if (settings.AutoRepair && IsKnownLaunchError(ex) && NetworkInterface.GetIsNetworkAvailable())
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
                    StartTrackedBuildProcess(repaired, launchVersion);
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

void StartTrackedBuildProcess(Process process, string versionId)
    {
        ArgumentNullException.ThrowIfNull(process);
        var buildId = string.IsNullOrWhiteSpace(settings.ActiveBuildId)
            ? settings.ActiveInstanceId
            : settings.ActiveBuildId;
        var startedUtc = DateTimeOffset.UtcNow;
        var storePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft",
            "builds.json");

        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(buildId))
            {
                try
                {
                    if (BuildPlaytimeRecorder.RecordEnded(
                        storePath, buildId, startedUtc, DateTimeOffset.UtcNow))
                        WriteLog("Сохранено время игры для сборки " + buildId + ".");
                }
                catch (Exception statsError)
                {
                    WriteLog("Не удалось сохранить длительность игровой сессии: " + statsError);
                }
            }

            try
            {
                if (IsDisposed || !IsHandleCreated)
                    return;

                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed)
                        return;
                    status.Text = process.ExitCode == 0
                        ? "Minecraft завершён"
                        : "Minecraft завершился с кодом " + process.ExitCode;
                    WriteLog("Minecraft завершился. ExitCode=" + process.ExitCode);
                }));
            }
            catch (InvalidOperationException) { }
        };

        process.Start();

        if (!string.IsNullOrWhiteSpace(buildId))
        {
            try
            {
                BuildPlaytimeRecorder.RecordStarted(storePath, buildId, startedUtc);
            }
            catch (Exception statsError)
            {
                WriteLog("Не удалось сохранить дату последнего запуска: " + statsError);
            }
        }

        WriteLog("Minecraft запущен: " + versionId);
        status.Text = "Игра запущена";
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
