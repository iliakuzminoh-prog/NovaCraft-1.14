using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class OfflineLaunchPreparationServiceTests
{
    [Fact]
    public async Task ReadyLocalVersionSkipsOnlineInstaller()
    {
        var inspections = new List<string>();
        var installCalls = 0;
        var ready = ReadyFileSet();

        var result = await OfflineLaunchPreparationService.EnsureReadyAsync(
            new[] { "1.21.1" },
            networkAvailable: false,
            inspectLocalVersionAsync: id =>
            {
                inspections.Add(id);
                return Task.FromResult<OfflineGameReadiness?>(ready);
            },
            installOnlineAsync: () =>
            {
                installCalls++;
                return Task.FromResult("unexpected");
            });

        Assert.Equal("1.21.1", result.VersionId);
        Assert.False(result.InstalledOnline);
        Assert.Same(ready, result.Readiness);
        Assert.Equal(new[] { "1.21.1" }, inspections);
        Assert.Equal(0, installCalls);
    }

    [Fact]
    public async Task MissingLocalVersionFailsOfflineWithoutCallingInstaller()
    {
        var installCalls = 0;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            OfflineLaunchPreparationService.EnsureReadyAsync(
                new[] { "1.21.1" },
                networkAvailable: false,
                inspectLocalVersionAsync: _ => Task.FromResult<OfflineGameReadiness?>(null),
                installOnlineAsync: () =>
                {
                    installCalls++;
                    return Task.FromResult("1.21.1");
                }));

        Assert.Contains("Офлайн-запуск невозможен", exception.Message);
        Assert.Contains("ещё не установлена", exception.Message);
        Assert.Equal(0, installCalls);
    }

    [Fact]
    public async Task IncompleteLocalVersionFailsOfflineWithFileCounts()
    {
        var installCalls = 0;
        var incomplete = new OfflineGameReadiness(
            TotalFileCount: 12,
            MissingFileCount: 2,
            InvalidFileCount: 1,
            Diagnostics: new[] { "client.jar: отсутствует" });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            OfflineLaunchPreparationService.EnsureReadyAsync(
                new[] { "fabric-loader-0.16.9-1.21.1" },
                networkAvailable: false,
                inspectLocalVersionAsync: _ => Task.FromResult<OfflineGameReadiness?>(incomplete),
                installOnlineAsync: () =>
                {
                    installCalls++;
                    return Task.FromResult("unused");
                }));

        Assert.Contains("Отсутствует файлов: 2", exception.Message);
        Assert.Contains("повреждено", exception.Message);
        Assert.Equal(0, installCalls);
    }

    [Fact]
    public async Task OnlineInstallIsRecheckedBeforeReturningVersion()
    {
        var inspectCalls = new List<string>();
        var installCalls = 0;
        var ready = ReadyFileSet();

        var result = await OfflineLaunchPreparationService.EnsureReadyAsync(
            new[] { "1.20.1" },
            networkAvailable: true,
            inspectLocalVersionAsync: id =>
            {
                inspectCalls.Add(id);
                return Task.FromResult<OfflineGameReadiness?>(
                    id == "1.20.1" ? null : ready);
            },
            installOnlineAsync: () =>
            {
                installCalls++;
                return Task.FromResult("fabric-loader-0.16.9-1.20.1");
            });

        Assert.Equal("fabric-loader-0.16.9-1.20.1", result.VersionId);
        Assert.True(result.InstalledOnline);
        Assert.Same(ready, result.Readiness);
        Assert.Equal(1, installCalls);
        Assert.Equal(new[] { "1.20.1", "fabric-loader-0.16.9-1.20.1" }, inspectCalls);
    }

    [Fact]
    public async Task OnlineInstallIsRejectedWhenFilesRemainIncomplete()
    {
        var installCalls = 0;
        var incomplete = new OfflineGameReadiness(
            TotalFileCount: 10,
            MissingFileCount: 1,
            InvalidFileCount: 0,
            Diagnostics: new[] { "library.jar: отсутствует" });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            OfflineLaunchPreparationService.EnsureReadyAsync(
                Array.Empty<string>(),
                networkAvailable: true,
                inspectLocalVersionAsync: _ => Task.FromResult<OfflineGameReadiness?>(incomplete),
                installOnlineAsync: () =>
                {
                    installCalls++;
                    return Task.FromResult("1.20.1");
                }));

        Assert.Contains("Проверка после установки не пройдена", exception.Message);
        Assert.Equal(1, installCalls);
    }

    [Fact]
    public async Task DuplicateCandidatesAreInspectedOnlyOnce()
    {
        var inspected = new List<string>();
        var incomplete = new OfflineGameReadiness(
            TotalFileCount: 1,
            MissingFileCount: 1,
            InvalidFileCount: 0,
            Diagnostics: Array.Empty<string>());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            OfflineLaunchPreparationService.EnsureReadyAsync(
                new[] { "fabric-loader-0.16.9-1.21.1", "FABRIC-LOADER-0.16.9-1.21.1" },
                networkAvailable: false,
                inspectLocalVersionAsync: id =>
                {
                    inspected.Add(id);
                    return Task.FromResult<OfflineGameReadiness?>(incomplete);
                },
                installOnlineAsync: () => Task.FromResult("unused")));

        Assert.Single(inspected);
    }

    private static OfflineGameReadiness ReadyFileSet() =>
        new(
            TotalFileCount: 4,
            MissingFileCount: 0,
            InvalidFileCount: 0,
            Diagnostics: Array.Empty<string>());
}
