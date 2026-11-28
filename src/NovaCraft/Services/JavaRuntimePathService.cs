namespace NovaCraft.Services;

public static class JavaRuntimePathService
{
    public static string? ResolveForLaunch(string? customJavaPath, string? autoDetectedJavaPath)
    {
        if (!string.IsNullOrWhiteSpace(customJavaPath))
            return ValidateCustomPath(customJavaPath);

        if (string.IsNullOrWhiteSpace(autoDetectedJavaPath))
            throw new FileNotFoundException(
                "CmlLib не обнаружил Java runtime для выбранной версии. Подготовь Minecraft + Java или укажи собственный java.exe.");

        var automatic = Path.GetFullPath(autoDetectedJavaPath);
        if (!File.Exists(automatic))
            throw new FileNotFoundException("Автоматически выбранный CmlLib Java runtime не найден.", automatic);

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

        return fullPath;
    }
}
