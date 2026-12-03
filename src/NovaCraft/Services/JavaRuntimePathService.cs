using Microsoft.Win32;
using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;

namespace NovaCraft.Services;

public sealed record JavaRuntimeCandidate(
    string ExecutablePath,
    string Source);

public sealed record JavaRuntimeDetails(
    string ExecutablePath,
    string ProbeExecutablePath,
    string Version,
    int MajorVersion,
    string Vendor,
    string Architecture,
    int? DataModelBits,
    string JavaHome);

public sealed record JavaRuntimeRequirement(
    int? MajorVersion,
    string Component,
    string Source);

public enum JavaRuntimeCompatibilityLevel
{
    Exact,
    NewerThanRequired,
    TooOld,
    UnknownRequirement
}

public sealed record JavaRuntimeCompatibility(
    JavaRuntimeCompatibilityLevel Level,
    int? RequiredMajorVersion,
    string Message)
{
    public bool CanUse => Level != JavaRuntimeCompatibilityLevel.TooOld;

    public bool RequiresConfirmation =>
        Level is JavaRuntimeCompatibilityLevel.NewerThanRequired
            or JavaRuntimeCompatibilityLevel.UnknownRequirement;
}

/// <summary>
/// Discovers and inspects Java installations for Minecraft. Discovery is limited
/// to standard install folders, registry entries, JAVA_HOME and PATH. Candidate
/// executables are not launched until the user explicitly requests inspection.
/// </summary>
public static class JavaRuntimePathService
{
    private const int MaximumCandidates = 128;
    private const int MaximumChildDirectoriesPerRoot = 48;
    private const int MaximumRegistrySubKeys = 32;
    private const int MaximumOutputCharacters = 64 * 1024;
    private static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(8);

    private static readonly string[] JavaExecutableNames =
    [
        "java.exe",
        "javaw.exe"
    ];

    private static readonly string[] RegistryLocations =
    [
        @"SOFTWARE\JavaSoft\Java Runtime Environment",
        @"SOFTWARE\JavaSoft\JRE",
        @"SOFTWARE\JavaSoft\JDK",
        @"SOFTWARE\Eclipse Adoptium\JRE",
        @"SOFTWARE\Eclipse Adoptium\JDK",
        @"SOFTWARE\Microsoft\JDK",
        @"SOFTWARE\Amazon Corretto"
    ];

    public static string ResolveForLaunch(
        string? customJavaPath,
        string? autoDetectedJavaPath)
    {
        if (!string.IsNullOrWhiteSpace(customJavaPath))
            return ValidateCustomPath(customJavaPath);

        if (string.IsNullOrWhiteSpace(autoDetectedJavaPath))
        {
            throw new FileNotFoundException(
                "CmlLib не обнаружил Java runtime для выбранной версии. " +
                "Подготовь Minecraft + Java или укажи собственный java.exe.");
        }

        var automatic = Path.GetFullPath(autoDetectedJavaPath);
        if (!File.Exists(automatic))
        {
            throw new FileNotFoundException(
                "Автоматически выбранный CmlLib Java runtime не найден.",
                automatic);
        }

        return automatic;
    }

    public static string ValidateCustomPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var candidate = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        var fullPath = Path.GetFullPath(candidate);
        var fileName = Path.GetFileName(fullPath);

        if (!fileName.Equals("java.exe", StringComparison.OrdinalIgnoreCase) &&
            !fileName.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "Укажи именно java.exe или javaw.exe из папки bin установленной Java.");
        }

        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Указанный Java runtime не найден.", fullPath);

        var attributes = File.GetAttributes(fullPath);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
        {
            throw new InvalidDataException(
                "Путь Java должен указывать на обычный исполняемый файл, а не на папку или ссылку.");
        }

        return fullPath;
    }

    public static IReadOnlyList<JavaRuntimeCandidate> DiscoverCandidates(
        IEnumerable<string>? additionalRoots = null,
        IEnumerable<string>? additionalExecutables = null)
    {
        var results = new Dictionary<string, JavaRuntimeCandidate>(
            StringComparer.OrdinalIgnoreCase);

        void AddExecutable(string? path, string source)
        {
            if (results.Count >= MaximumCandidates || string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                var fullPath = Path.GetFullPath(
                    Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
                var fileName = Path.GetFileName(fullPath);

                if (!fileName.Equals("java.exe", StringComparison.OrdinalIgnoreCase) &&
                    !fileName.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase))
                    return;

                if (!File.Exists(fullPath))
                    return;

                var attributes = File.GetAttributes(fullPath);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    return;

                results.TryAdd(
                    fullPath,
                    new JavaRuntimeCandidate(fullPath, source));
            }
            catch (Exception ex) when (
                ex is ArgumentException
                    or IOException
                    or UnauthorizedAccessException
                    or NotSupportedException)
            {
                // Invalid PATH/registry values must not hide valid candidates.
            }
        }

        void AddInstallRoot(
            string? root,
            string source,
            bool scanChildDirectories)
        {
            if (results.Count >= MaximumCandidates || string.IsNullOrWhiteSpace(root))
                return;

            string fullRoot;
            try
            {
                fullRoot = Path.GetFullPath(
                    Environment.ExpandEnvironmentVariables(root.Trim().Trim('"')));

                if (!Directory.Exists(fullRoot))
                    return;

                if ((File.GetAttributes(fullRoot) & FileAttributes.ReparsePoint) != 0)
                    return;
            }
            catch (Exception ex) when (
                ex is ArgumentException
                    or IOException
                    or UnauthorizedAccessException
                    or NotSupportedException)
            {
                return;
            }

            foreach (var executableName in JavaExecutableNames)
            {
                AddExecutable(Path.Combine(fullRoot, executableName), source);
                AddExecutable(Path.Combine(fullRoot, "bin", executableName), source);
            }

            if (!scanChildDirectories || results.Count >= MaximumCandidates)
                return;

            string[] children;
            try
            {
                children = Directory.EnumerateDirectories(fullRoot)
                    .Take(MaximumChildDirectoriesPerRoot)
                    .ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (var child in children)
            {
                if (results.Count >= MaximumCandidates)
                    break;

                try
                {
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                        continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var executableName in JavaExecutableNames)
                {
                    AddExecutable(
                        Path.Combine(child, "bin", executableName),
                        source);

                    AddExecutable(
                        Path.Combine(child, executableName),
                        source);
                }
            }
        }

        foreach (var root in additionalRoots ?? Array.Empty<string>())
            AddInstallRoot(root, "Дополнительная папка", scanChildDirectories: true);

        foreach (var executable in additionalExecutables ?? Array.Empty<string>())
            AddExecutable(executable, "Указанный путь / CmlLib");

        AddInstallRoot(
            Environment.GetEnvironmentVariable("JAVA_HOME"),
            "JAVA_HOME",
            scanChildDirectories: false);

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localPrograms = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs");
        var commonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        var knownRoots = new[]
        {
            (Path.Combine(programFiles, "Java"), "Program Files · Java"),
            (Path.Combine(programFiles, "Eclipse Adoptium"), "Program Files · Eclipse Adoptium"),
            (Path.Combine(programFiles, "Microsoft"), "Program Files · Microsoft"),
            (Path.Combine(programFiles, "Amazon Corretto"), "Program Files · Amazon Corretto"),
            (Path.Combine(programFiles, "Zulu"), "Program Files · Azul Zulu"),
            (Path.Combine(programFiles, "BellSoft"), "Program Files · BellSoft"),
            (Path.Combine(programFilesX86, "Java"), "Program Files x86 · Java"),
            (Path.Combine(localPrograms, "Eclipse Adoptium"), "Local Programs · Eclipse Adoptium"),
            (Path.Combine(localPrograms, "Microsoft"), "Local Programs · Microsoft"),
            (Path.Combine(localPrograms, "Amazon Corretto"), "Local Programs · Amazon Corretto"),
            (Path.Combine(commonData, "Oracle", "Java", "javapath"), "Oracle Java path")
        };

        foreach (var (root, source) in knownRoots)
            AddInstallRoot(root, source, scanChildDirectories: true);

        foreach (var root in EnumerateRegistryInstallRoots())
            AddInstallRoot(root, "Реестр Windows", scanChildDirectories: false);

        var pathEnvironment = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in pathEnvironment.Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(64))
        {
            AddInstallRoot(
                directory,
                "PATH",
                scanChildDirectories: false);
        }

        return results.Values
            .OrderBy(
                item => item.ExecutablePath,
                StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public static async Task<JavaRuntimeDetails> ProbeAsync(
        string javaExecutablePath,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        var launchPath = ValidateCustomPath(javaExecutablePath);
        var probePath = GetProbeExecutablePath(launchPath);
        var effectiveTimeout = timeout ?? DefaultProbeTimeout;

        if (effectiveTimeout <= TimeSpan.Zero || effectiveTimeout > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(timeout));

        var startInfo = new ProcessStartInfo
        {
            FileName = probePath,
            WorkingDirectory = Path.GetDirectoryName(probePath) ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-XshowSettings:properties");
        startInfo.ArgumentList.Add("-version");

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("Не удалось запустить выбранный Java runtime.");

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(effectiveTimeout);

        var outputTask = ReadBoundedOutputAsync(process.StandardOutput, timeoutSource.Token);
        var errorTask = ReadBoundedOutputAsync(process.StandardError, timeoutSource.Token);
        var exitTask = process.WaitForExitAsync(timeoutSource.Token);

        try
        {
            await Task.WhenAll(exitTask, outputTask, errorTask).ConfigureAwait(false);

            if (process.ExitCode != 0)
            {
                var error = await errorTask.ConfigureAwait(false);
                throw new InvalidDataException(
                    "Java runtime завершил проверку с кодом " + process.ExitCode + "." +
                    Environment.NewLine + TrimOutput(error));
            }

            var output = await outputTask.ConfigureAwait(false);
            var errorOutput = await errorTask.ConfigureAwait(false);

            return ParseRuntimeOutput(
                launchPath,
                probePath,
                output + Environment.NewLine + errorOutput);
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);

            if (cancellationToken.IsCancellationRequested)
                throw;

            throw new TimeoutException(
                "Java runtime не ответил за " +
                effectiveTimeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) +
                " с. Проверка остановлена.");
        }
        catch
        {
            TryKillProcess(process);
            throw;
        }
    }

    public static JavaRuntimeDetails ParseRuntimeOutput(
        string executablePath,
        string probeExecutablePath,
        string output)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(probeExecutablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(output);

        var version = ReadProperty(output, "java.version")
            ?? ReadVersionBanner(output)
            ?? throw new InvalidDataException(
                "Не удалось прочитать java.version из ответа runtime.");

        var specificationVersion = ReadProperty(output, "java.specification.version");
        var majorVersion = ParseJavaMajorVersion(
            specificationVersion ?? version);

        var vendor = ReadProperty(output, "java.vendor") ?? "Неизвестный поставщик";
        var architecture = ReadProperty(output, "os.arch") ?? "Неизвестная архитектура";
        var dataModelText = ReadProperty(output, "sun.arch.data.model");
        var dataModelBits = int.TryParse(
            dataModelText,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var parsedDataModel)
            && parsedDataModel is 32 or 64
                ? parsedDataModel
                : InferDataModel(architecture);

        var javaHome = ReadProperty(output, "java.home")
            ?? Path.GetDirectoryName(Path.GetDirectoryName(probeExecutablePath) ?? string.Empty)
            ?? string.Empty;

        return new JavaRuntimeDetails(
            Path.GetFullPath(executablePath),
            Path.GetFullPath(probeExecutablePath),
            version,
            majorVersion,
            vendor,
            architecture,
            dataModelBits,
            javaHome);
    }

    public static JavaRuntimeRequirement ResolveRequirement(
        string? minecraftVersionMetadataJson,
        string minecraftVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);

        if (!string.IsNullOrWhiteSpace(minecraftVersionMetadataJson))
        {
            try
            {
                using var document = JsonDocument.Parse(
                    minecraftVersionMetadataJson,
                    new JsonDocumentOptions { MaxDepth = 32 });

                if (TryGetPropertyIgnoreCase(
                    document.RootElement,
                    "javaVersion",
                    out var javaVersion)
                    && TryGetPropertyIgnoreCase(
                        javaVersion,
                        "majorVersion",
                        out var majorElement)
                    && majorElement.ValueKind == JsonValueKind.Number
                    && majorElement.TryGetInt32(out var major)
                    && major is >= 1 and <= 100)
                {
                    var component =
                        TryGetPropertyIgnoreCase(javaVersion, "component", out var componentElement)
                        && componentElement.ValueKind == JsonValueKind.String
                            ? componentElement.GetString() ?? string.Empty
                            : string.Empty;

                    return new JavaRuntimeRequirement(
                        major,
                        component,
                        "Официальные метаданные версии Minecraft");
                }
            }
            catch (JsonException)
            {
                // Broken metadata falls back only to a narrow known-release table.
            }
        }

        var fallbackMajor = TryGetKnownReleaseRequirement(minecraftVersion);
        return new JavaRuntimeRequirement(
            fallbackMajor,
            string.Empty,
            fallbackMajor is null
                ? "Точное требование отсутствует в метаданных"
                : "Совместимость стандартного релиза (резервное правило)");
    }

    public static JavaRuntimeCompatibility EvaluateCompatibility(
        JavaRuntimeDetails runtime,
        JavaRuntimeRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(requirement);

        if (requirement.MajorVersion is not int requiredMajor)
        {
            return new JavaRuntimeCompatibility(
                JavaRuntimeCompatibilityLevel.UnknownRequirement,
                null,
                "Требование этой версии Minecraft не удалось определить. Совместимость не подтверждена.");
        }

        if (runtime.MajorVersion < requiredMajor)
        {
            return new JavaRuntimeCompatibility(
                JavaRuntimeCompatibilityLevel.TooOld,
                requiredMajor,
                $"Java {runtime.MajorVersion} слишком старая. Требуется Java {requiredMajor}.");
        }

        if (runtime.MajorVersion == requiredMajor)
        {
            return new JavaRuntimeCompatibility(
                JavaRuntimeCompatibilityLevel.Exact,
                requiredMajor,
                $"Java {runtime.MajorVersion} совпадает с требованием Minecraft.");
        }

        return new JavaRuntimeCompatibility(
            JavaRuntimeCompatibilityLevel.NewerThanRequired,
            requiredMajor,
            $"Java {runtime.MajorVersion} новее требуемой Java {requiredMajor}. " +
            "Совместимость более новой версии не гарантируется.");
    }

    public static int ParseJavaMajorVersion(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        var normalized = version.Trim().Trim('"');
        if (normalized.StartsWith("1.", StringComparison.Ordinal))
            normalized = normalized[2..];

        var end = 0;
        while (end < normalized.Length && char.IsDigit(normalized[end]))
            end++;

        if (end == 0 ||
            !int.TryParse(
                normalized[..end],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var major) ||
            major is < 1 or > 100)
        {
            throw new InvalidDataException(
                "Не удалось определить основную версию Java: " + version);
        }

        return major;
    }

    private static int? TryGetKnownReleaseRequirement(string version)
    {
        var parts = version.Trim().Split('.', '-', '+');
        if (parts.Length < 2
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var first)
            || first != 1
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minor))
        {
            return null;
        }

        var patch = 0;
        if (parts.Length >= 3)
        {
            _ = int.TryParse(
                parts[2],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out patch);
        }

        if (minor <= 16)
            return 8;
        if (minor == 17)
            return 16;
        if (minor is >= 18 and <= 19)
            return 17;
        if (minor == 20)
            return patch >= 5 ? 21 : 17;
        if (minor >= 21)
            return 21;

        return null;
    }

    private static string GetProbeExecutablePath(string launchPath)
    {
        if (Path.GetFileName(launchPath)
            .Equals("java.exe", StringComparison.OrdinalIgnoreCase))
        {
            return launchPath;
        }

        var sibling = Path.Combine(
            Path.GetDirectoryName(launchPath) ?? string.Empty,
            "java.exe");

        if (!File.Exists(sibling))
        {
            throw new FileNotFoundException(
                "Для проверки javaw.exe рядом должен находиться java.exe. " +
                "Укажи java.exe из той же папки bin.",
                sibling);
        }

        return Path.GetFullPath(sibling);
    }

    private static async Task<string> ReadBoundedOutputAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();

        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
                break;

            if (builder.Length + line.Length + Environment.NewLine.Length > MaximumOutputCharacters)
            {
                throw new InvalidDataException(
                    "Вывод Java runtime превысил допустимый размер 64 КБ.");
            }

            builder.AppendLine(line);
        }

        return builder.ToString();
    }

    private static string? ReadProperty(string output, string propertyName)
    {
        foreach (var line in output.Split(
            new[] { '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            var separator = trimmed.IndexOf('=');
            if (separator <= 0)
                continue;

            if (string.Equals(
                trimmed[..separator].Trim(),
                propertyName,
                StringComparison.OrdinalIgnoreCase))
            {
                var value = trimmed[(separator + 1)..].Trim().Trim('"');
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }

        return null;
    }

    private static string? ReadVersionBanner(string output)
    {
        foreach (var line in output.Split(
            new[] { '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries))
        {
            var marker = line.IndexOf("version", StringComparison.OrdinalIgnoreCase);
            if (marker < 0)
                continue;

            var firstQuote = line.IndexOf('"', marker);
            if (firstQuote < 0)
                continue;

            var secondQuote = line.IndexOf('"', firstQuote + 1);
            if (secondQuote > firstQuote)
                return line[(firstQuote + 1)..secondQuote];
        }

        return null;
    }

    private static int? InferDataModel(string architecture)
    {
        if (architecture.Contains("64", StringComparison.OrdinalIgnoreCase)
            || architecture.Contains("amd64", StringComparison.OrdinalIgnoreCase)
            || architecture.Contains("aarch64", StringComparison.OrdinalIgnoreCase))
        {
            return 64;
        }

        if (architecture.Contains("86", StringComparison.OrdinalIgnoreCase)
            || architecture.Equals("x86", StringComparison.OrdinalIgnoreCase)
            || architecture.StartsWith("arm", StringComparison.OrdinalIgnoreCase))
        {
            return 32;
        }

        return null;
    }

    private static bool TryGetPropertyIgnoreCase(
        JsonElement element,
        string propertyName,
        out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(
                    property.Name,
                    propertyName,
                    StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static IReadOnlyList<string> EnumerateRegistryInstallRoots()
    {
        var results = new List<string>();
        if (!OperatingSystem.IsWindows())
            return results;

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);

                foreach (var location in RegistryLocations)
                {
                    try
                    {
                        using var rootKey = baseKey.OpenSubKey(location);
                        if (rootKey is null)
                            continue;

                        AddRegistryHomes(rootKey, results);

                        var currentVersion = rootKey.GetValue("CurrentVersion") as string;
                        if (!string.IsNullOrWhiteSpace(currentVersion))
                        {
                            using var currentKey = rootKey.OpenSubKey(currentVersion);
                            if (currentKey is not null)
                                AddRegistryHomes(currentKey, results);
                        }

                        foreach (var subKeyName in rootKey.GetSubKeyNames()
                            .Take(MaximumRegistrySubKeys))
                        {
                            using var childKey = rootKey.OpenSubKey(subKeyName);
                            if (childKey is not null)
                                AddRegistryHomes(childKey, results);
                        }
                    }
                    catch (Exception ex) when (
                        ex is UnauthorizedAccessException or IOException or SecurityException)
                    {
                        // A blocked registry branch is skipped.
                    }
                }
            }
            catch (Exception ex) when (
                ex is UnauthorizedAccessException
                    or IOException
                    or SecurityException
                    or PlatformNotSupportedException)
            {
                // Registry discovery is optional; known folders and PATH remain available.
            }
        }

        return results;
    }

    private static void AddRegistryHomes(
        RegistryKey key,
        ICollection<string> destination)
    {
        foreach (var valueName in new[] { "JavaHome", "InstallPath", "Path" })
        {
            try
            {
                if (key.GetValue(valueName) is string value
                    && !string.IsNullOrWhiteSpace(value))
                {
                    destination.Add(value);
                }
            }
            catch (Exception ex) when (
                ex is UnauthorizedAccessException or IOException or SecurityException)
            {
                // Skip a value that the current user cannot read.
            }
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static string TrimOutput(string output)
    {
        var value = output.Trim();
        return value.Length > 1200 ? value[..1200] + "…" : value;
    }
}
