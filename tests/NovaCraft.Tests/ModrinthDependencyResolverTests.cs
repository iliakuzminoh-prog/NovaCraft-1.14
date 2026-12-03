using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ModrinthDependencyResolverTests
{
    [Fact]
    public async Task GetBestCompatibleProjectVersionAsync_PrefersReleaseAndUsesOfficialApi()
    {
        var versions = new JsonArray(
            CreateVersion("alpha", "project", versionType: "alpha", date: "2026-11-28T00:00:00Z"),
            CreateVersion("release", "project", versionType: "release", date: "2026-10-01T00:00:00Z"));

        using var http = CreateClient(uri =>
        {
            Assert.Equal("api.modrinth.com", uri.Host);
            Assert.Contains("/project/project/version", uri.AbsolutePath);
            return Json(versions);
        });

        var selected = await ModrinthDependencyResolver.GetBestCompatibleProjectVersionAsync(
            http, "project", "1.21.1", "fabric");

        Assert.Equal("release", selected["id"]?.ToString());
    }

    [Fact]
    public async Task ResolveAsync_TraversesNestedRequiredDependenciesAndStopsCycles()
    {
        var root = CreateVersion(
            "root-version",
            "root",
            new JsonArray(Dependency("required", projectId: "dep-a")));
        var depA = CreateVersion(
            "dep-a-version",
            "dep-a",
            new JsonArray(Dependency("required", projectId: "dep-b", versionId: "dep-b-version")));
        var depB = CreateVersion(
            "dep-b-version",
            "dep-b",
            new JsonArray(Dependency("required", projectId: "root", versionId: "root-version")));

        using var http = CreateClient(uri =>
        {
            if (uri.AbsolutePath.EndsWith("/project/dep-a/version", StringComparison.Ordinal))
                return Json(new JsonArray(depA));
            if (uri.AbsolutePath.EndsWith("/version/dep-b-version", StringComparison.Ordinal))
                return Json(depB);
            if (uri.AbsolutePath.EndsWith("/version/root-version", StringComparison.Ordinal))
                return Json(root);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var result = await ModrinthDependencyResolver.ResolveAsync(
            http, "root", root, "1.21.1", "fabric");

        Assert.Equal(3, result.RequiredFiles.Count);
        Assert.Equal(
            new[] { "root", "dep-a", "dep-b" },
            result.RequiredFiles.Select(file => file.ProjectId).ToArray());
        Assert.False(result.RequiredFiles[0].InstalledAsDependency);
        Assert.All(result.RequiredFiles.Skip(1), file => Assert.True(file.InstalledAsDependency));
        Assert.Empty(result.OptionalFiles);
    }

    [Fact]
    public async Task ResolveAsync_SeparatesOptionalIncompatibleAndEmbeddedDependencies()
    {
        var root = CreateVersion(
            "root-version",
            "root",
            new JsonArray(
                Dependency("optional", projectId: "optional-a"),
                Dependency("incompatible", projectId: "bad-project"),
                Dependency("embedded", projectId: "embedded-project")));
        var optionalA = CreateVersion(
            "optional-a-version",
            "optional-a",
            new JsonArray(Dependency("required", projectId: "optional-b", versionId: "optional-b-version")));
        var optionalB = CreateVersion("optional-b-version", "optional-b");

        using var http = CreateClient(uri =>
        {
            if (uri.AbsolutePath.EndsWith("/project/optional-a/version", StringComparison.Ordinal))
                return Json(new JsonArray(optionalA));
            if (uri.AbsolutePath.EndsWith("/version/optional-b-version", StringComparison.Ordinal))
                return Json(optionalB);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var result = await ModrinthDependencyResolver.ResolveAsync(
            http, "root", root, "1.21.1", "fabric");

        Assert.Single(result.RequiredFiles);
        Assert.Equal(
            new[] { "optional-a", "optional-b" },
            result.OptionalFiles.Select(file => file.ProjectId).ToArray());
        Assert.Contains("bad-project", result.IncompatibleDependencies);
        Assert.Equal(1, result.EmbeddedDependenciesSkipped);
    }

    [Fact]
    public async Task ResolveAsync_ReportsRequiredIncompatibilityWithAlreadyInstalledProject()
    {
        var root = CreateVersion(
            "root-version",
            "root",
            new JsonArray(Dependency("incompatible", projectId: "bad-project")));

        using var http = CreateClient(_ =>
            throw new InvalidOperationException("No network request is needed for an incompatible project reference."));

        var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bad-project"] = "installed-bad-version"
        };

        var result = await ModrinthDependencyResolver.ResolveAsync(
            http, "root", root, "1.21.1", "fabric", installed);

        var conflict = Assert.Single(result.InstalledConflicts);
        Assert.Equal("bad-project", conflict.ProjectId);
        Assert.Equal("installed-bad-version", conflict.InstalledVersionId);
        Assert.Equal("root", conflict.SourceProjectId);
        Assert.Empty(result.OptionalInstalledConflicts);
    }

    [Fact]
    public async Task ResolveAsync_KeepsOptionalInstalledConflictsOutOfRequiredBlockers()
    {
        var root = CreateVersion(
            "root-version",
            "root",
            new JsonArray(Dependency("optional", projectId: "optional-project")));
        var optional = CreateVersion(
            "optional-version",
            "optional-project",
            new JsonArray(Dependency("incompatible", projectId: "already-installed")));

        using var http = CreateClient(uri =>
        {
            if (uri.AbsolutePath.EndsWith("/project/optional-project/version", StringComparison.Ordinal))
                return Json(new JsonArray(optional));

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["already-installed"] = "installed-version"
        };

        var result = await ModrinthDependencyResolver.ResolveAsync(
            http, "root", root, "1.21.1", "fabric", installed);

        Assert.Single(result.OptionalFiles);
        Assert.Empty(result.InstalledConflicts);

        var optionalConflict = Assert.Single(result.OptionalInstalledConflicts);
        Assert.Equal("already-installed", optionalConflict.ProjectId);
        Assert.Equal("installed-version", optionalConflict.InstalledVersionId);
        Assert.Equal("optional-project", optionalConflict.SourceProjectId);
    }

    [Fact]
    public void SelectBestCompatibleVersion_PrefersReleaseToNewerBetaAndAlpha()
    {
        var versions = new JsonArray(
            CreateVersion("alpha-new", "project", versionType: "alpha", date: "2026-11-28T00:00:00Z"),
            CreateVersion("beta-newer", "project", versionType: "beta", date: "2026-11-27T00:00:00Z"),
            CreateVersion("release-older", "project", versionType: "release", date: "2026-10-01T00:00:00Z"));

        var selected = ModrinthDependencyResolver.SelectBestCompatibleVersion(
            versions, "1.21.1", "fabric");

        Assert.Equal("release-older", selected["id"]?.ToString());
    }

    [Fact]
    public async Task ResolveAsync_RejectsPinnedVersionIncompatibleWithSelectedGameVersion()
    {
        var root = CreateVersion(
            "root-version",
            "root",
            new JsonArray(Dependency("required", projectId: "dep", versionId: "dep-version")));
        var incompatible = CreateVersion(
            "dep-version",
            "dep",
            gameVersion: "1.20.1");

        using var http = CreateClient(uri =>
        {
            if (uri.AbsolutePath.EndsWith("/version/dep-version", StringComparison.Ordinal))
                return Json(incompatible);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ModrinthDependencyResolver.ResolveAsync(http, "root", root, "1.21.1", "fabric"));
    }

    [Fact]
    public async Task ResolveAsync_SkipsDependencyAlreadyRecordedInInstanceManifest()
    {
        var root = CreateVersion(
            "root-version",
            "root",
            new JsonArray(Dependency("required", projectId: "dep", versionId: "dep-version")));
        var dep = CreateVersion("dep-version", "dep");

        using var http = CreateClient(uri =>
        {
            if (uri.AbsolutePath.EndsWith("/version/dep-version", StringComparison.Ordinal))
                return Json(dep);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["dep"] = "dep-version"
        };

        var result = await ModrinthDependencyResolver.ResolveAsync(
            http, "root", root, "1.21.1", "fabric", installed);

        Assert.Single(result.RequiredFiles);
        Assert.Equal("root", result.RequiredFiles[0].ProjectId);
    }

    [Fact]
    public async Task ResolveAsync_ReportsRequiredExternalDependencyInsteadOfSilentlyDroppingIt()
    {
        var root = CreateVersion(
            "root-version",
            "root",
            new JsonArray(new JsonObject
            {
                ["dependency_type"] = "required",
                ["file_name"] = "external-library.jar"
            }));

        using var http = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var result = await ModrinthDependencyResolver.ResolveAsync(
            http, "root", root, "1.21.1", "fabric");

        Assert.Single(result.UnresolvedRequired);
        Assert.Equal("external-library.jar", result.UnresolvedRequired[0].FileName);
    }

    [Fact]
    public async Task ResolveAsync_RejectsDifferentPinnedVersionsOfTheSameProject()
    {
        var root = CreateVersion(
            "root-version",
            "root",
            new JsonArray(
                Dependency("required", projectId: "same-project", versionId: "same-v1"),
                Dependency("required", projectId: "same-project", versionId: "same-v2")));
        var first = CreateVersion("same-v1", "same-project");
        var second = CreateVersion("same-v2", "same-project", versionNumber: "2.0");

        using var http = CreateClient(uri =>
        {
            if (uri.AbsolutePath.EndsWith("/version/same-v1", StringComparison.Ordinal))
                return Json(first);
            if (uri.AbsolutePath.EndsWith("/version/same-v2", StringComparison.Ordinal))
                return Json(second);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ModrinthDependencyResolver.ResolveAsync(http, "root", root, "1.21.1", "fabric"));
    }

    [Fact]
    public async Task ResolveAsync_RejectsFilesOutsideOfficialCdn()
    {
        var root = CreateVersion(
            "root-version",
            "root",
            new JsonArray(Dependency("required", projectId: "dep", versionId: "dep-version")));
        var dep = CreateVersion(
            "dep-version",
            "dep",
            downloadUrl: "https://example.org/dep.jar");

        using var http = CreateClient(uri =>
        {
            if (uri.AbsolutePath.EndsWith("/version/dep-version", StringComparison.Ordinal))
                return Json(dep);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        await Assert.ThrowsAsync<System.Security.SecurityException>(() =>
            ModrinthDependencyResolver.ResolveAsync(http, "root", root, "1.21.1", "fabric"));
    }

    private static JsonObject CreateVersion(
        string id,
        string projectId,
        JsonArray? dependencies = null,
        string gameVersion = "1.21.1",
        string loader = "fabric",
        string versionType = "release",
        string date = "2026-01-01T00:00:00Z",
        string versionNumber = "1.0",
        string downloadUrl = "https://cdn.modrinth.com/test.jar")
    {
        var hash = new string(projectId.Length % 2 == 0 ? 'a' : 'b', 128);
        return new JsonObject
        {
            ["id"] = id,
            ["project_id"] = projectId,
            ["version_number"] = versionNumber,
            ["version_type"] = versionType,
            ["date_published"] = date,
            ["game_versions"] = new JsonArray(JsonValue.Create(gameVersion)),
            ["loaders"] = new JsonArray(JsonValue.Create(loader)),
            ["files"] = new JsonArray(new JsonObject
            {
                ["primary"] = true,
                ["filename"] = projectId + ".jar",
                ["url"] = downloadUrl,
                ["hashes"] = new JsonObject { ["sha512"] = hash },
                ["size"] = 1024
            }),
            ["dependencies"] = dependencies ?? new JsonArray()
        };
    }

    private static JsonObject Dependency(
        string type,
        string? projectId = null,
        string? versionId = null) =>
        new()
        {
            ["dependency_type"] = type,
            ["project_id"] = projectId,
            ["version_id"] = versionId
        };

    private static HttpClient CreateClient(Func<Uri, HttpResponseMessage> respond) =>
        new(new StubHandler(respond));

    private static HttpResponseMessage Json(JsonNode node) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(respond(
                request.RequestUri ?? throw new InvalidOperationException("Request URI is missing.")));
    }
}
