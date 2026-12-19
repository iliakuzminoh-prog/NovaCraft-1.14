using System.Text;
using NovaCraft.Services;

namespace NovaCraft;

internal static class ModrinthModInstallWorkflow
{
    public static async Task<ModrinthModInstallResult> InstallAsync(
        IWin32Window owner,
        HttpClient http,
        string projectId,
        string projectTitle,
        string minecraftVersion,
        string loader,
        string modsDirectory,
        Action<string>? statusChanged = null,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);

        statusChanged?.Invoke("Запрашиваю совместимую версию Modrinth…");
        var selectedVersion = await ModrinthDependencyResolver.GetBestCompatibleProjectVersionAsync(
            http, projectId, minecraftVersion, loader, cancellationToken);

        statusChanged?.Invoke("Проверяю граф зависимостей и локальный манифест…");
        var plan = await ModrinthModInstaller.PrepareAsync(
            http, projectId, selectedVersion, minecraftVersion, loader,
            modsDirectory, cancellationToken);

        var resolution = plan.Resolution;
        if (resolution.UnresolvedRequired.Count > 0)
        {
            var issues = string.Join(
                Environment.NewLine,
                resolution.UnresolvedRequired.Select(item =>
                    "• " + (item.FileName ?? item.ProjectId) + ": " + item.Reason));
            throw new InvalidOperationException(
                "Установка остановлена: обязательные зависимости не удалось разрешить." +
                Environment.NewLine + issues);
        }

        var blockingConflict = BuildBlockingConflictText(resolution);
        if (blockingConflict is not null)
            throw new InvalidOperationException(blockingConflict);

        var review = BuildReviewText(
            projectTitle, minecraftVersion, loader, resolution);
        var includeOptional = false;
        DialogResult answer;

        if (resolution.OptionalFiles.Count > 0
            && resolution.OptionalInstalledConflicts.Count > 0)
        {
            answer = MessageBox.Show(
                owner,
                review + Environment.NewLine + Environment.NewLine +
                "Необязательные файлы будут пропущены: они конфликтуют с уже установленными модами." +
                Environment.NewLine + Environment.NewLine +
                "Продолжить установку только обязательных файлов?",
                "Необязательные зависимости заблокированы",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning);

            if (answer != DialogResult.OK)
                throw new OperationCanceledException("Установка отменена пользователем.");
        }
        else if (resolution.OptionalFiles.Count > 0)
        {
            answer = MessageBox.Show(
                owner,
                review + Environment.NewLine + Environment.NewLine +
                "Да — установить также необязательные зависимости." + Environment.NewLine +
                "Нет — установить только обязательные файлы." + Environment.NewLine +
                "Отмена — ничего не устанавливать.",
                "Проверка установки Modrinth",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Warning);
            if (answer == DialogResult.Cancel)
                throw new OperationCanceledException("Установка отменена пользователем.");
            includeOptional = answer == DialogResult.Yes;
        }
        else
        {
            answer = MessageBox.Show(
                owner,
                review + Environment.NewLine + Environment.NewLine + "Продолжить?",
                "Проверка установки Modrinth",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes)
                throw new OperationCanceledException("Установка отменена пользователем.");
        }

        statusChanged?.Invoke("Ожидаю завершения проверки и загрузки…");
        using var progressDialog = new ModrinthInstallProgressDialog(
            http, plan, includeOptional, cancellationToken, log);
        return await progressDialog.ShowAndInstallAsync(owner);
    }

    internal static string BuildReviewText(
        string projectTitle,
        string minecraftVersion,
        string loader,
        ModrinthDependencyResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        var text = new StringBuilder();
        text.AppendLine("Проект: " + projectTitle);
        text.AppendLine("Minecraft: " + minecraftVersion + "   Загрузчик: " + loader);
        text.AppendLine();
        AppendFiles(text, "Обязательные файлы", resolution.RequiredFiles);
        AppendFiles(text, "Необязательные файлы", resolution.OptionalFiles);

        if (resolution.IncompatibleDependencies.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Обнаружены несовместимости:");
            foreach (var item in resolution.IncompatibleDependencies.Take(12))
                text.AppendLine("• " + item);
            if (resolution.IncompatibleDependencies.Count > 12)
                text.AppendLine("… и ещё " + (resolution.IncompatibleDependencies.Count - 12));
        }

        if (resolution.InstalledConflicts.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("БЛОКИРУЮЩИЙ КОНФЛИКТ С УЖЕ УСТАНОВЛЕННЫМИ МОДАМИ:");
            foreach (var item in resolution.InstalledConflicts.Take(10))
            {
                text.AppendLine(
                    "• " + item.DisplayName + " (" + item.ProjectId + "), версия " +
                    item.InstalledVersionId + "; конфликтует с " + item.SourceProjectId);
            }
            if (resolution.InstalledConflicts.Count > 10)
                text.AppendLine("… и ещё " + (resolution.InstalledConflicts.Count - 10));
        }

        if (resolution.OptionalInstalledConflicts.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Необязательные зависимости пропущены из-за конфликтов:");
            foreach (var item in resolution.OptionalInstalledConflicts.Take(10))
            {
                text.AppendLine(
                    "• " + item.DisplayName + " (" + item.ProjectId + "), версия " +
                    item.InstalledVersionId + "; конфликтует с " + item.SourceProjectId);
            }
            if (resolution.OptionalInstalledConflicts.Count > 10)
                text.AppendLine("… и ещё " + (resolution.OptionalInstalledConflicts.Count - 10));
        }

        if (resolution.UnresolvedOptional.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Необязательные зависимости, которые не будут установлены:");
            foreach (var item in resolution.UnresolvedOptional.Take(8))
                text.AppendLine("• " + (item.FileName ?? item.ProjectId) + ": " + item.Reason);
            if (resolution.UnresolvedOptional.Count > 8)
                text.AppendLine("… и ещё " + (resolution.UnresolvedOptional.Count - 8));
        }

        if (resolution.EmbeddedDependenciesSkipped > 0)
        {
            text.AppendLine();
            text.AppendLine("Встроенные зависимости пропущены: " + resolution.EmbeddedDependenciesSkipped);
        }

        text.AppendLine();
        text.AppendLine("Источник: Modrinth API и официальный CDN cdn.modrinth.com.");
        text.AppendLine("SHA-512 проверяет целостность загруженных файлов, но не гарантирует отсутствие вредоносного кода.");
        text.AppendLine("Установка выполняется через временную папку; при ошибке новые файлы удаляются, если их содержимое не изменилось.");
        return text.ToString();
    }

    internal static string? BuildBlockingConflictText(ModrinthDependencyResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);

        if (resolution.InstalledConflicts.Count == 0)
            return null;

        var lines = resolution.InstalledConflicts
            .Select(item =>
                "• " + item.DisplayName + " (" + item.ProjectId + "), установлена версия " +
                item.InstalledVersionId + "; конфликт с " + item.SourceProjectId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12);

        return "Установка остановлена: проект объявляет несовместимость с модом, который уже записан в манифесте этой сборки."
            + Environment.NewLine
            + string.Join(Environment.NewLine, lines)
            + Environment.NewLine
            + Environment.NewLine
            + "Удали конфликтующий мод через список установленных модов либо выбери другую версию проекта. "
            + "Файлы сборки не изменялись.";
    }

    private static void AppendFiles(
        StringBuilder text,
        string heading,
        IReadOnlyList<ModrinthInstallableFile> files)
    {
        text.AppendLine(heading + " (" + files.Count + "):");
        foreach (var file in files.Take(14))
        {
            var kind = file.InstalledAsDependency ? "зависимость" : "основной мод";
            text.AppendLine("• " + file.FileName + " — " + file.VersionNumber + " (" + kind + ")");
        }
        if (files.Count > 14)
            text.AppendLine("… и ещё " + (files.Count - 14));
    }
}

internal sealed class ModrinthInstallProgressDialog : Form
{
    private readonly HttpClient http;
    private readonly ModrinthModInstallPlan plan;
    private readonly bool includeOptional;
    private readonly CancellationToken externalCancellationToken;
    private readonly Action<string>? log;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Label description = new();
    private readonly ProgressBar progressBar = new();
    private readonly Button cancelButton = new();
    private bool finished;
    private int lastLoggedCompleted = -1;

    public ModrinthInstallProgressDialog(
        HttpClient http,
        ModrinthModInstallPlan plan,
        bool includeOptional,
        CancellationToken externalCancellationToken,
        Action<string>? log)
    {
        Load += (_, _) => NovaCraft.Effects.NewYearOverlay.Attach(this);
        this.http = http ?? throw new ArgumentNullException(nameof(http));
        this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
        this.includeOptional = includeOptional;
        this.externalCancellationToken = externalCancellationToken;
        this.log = log;

        Text = "Установка Modrinth";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(480, 142);
        MaximizeBox = false;
        MinimizeBox = false;
        ControlBox = false;
        ShowInTaskbar = false;

        description.SetBounds(18, 18, 444, 38);
        description.Text = "Подготовка файлов…";
        description.AutoEllipsis = true;
        description.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        progressBar.SetBounds(18, 65, 444, 20);
        progressBar.Minimum = 0;
        progressBar.Maximum = 100;
        progressBar.Style = ProgressBarStyle.Continuous;
        progressBar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        cancelButton.SetBounds(350, 101, 112, 28);
        cancelButton.Text = "Отмена";
        cancelButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        cancelButton.Click += (_, _) => RequestCancellation();

        Controls.Add(description);
        Controls.Add(progressBar);
        Controls.Add(cancelButton);
    }

    public async Task<ModrinthModInstallResult> ShowAndInstallAsync(IWin32Window owner)
    {
        ModrinthModInstallResult? result = null;
        Exception? failure = null;

        Shown += async (_, _) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellation.Token, externalCancellationToken);
            var reporter = new Progress<ModrinthModInstallProgress>(UpdateProgress);

            try
            {
                result = await ModrinthModInstaller.InstallAsync(
                    http, plan, includeOptional, reporter, linked.Token);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                finished = true;
                if (!IsDisposed && IsHandleCreated)
                    Close();
            }
        };

        ShowDialog(owner);

        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

        return result ?? throw new OperationCanceledException("Установка не была завершена.");
    }

    private void UpdateProgress(ModrinthModInstallProgress value)
    {
        if (IsDisposed) return;

        var total = Math.Max(1, value.TotalFiles);
        var fraction = Math.Clamp(
            (value.CompletedFiles + value.FileProgress) / total,
            0d, 1d);
        progressBar.Value = (int)Math.Round(fraction * 100d);
        description.Text = value.TotalFiles <= 0
            ? "Завершение установки…"
            : value.FileName + " — " + value.CompletedFiles + "/" + value.TotalFiles;

        if (value.CompletedFiles > lastLoggedCompleted)
        {
            lastLoggedCompleted = value.CompletedFiles;
            log?.Invoke("Загрузка Modrinth: " + value.FileName);
        }
    }

    private void RequestCancellation()
    {
        if (finished || cancellation.IsCancellationRequested) return;
        cancelButton.Enabled = false;
        description.Text = "Отмена: завершаю откат временно установленных файлов…";
        cancellation.Cancel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            cancellation.Dispose();
        base.Dispose(disposing);
    }
}


internal sealed class ModrinthModUpdateProgressDialog : Form
{
    private readonly HttpClient http;
    private readonly ModrinthModUpdatePlan plan;
    private readonly bool includeOptionalDependencies;
    private readonly Action<string>? log;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Label description = new();
    private readonly ProgressBar progressBar = new();
    private readonly Button cancelButton = new();
    private bool finished;
    private int lastLoggedCompleted = -1;

    public ModrinthModUpdateProgressDialog(
        HttpClient http,
        ModrinthModUpdatePlan plan,
        bool includeOptionalDependencies,
        Action<string>? log = null)
    {
        Load += (_, _) => NovaCraft.Effects.NewYearOverlay.Attach(this);
        this.http = http ?? throw new ArgumentNullException(nameof(http));
        this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
        this.includeOptionalDependencies = includeOptionalDependencies;
        this.log = log;

        Text = "Обновление Modrinth";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(480, 142);
        MaximizeBox = false;
        MinimizeBox = false;
        ControlBox = false;
        ShowInTaskbar = false;

        description.SetBounds(18, 18, 444, 38);
        description.Text = "Подготовка обновления…";
        description.AutoEllipsis = true;
        description.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        progressBar.SetBounds(18, 65, 444, 20);
        progressBar.Minimum = 0;
        progressBar.Maximum = 100;
        progressBar.Style = ProgressBarStyle.Continuous;
        progressBar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        cancelButton.SetBounds(350, 101, 112, 28);
        cancelButton.Text = "Отмена";
        cancelButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        cancelButton.Click += (_, _) => RequestCancellation();

        Controls.Add(description);
        Controls.Add(progressBar);
        Controls.Add(cancelButton);
    }

    public async Task<ModrinthModUpdateApplyResult> ShowAndApplyAsync(IWin32Window owner)
    {
        ModrinthModUpdateApplyResult? result = null;
        Exception? failure = null;

        Shown += async (_, _) =>
        {
            var reporter = new Progress<ModrinthModInstallProgress>(UpdateProgress);
            try
            {
                result = await ModrinthModUpdateApplier.ApplyAsync(
                    http, plan, reporter, cancellation.Token, includeOptionalDependencies);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                finished = true;
                if (!IsDisposed && IsHandleCreated)
                    Close();
            }
        };

        ShowDialog(owner);

        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

        return result ?? throw new OperationCanceledException("Обновление не было завершено.");
    }

    private void UpdateProgress(ModrinthModInstallProgress value)
    {
        if (IsDisposed) return;

        var total = Math.Max(1, value.TotalFiles);
        var fraction = Math.Clamp(
            (value.CompletedFiles + value.FileProgress) / total,
            0d, 1d);
        progressBar.Value = (int)Math.Round(fraction * 100d);
        description.Text = value.TotalFiles <= 0
            ? "Завершение безопасной замены…"
            : value.FileName + " — " + value.CompletedFiles + "/" + value.TotalFiles;

        if (value.CompletedFiles > lastLoggedCompleted)
        {
            lastLoggedCompleted = value.CompletedFiles;
            log?.Invoke("Обновление Modrinth: " + value.FileName);
        }
    }

    private void RequestCancellation()
    {
        if (finished || cancellation.IsCancellationRequested) return;
        cancelButton.Enabled = false;
        description.Text =
            "Отмена запрошена. Если замена уже началась, завершаю её безопасно или восстанавливаю прежний JAR…";
        cancellation.Cancel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            cancellation.Dispose();
        base.Dispose(disposing);
    }
}
