using NovaCraft;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ModrinthModInstallWorkflowTests
{
    [Fact]
    public void BuildReviewTextIncludesRequiredOptionalAndIntegrityCaveat()
    {
        var required = new ModrinthInstallableFile(
            "root", "root-v1", "1.0", "root.jar",
            new Uri("https://cdn.modrinth.com/root.jar"),
            new string('a', 128), 512, false);
        var optional = new ModrinthInstallableFile(
            "optional", "optional-v1", "2.0", "optional.jar",
            new Uri("https://cdn.modrinth.com/optional.jar"),
            new string('b', 128), 512, true);
        var resolution = new ModrinthDependencyResolution(
            new[] { required }, new[] { optional },
            new[] { "conflicting-mod" },
            Array.Empty<ModrinthDependencyIssue>(),
            new[] { new ModrinthDependencyIssue("missing", null, "optional", "not compatible") },
            2);

        var text = ModrinthModInstallWorkflow.BuildReviewText(
            "Example Mod", "1.21.1", "fabric", resolution);

        Assert.Contains("Example Mod", text);
        Assert.Contains("root.jar", text);
        Assert.Contains("optional.jar", text);
        Assert.Contains("Обнаружены несовместимости", text);
        Assert.Contains("не будут установлены", text);
        Assert.Contains("SHA-512", text);
        Assert.Contains("не гарантирует отсутствие вредоносного кода", text);
    }

    [Fact]
    public void BuildBlockingConflictTextStopsInstallWhenRequiredProjectConflictsWithInstalledMod()
    {
        var resolution = new ModrinthDependencyResolution(
            Array.Empty<ModrinthInstallableFile>(),
            Array.Empty<ModrinthInstallableFile>(),
            new[] { "conflicting-mod" },
            Array.Empty<ModrinthDependencyIssue>(),
            Array.Empty<ModrinthDependencyIssue>(),
            0)
        {
            InstalledConflicts = new[]
            {
                new ModrinthInstalledIncompatibility(
                    "conflicting-mod",
                    "Conflicting Mod",
                    "requested-project",
                    "installed-version")
            }
        };

        var message = ModrinthModInstallWorkflow.BuildBlockingConflictText(resolution);

        Assert.NotNull(message);
        Assert.Contains("Установка остановлена", message);
        Assert.Contains("conflicting-mod", message);
        Assert.Contains("installed-version", message);
        Assert.Contains("Файлы сборки не изменялись", message);
    }

    [Fact]
    public void BuildBlockingConflictTextAllowsRequiredInstallWhenOnlyOptionalConflictsExist()
    {
        var resolution = new ModrinthDependencyResolution(
            Array.Empty<ModrinthInstallableFile>(),
            new[]
            {
                new ModrinthInstallableFile(
                    "optional-project", "optional-version", "1.0", "optional.jar",
                    new Uri("https://cdn.modrinth.com/optional.jar"),
                    new string('d', 128), 512, true)
            },
            new[] { "conflicting-mod" },
            Array.Empty<ModrinthDependencyIssue>(),
            Array.Empty<ModrinthDependencyIssue>(),
            0)
        {
            OptionalInstalledConflicts = new[]
            {
                new ModrinthInstalledIncompatibility(
                    "conflicting-mod",
                    "Conflicting Mod",
                    "optional-project",
                    "installed-version")
            }
        };

        Assert.Null(ModrinthModInstallWorkflow.BuildBlockingConflictText(resolution));

        var review = ModrinthModInstallWorkflow.BuildReviewText(
            "Example", "1.21.1", "fabric", resolution);

        Assert.Contains("Необязательные зависимости пропущены из-за конфликтов", review);
        Assert.Contains("conflicting-mod", review);
    }

    [Fact]
    public void BuildReviewTextTruncatesLongFileLists()
    {
        var files = Enumerable.Range(0, 20)
            .Select(index => new ModrinthInstallableFile(
                "project-" + index, "version-" + index, "1.0",
                "mod-" + index + ".jar",
                new Uri("https://cdn.modrinth.com/mod-" + index + ".jar"),
                new string('c', 128), 512, true))
            .ToArray();
        var resolution = new ModrinthDependencyResolution(
            files, Array.Empty<ModrinthInstallableFile>(),
            Array.Empty<string>(), Array.Empty<ModrinthDependencyIssue>(),
            Array.Empty<ModrinthDependencyIssue>(), 0);

        var text = ModrinthModInstallWorkflow.BuildReviewText(
            "Many Mods", "1.21.1", "fabric", resolution);

        Assert.Contains("… и ещё 6", text);
        Assert.DoesNotContain("mod-19.jar", text);
    }
}
