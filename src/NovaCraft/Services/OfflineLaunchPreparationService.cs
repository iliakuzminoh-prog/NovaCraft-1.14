namespace NovaCraft.Services;

public sealed record OfflineLaunchPreparationResult(
    string VersionId,
    bool InstalledOnline,
    OfflineGameReadiness Readiness);

/// <summary>
/// Chooses a complete local Minecraft version before considering installation.
/// If no local candidate is ready, installation is permitted only when the caller
/// confirms network availability. The installed result is always checked again.
/// </summary>
public static class OfflineLaunchPreparationService
{
    public static async Task<OfflineLaunchPreparationResult> EnsureReadyAsync(
        IEnumerable<string> localVersionCandidates,
        bool networkAvailable,
        Func<string, Task<OfflineGameReadiness?>> inspectLocalVersionAsync,
        Func<Task<string>> installOnlineAsync)
    {
        ArgumentNullException.ThrowIfNull(localVersionCandidates);
        ArgumentNullException.ThrowIfNull(inspectLocalVersionAsync);
        ArgumentNullException.ThrowIfNull(installOnlineAsync);

        OfflineGameReadiness? lastReadiness = null;
        var candidates = localVersionCandidates
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate))
            .Select(candidate => candidate.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            var readiness = await inspectLocalVersionAsync(candidate);
            if (readiness?.IsReady == true)
            {
                return new OfflineLaunchPreparationResult(
                    candidate,
                    InstalledOnline: false,
                    readiness);
            }

            if (readiness is not null)
                lastReadiness = readiness;
        }

        if (!networkAvailable)
        {
            var detail = lastReadiness is null
                ? "Выбранная версия ещё не установлена в этой папке игры."
                : "Отсутствует файлов: " + lastReadiness.MissingFileCount +
                  "; повреждено или не совпадает с манифестом: " + lastReadiness.InvalidFileCount + ".";

            throw new InvalidOperationException(
                "Офлайн-запуск невозможен: " + detail + Environment.NewLine +
                "Для первой установки или восстановления файлов один раз подключись к интернету, установи выбранную версию, затем её можно запускать без сети.");
        }

        var installedId = await installOnlineAsync();
        if (string.IsNullOrWhiteSpace(installedId))
            throw new InvalidOperationException("Установщик не вернул идентификатор версии Minecraft.");

        installedId = installedId.Trim();
        var installedReadiness = await inspectLocalVersionAsync(installedId);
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

        return new OfflineLaunchPreparationResult(
            installedId,
            InstalledOnline: true,
            installedReadiness);
    }
}
