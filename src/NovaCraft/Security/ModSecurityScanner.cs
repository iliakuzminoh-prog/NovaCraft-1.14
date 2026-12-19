using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace NovaCraft.Security;

/// <summary>
/// Non-executing static inspection of a Minecraft mod JAR.
/// It reads the ZIP structure and the constant pool of each .class file and reports explainable
/// indicators. Findings are evidence, not proof: a heuristic result is never reported above
/// <see cref="ModRiskLevel.High"/>, and <see cref="ModRiskLevel.Critical"/> is used only for a hash
/// that appears in the caller-supplied known-bad list. A result without findings means that no
/// configured indicator was found, not that the mod is safe.
/// </summary>
public sealed class ModSecurityScanner
{
    private static readonly Regex ExecutableUrl = new(
        @"https?://[^\s""']+\.(?:exe|msi|bat|cmd|ps1|vbs|scr|dll|hta)(?:\?[^\s""']*)?(?=$|[\s""'])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private static readonly string[] ExecutableExtensions =
        [".exe", ".msi", ".bat", ".cmd", ".ps1", ".vbs", ".scr", ".hta", ".com"];

    private static readonly string[] NativeExtensions = [".dll", ".so", ".dylib", ".jnilib"];

    private static readonly string[] ModMetadataFiles =
    [
        "fabric.mod.json", "quilt.mod.json", "META-INF/mods.toml",
        "META-INF/neoforge.mods.toml", "mcmod.info",
    ];

    private static readonly string[] WebhookPatterns =
        ["discord.com/api/webhooks", "discordapp.com/api/webhooks", "api.telegram.org/bot"];

    private static readonly string[] BrowserDataPatterns =
    [
        "Login Data", "key4.db", "logins.json", "Chrome\\User Data", "Chrome/User Data",
        "BraveSoftware", "Mozilla\\Firefox\\Profiles", "Mozilla/Firefox/Profiles",
        "Opera Stable", "Microsoft\\Edge\\User Data",
    ];

    private static readonly string[] MinecraftSessionPatterns =
    [
        "launcher_accounts.json", "launcher_profiles.json", "launcher_msa_credentials",
        "launcher_accounts_microsoft_store.json",
    ];

    private static readonly string[] PersistencePatterns =
    [
        "CurrentVersion\\Run", "CurrentVersion/Run", "schtasks",
        "Start Menu\\Programs\\Startup", "Start Menu/Programs/Startup", "/etc/cron", "crontab",
    ];

    private static readonly string[] ShellPatterns =
    [
        "powershell", "cmd.exe", "cmd /c", "/bin/sh", "-EncodedCommand",
        "bitsadmin", "certutil", "mshta", "wscript", "cscript", "rundll32",
    ];

    private static readonly string[] DefenderPatterns =
        ["Set-MpPreference", "Add-MpPreference", "DisableRealtimeMonitoring", "ExclusionPath"];

    private static readonly string[] IpLookupPatterns =
    [
        "api.ipify.org", "ipify.org", "ip-api.com", "ipinfo.io",
        "checkip.amazonaws.com", "icanhazip.com", "ifconfig.me",
    ];

    private static readonly HashSet<string> NetworkClasses = new(StringComparer.Ordinal)
    {
        "java/net/URL", "java/net/URLConnection", "java/net/HttpURLConnection",
        "javax/net/ssl/HttpsURLConnection", "java/net/Socket", "java/net/DatagramSocket",
        "java/net/http/HttpClient",
    };

    private readonly ModScanOptions options;

    public ModSecurityScanner(ModScanOptions? options = null)
    {
        this.options = options ?? new ModScanOptions();
    }

    public Task<ModScanReport> ScanFileAsync(
        string path,
        IReadOnlySet<string>? knownBadSha256 = null,
        CancellationToken cancellationToken = default)
        => Task.Run(() => ScanFile(path, knownBadSha256, cancellationToken), cancellationToken);

    public ModScanReport ScanFile(
        string path,
        IReadOnlySet<string>? knownBadSha256 = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var info = new FileInfo(fullPath);
        if (!info.Exists) throw new FileNotFoundException("Mod file was not found.", fullPath);

        var state = new ScanState(options, cancellationToken);

        if (info.Length > options.MaxFileBytes)
        {
            state.Limit($"Файл больше лимита проверки ({options.MaxFileBytes / (1024 * 1024)} МБ); содержимое не читалось.");
            state.Findings.Add(new ModScanFinding(
                "FILE-TOO-LARGE", ModRiskLevel.Low, "Файл слишком большой для проверки",
                "Файл превышает лимит проверки, поэтому его содержимое не анализировалось.",
                []));
            return state.BuildReport(fullPath, null, info.Length);
        }

        string sha256;
        using (var hashStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan))
        {
            sha256 = Convert.ToHexString(SHA256.HashData(hashStream)).ToLowerInvariant();
        }

        if (knownBadSha256 is not null && knownBadSha256.Contains(sha256))
        {
            state.Findings.Add(new ModScanFinding(
                "HASH-KNOWN-BAD", ModRiskLevel.Critical, "Хеш найден в списке известных угроз",
                "SHA-256 файла совпадает с записью в вашем локальном списке известных вредоносных файлов. " +
                "Это подтверждённое совпадение, а не эвристика. Не запускайте этот файл.",
                [$"SHA-256: {sha256}"]));
        }

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            ScanArchive(zip, string.Empty, 0, state);
        }
        catch (InvalidDataException)
        {
            state.Limit("Файл не удалось открыть как ZIP/JAR.");
            state.Findings.Add(new ModScanFinding(
                "ARCHIVE-INVALID", ModRiskLevel.Medium, "Файл не является корректным JAR",
                "Файл с расширением мода не читается как ZIP-архив. Испорченный или подделанный файл не должен устанавливаться.",
                []));
        }

        state.Evaluate();
        return state.BuildReport(fullPath, sha256, info.Length);
    }

    private void ScanArchive(ZipArchive zip, string prefix, int depth, ScanState state)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new List<string>();
        var traversal = new List<string>();
        var executables = new List<string>();
        var natives = new List<string>();
        var nestedFound = 0;
        var hasMetadata = false;
        var index = 0;

        foreach (var entry in zip.Entries)
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            if (state.Exhausted) break;
            if (++index > options.MaxEntriesPerArchive)
            {
                state.Limit($"В архиве {prefix}больше {options.MaxEntriesPerArchive} записей; остальные не проверялись.");
                break;
            }

            var name = entry.FullName;
            var normalized = name.Replace('\\', '/');
            var where = prefix + name;

            if (!seen.Add(normalized)) duplicates.Add(where);
            if (IsTraversal(normalized)) traversal.Add(where);

            if (entry.Length == 0 && normalized.EndsWith('/')) continue;

            foreach (var metadata in ModMetadataFiles)
                if (string.Equals(normalized, metadata, StringComparison.OrdinalIgnoreCase)) hasMetadata = true;

            if (HasExtension(normalized, ExecutableExtensions)) executables.Add(where);
            else if (HasExtension(normalized, NativeExtensions)) natives.Add(where);

            if (normalized.EndsWith(".class", StringComparison.OrdinalIgnoreCase))
            {
                if (!state.TryReadEntry(entry, options.MaxClassBytes, where, out var bytes)) continue;
                state.NoteClassName(normalized);
                if (JavaClassParser.TryParse(bytes, out var classInfo) && classInfo is not null)
                {
                    state.ClassesInspected++;
                    AnalyzeClass(where, classInfo, state);
                }
                else
                {
                    state.UnparseableClasses++;
                    if (state.UnparseableExamples.Count < options.MaxEvidencePerFinding)
                        state.UnparseableExamples.Add(where);
                }
            }
            else if (normalized.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                nestedFound++;
                if (depth >= options.MaxNestingDepth)
                {
                    state.Limit($"Вложенный архив {where} не проверялся: превышена глубина вложенности ({options.MaxNestingDepth}).");
                    continue;
                }

                if (!state.TryReadEntry(entry, options.MaxNestedArchiveBytes, where, out var nestedBytes)) continue;
                try
                {
                    using var nestedStream = new MemoryStream(nestedBytes, writable: false);
                    using var nestedZip = new ZipArchive(nestedStream, ZipArchiveMode.Read);
                    ScanArchive(nestedZip, where + "!/", depth + 1, state);
                }
                catch (InvalidDataException)
                {
                    state.Limit($"Вложенный архив {where} не удалось открыть как ZIP/JAR.");
                }
            }
        }

        if (traversal.Count > 0)
            state.Findings.Add(new ModScanFinding(
                "ZIP-PATH-TRAVERSAL", ModRiskLevel.Medium, "Опасные пути внутри архива",
                "Имена записей содержат «..» или абсолютный путь. Такие архивы могут записать файлы вне папки при небрежной распаковке.",
                state.Sample(traversal)));
        if (duplicates.Count > 0)
            state.Findings.Add(new ModScanFinding(
                "ZIP-DUPLICATE-ENTRIES", ModRiskLevel.Low, "Повторяющиеся имена записей",
                "В архиве несколько записей с одним именем. Разные программы могут прочитать разное содержимое, это используют для обхода проверок.",
                state.Sample(duplicates)));
        if (executables.Count > 0)
            state.Findings.Add(new ModScanFinding(
                "EMBEDDED-EXECUTABLE", ModRiskLevel.Medium, "Внутри мода лежат исполняемые файлы",
                "Моду для Minecraft обычно не нужны .exe, .bat, .ps1 и подобные файлы. Они могут быть запущены кодом мода.",
                state.Sample(executables)));
        if (natives.Count > 0)
            state.Findings.Add(new ModScanFinding(
                "EMBEDDED-NATIVE", ModRiskLevel.Low, "Внутри мода лежат нативные библиотеки",
                "Нативные библиотеки встречаются у законных модов (например, с кодом на Rust или C++), но выполняются вне виртуальной машины Java и не поддаются этому анализу.",
                state.Sample(natives)));
        if (nestedFound > 0 && depth == 0)
            state.Findings.Add(new ModScanFinding(
                "NESTED-ARCHIVES", ModRiskLevel.Info, "Внутри мода есть вложенные JAR",
                "Вложенные JAR используются законно (jar-in-jar для библиотек). Они проверены на тех же правилах, если позволили лимиты.",
                [$"Вложенных архивов: {nestedFound}"]));
        if (depth == 0 && !hasMetadata)
            state.Findings.Add(new ModScanFinding(
                "NO-MOD-METADATA", ModRiskLevel.Info, "Нет описания мода",
                "Не найден fabric.mod.json, quilt.mod.json, mods.toml, neoforge.mods.toml или mcmod.info. Так выглядят библиотеки, плагины и файлы, выданные за моды.",
                []));
    }

    private void AnalyzeClass(string where, JavaClassInfo info, ScanState state)
    {
        var hasRuntime = false;
        foreach (var className in info.ClassNames)
        {
            if (className == "java/lang/ProcessBuilder") state.Add("proc", $"{where}: {className}");
            else if (className == "java/lang/Runtime") hasRuntime = true;
            else if (NetworkClasses.Contains(className)) state.Add("net", $"{where}: {className}");
            else if (className == "java/net/URLClassLoader") state.Add("dynload", $"{where}: {className}");
            else if (className == "java/awt/Robot") state.Add("screen", $"{where}: {className}");
            else if (className == "java/awt/datatransfer/Clipboard") state.Add("clipboard", $"{where}: {className}");
        }

        var hasExec = false;
        var hasDiscordPath = false;
        var hasLevelDb = false;
        foreach (var value in info.Utf8Strings)
        {
            if (value.Length < 3) continue;
            if (value == "exec") hasExec = true;
            if (value.Length < 4) continue;

            if (Matches(value, WebhookPatterns, out var webhook)) state.Add("webhook", $"{where}: адрес «{webhook}…»");
            if (Matches(value, BrowserDataPatterns, out var browser)) state.Add("browser", $"{where}: путь «{browser}»");
            if (Matches(value, MinecraftSessionPatterns, out var session)) state.Add("mcsession", $"{where}: файл «{session}»");
            if (Matches(value, PersistencePatterns, out var persist)) state.Add("persist", $"{where}: «{persist}»");
            if (Matches(value, ShellPatterns, out var shell)) state.Add("shell", $"{where}: «{shell}»");
            if (Matches(value, DefenderPatterns, out var defender)) state.Add("defender", $"{where}: «{defender}»");
            if (Matches(value, IpLookupPatterns, out var ip)) state.Add("iplookup", $"{where}: «{ip}»");

            if (value.Contains("discord", StringComparison.OrdinalIgnoreCase)) hasDiscordPath = true;
            if (value.Contains("leveldb", StringComparison.OrdinalIgnoreCase)
                || value.Contains("Local Storage", StringComparison.OrdinalIgnoreCase)) hasLevelDb = true;

            if (value.Contains("http", StringComparison.OrdinalIgnoreCase) && value.Length <= 2048)
            {
                try
                {
                    var match = ExecutableUrl.Match(value);
                    if (match.Success) state.Add("dlurl", $"{where}: {Truncate(match.Value, 90)}");
                }
                catch (RegexMatchTimeoutException)
                {
                    state.Limit("Часть строк не проверена из-за тайм-аута сопоставления.");
                }
            }
        }

        if (hasRuntime && hasExec) state.Add("proc", $"{where}: java/lang/Runtime.exec");
        if (hasDiscordPath && hasLevelDb) state.Add("discordtoken", $"{where}: путь к хранилищу Discord");
    }

    private static bool Matches(string value, string[] patterns, out string matched)
    {
        foreach (var pattern in patterns)
        {
            if (value.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                matched = pattern;
                return true;
            }
        }

        matched = string.Empty;
        return false;
    }

    private static bool HasExtension(string name, string[] extensions)
    {
        foreach (var extension in extensions)
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool IsTraversal(string normalizedName)
    {
        if (normalizedName.StartsWith('/')) return true;
        if (normalizedName.Length >= 2 && normalizedName[1] == ':') return true;
        foreach (var segment in normalizedName.Split('/'))
            if (segment == "..") return true;
        return false;
    }

    private static string Truncate(string value, int length)
        => value.Length <= length ? value : value[..length] + "…";

    private sealed class ScanState
    {
        private readonly ModScanOptions options;
        private readonly Dictionary<string, List<string>> capabilities = new(StringComparer.Ordinal);
        private readonly HashSet<string> limitationKeys = new(StringComparer.Ordinal);
        private long inspectedBytes;
        private int classNameCount;
        private int shortClassNameCount;

        public ScanState(ModScanOptions options, CancellationToken cancellationToken)
        {
            this.options = options;
            CancellationToken = cancellationToken;
        }

        public CancellationToken CancellationToken { get; }
        public List<ModScanFinding> Findings { get; } = [];
        public List<string> Limitations { get; } = [];
        public List<string> UnparseableExamples { get; } = [];
        public int ClassesInspected { get; set; }
        public int UnparseableClasses { get; set; }
        public bool Exhausted { get; private set; }

        public void Limit(string message)
        {
            if (limitationKeys.Add(message)) Limitations.Add(message);
        }

        public void Add(string capability, string evidence)
        {
            if (!capabilities.TryGetValue(capability, out var list))
            {
                list = [];
                capabilities[capability] = list;
            }

            if (list.Count < options.MaxEvidencePerFinding) list.Add(evidence);
        }

        public IReadOnlyList<string> Sample(List<string> values)
        {
            var sample = values.Take(options.MaxEvidencePerFinding).ToList();
            if (values.Count > sample.Count) sample.Add($"…и ещё {values.Count - sample.Count}");
            return sample;
        }

        public void NoteClassName(string normalizedName)
        {
            classNameCount++;
            var simple = normalizedName[(normalizedName.LastIndexOf('/') + 1)..];
            simple = simple[..^".class".Length];
            var dollar = simple.IndexOf('$');
            if (dollar > 0) simple = simple[..dollar];
            if (simple.Length <= 2) shortClassNameCount++;
        }

        public bool TryReadEntry(ZipArchiveEntry entry, int maxBytes, string where, out byte[] bytes)
        {
            bytes = [];
            if (entry.Length > maxBytes)
            {
                Limit($"Запись {where} больше лимита ({maxBytes / 1024} КБ) и не проверялась.");
                return false;
            }

            if (inspectedBytes + entry.Length > options.MaxTotalInspectedBytes)
            {
                Exhausted = true;
                Limit("Достигнут общий лимит проверяемых данных; остальные записи не проверялись.");
                return false;
            }

            try
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream((int)Math.Min(entry.Length, maxBytes));
                var chunk = new byte[16 * 1024];
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (buffer.Length + read > maxBytes)
                    {
                        Limit($"Запись {where} оказалась больше заявленного размера и не проверялась.");
                        return false;
                    }

                    buffer.Write(chunk, 0, read);
                }

                inspectedBytes += buffer.Length;
                bytes = buffer.ToArray();
                return true;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
            {
                Limit($"Запись {where} не удалось прочитать: {ex.Message}");
                return false;
            }
        }

        public void Evaluate()
        {
            bool Has(string key) => capabilities.ContainsKey(key);
            IReadOnlyList<string> Ev(params string[] keys)
            {
                var all = new List<string>();
                foreach (var key in keys)
                    if (capabilities.TryGetValue(key, out var list)) all.AddRange(list);
                return all.Take(options.MaxEvidencePerFinding).ToList();
            }

            void Report(string id, ModRiskLevel level, string title, string text, params string[] keys)
                => Findings.Add(new ModScanFinding(id, level, title, text, Ev(keys)));

            var credentials = Has("browser") || Has("mcsession") || Has("discordtoken");
            var outbound = Has("webhook") || Has("net");
            var launchesProcess = Has("proc");

            if (Has("defender"))
                Report("SEC-DEFENDER-TAMPER", ModRiskLevel.High, "Упоминается отключение защиты Windows",
                    "Код содержит команды изменения настроек Microsoft Defender. Моду для игры это не нужно.", "defender");

            if (credentials && outbound)
                Report("CORR-CRED-EXFIL", ModRiskLevel.High, "Доступ к данным аккаунтов и отправка наружу",
                    "В одном моде есть пути к данным браузеров, Discord или лаунчера Minecraft и код сетевой отправки. Так выглядят программы для кражи паролей и токенов. Это эвристика, а не доказательство: проверьте источник мода.",
                    "browser", "mcsession", "discordtoken", "webhook", "net");

            if (Has("browser") || Has("discordtoken"))
                Report("SRC-BROWSER-DATA", ModRiskLevel.Medium, "Пути к данным браузеров или Discord",
                    "Код содержит пути к базам паролей, куки или хранилищу токенов. У обычного мода нет причин их читать.",
                    "browser", "discordtoken");
            if (Has("mcsession"))
                Report("SRC-MC-SESSION", ModRiskLevel.Medium, "Пути к файлам аккаунтов лаунчера",
                    "Код содержит имена файлов, где лаунчеры Minecraft хранят данные входа.", "mcsession");
            if (Has("webhook"))
                Report("SRC-WEBHOOK", ModRiskLevel.Medium, "Адрес вебхука Discord или Telegram-бота",
                    "Через вебхуки часто отправляют украденные данные. Законные моды делают это редко (например, отчёты об ошибках).", "webhook");

            if (launchesProcess && Has("dlurl"))
                Report("CORR-DROPPER", ModRiskLevel.High, "Ссылка на исполняемый файл и запуск процессов",
                    "Мод содержит адрес исполняемого файла и умеет запускать процессы. Так выглядят загрузчики вредоносных программ. Это эвристика, а не доказательство.",
                    "dlurl", "proc");
            else if (Has("dlurl"))
                Report("SRC-EXE-URL", ModRiskLevel.Medium, "Ссылка на исполняемый файл",
                    "В коде есть адрес файла .exe, .dll, .bat, .ps1 и подобных.", "dlurl");

            if (Has("persist") && (launchesProcess || Has("shell") || Has("dlurl")))
                Report("CORR-PERSIST-EXEC", ModRiskLevel.High, "Автозапуск и запуск процессов",
                    "Код ссылается на автозагрузку системы и умеет запускать процессы. Моду для игры это не нужно.",
                    "persist", "proc", "shell", "dlurl");
            else if (Has("persist"))
                Report("SRC-PERSISTENCE", ModRiskLevel.Medium, "Ссылки на автозагрузку",
                    "Код содержит строки, связанные с автозагрузкой системы.", "persist");

            if (launchesProcess && Has("shell"))
                Report("CORR-SHELL-EXEC", ModRiskLevel.Medium, "Запуск процессов и командной оболочки",
                    "Мод умеет запускать процессы и содержит команды PowerShell или cmd.", "proc", "shell");
            else if (launchesProcess)
                Report("SRC-PROCESS-EXEC", ModRiskLevel.Low, "Запуск внешних процессов",
                    "Мод может запускать программы. Иногда это нужно законно (например, открыть папку или ссылку).", "proc");
            else if (Has("shell"))
                Report("SRC-SHELL-STRINGS", ModRiskLevel.Info, "Строки командной оболочки",
                    "Есть строки с PowerShell или cmd, но запуска процессов не найдено.", "shell");

            if (Has("iplookup") && Has("webhook"))
                Report("CORR-IP-WEBHOOK", ModRiskLevel.Medium, "Определение IP и вебхук",
                    "Мод узнаёт внешний IP-адрес и содержит вебхук. Так собирают данные о жертве.", "iplookup", "webhook");
            else if (Has("iplookup"))
                Report("SRC-IP-LOOKUP", ModRiskLevel.Low, "Запрос внешнего IP-адреса",
                    "Код обращается к сервису определения IP.", "iplookup");

            if (Has("dynload"))
                Report("SRC-DYNAMIC-CLASSLOAD", ModRiskLevel.Low, "Загрузка кода через URLClassLoader",
                    "Мод может подгружать код из внешних источников. Законно, но не типично.", "dynload");
            if (Has("screen"))
                Report("SRC-SCREEN-CAPTURE", ModRiskLevel.Low, "Снимки экрана через java.awt.Robot",
                    "Мод может делать снимки всего экрана, а не только окна игры.", "screen");
            if (Has("clipboard"))
                Report("SRC-CLIPBOARD", ModRiskLevel.Info, "Доступ к буферу обмена",
                    "Мод обращается к буферу обмена.", "clipboard");
            if (Has("net") && !credentials)
                Report("SRC-NETWORK", ModRiskLevel.Info, "Сетевые запросы",
                    "Мод умеет работать с сетью (проверка обновлений, API). Само по себе не подозрительно.", "net");

            if (UnparseableClasses > 0)
            {
                Limit($"Не удалось разобрать class-файлов: {UnparseableClasses}.");
                Findings.Add(new ModScanFinding(
                    "CLASS-UNPARSEABLE", ModRiskLevel.Low, "Часть class-файлов не читается",
                    "Некоторые файлы .class повреждены или нестандартны. Иногда так прячут код от анализаторов.",
                    UnparseableExamples.ToList()));
            }

            if (classNameCount >= 30 && shortClassNameCount * 10 >= classNameCount * 6)
                Findings.Add(new ModScanFinding(
                    "OBFUSCATED-NAMES", ModRiskLevel.Info, "Названия классов обфусцированы",
                    "Большинство классов названы 1–2 буквами. Обфускацию применяют и законные моды, но она затрудняет проверку.",
                    [$"Классов с короткими именами: {shortClassNameCount} из {classNameCount}"]));
        }

        public ModScanReport BuildReport(string path, string? sha256, long size)
        {
            var level = Findings.Count == 0 ? ModRiskLevel.NoIndicators : Findings.Max(finding => finding.Level);
            var ordered = Findings
                .OrderByDescending(finding => finding.Level)
                .ThenBy(finding => finding.RuleId, StringComparer.Ordinal)
                .ToList();
            return new ModScanReport(
                path, sha256, size, level, Limitations.Count == 0, ClassesInspected, ordered, Limitations.ToList());
        }
    }
}
