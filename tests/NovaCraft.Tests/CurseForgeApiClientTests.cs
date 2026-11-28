using System.Net;
using NovaCraft.Services;
using Xunit;

namespace NovaCraft.Tests;

public sealed class CurseForgeApiClientTests
{
    [Fact]
    public async Task SearchAsync_SendsKeyAndProviderFiltersAndRequestedSort()
    {
        var captured = new List<(Uri Uri, string? ApiKey)>();
        var handler = new StubHandler(request =>
        {
            captured.Add((
                request.RequestUri!,
                request.Headers.TryGetValues("x-api-key", out var values) ? values.Single() : null));

            if (request.RequestUri!.AbsolutePath == "/v1/categories")
            {
                return JsonResponse("""
                {
                  "data": [
                    { "id": 6, "name": "Mods", "slug": "mods", "isClass": true },
                    { "id": 4471, "name": "Modpacks", "slug": "modpacks", "isClass": true }
                  ]
                }
                """);
            }

            return JsonResponse("""{ "data": [] }""");
        });
        using var http = new HttpClient(handler);
        var api = new CurseForgeApiClient(http);

        var results = await api.SearchAsync(
            "test-api-key-123456789",
            "sodium",
            modpacks: false,
            gameVersion: "1.21.1",
            loader: "fabric",
            index: 24,
            pageSize: 24,
            sortField: 11);

        Assert.Empty(results);
        Assert.Equal(2, captured.Count);
        Assert.All(captured, request => Assert.Equal("test-api-key-123456789", request.ApiKey));
        Assert.Equal("api.curseforge.com", captured[0].Uri.Host);
        Assert.Equal("/v1/categories", captured[0].Uri.AbsolutePath);
        Assert.Contains("classesOnly=true", captured[0].Uri.Query);

        var search = captured[1].Uri.Query;
        Assert.Contains("gameId=432", search);
        Assert.Contains("classId=6", search);
        Assert.Contains("searchFilter=sodium", search);
        Assert.Contains("gameVersion=1.21.1", search);
        Assert.Contains("modLoaderType=4", search);
        Assert.Contains("index=24", search);
        Assert.Contains("pageSize=24", search);
        Assert.Contains("sortField=11", search);
        Assert.Contains("sortOrder=desc", search);
    }

    [Fact]
    public async Task SearchAsync_RejectsRedirectBeforeFollowingIt()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("https://attacker.example/collect") }
        });
        using var http = new HttpClient(handler);
        var api = new CurseForgeApiClient(http);

        await Assert.ThrowsAsync<System.Security.SecurityException>(
            () => api.SearchAsync(
                "test-api-key-123456789",
                "",
                modpacks: false,
                gameVersion: "1.21.1",
                loader: "fabric"));
    }

    [Theory]
    [InlineData("forge", 1)]
    [InlineData("fabric", 4)]
    [InlineData("quilt", 5)]
    [InlineData("neoforge", 6)]
    [InlineData("vanilla", 0)]
    [InlineData("unknown", 0)]
    public void LoaderTypeId_UsesCurseForgeEnum(string loader, int expected)
    {
        Assert.Equal(expected, CurseForgeApiClient.LoaderTypeId(loader));
    }

    [Fact]
    public void IsAllowedCdnHost_OnlyAllowsExactOfficialHost()
    {
        Assert.True(CurseForgeApiClient.IsAllowedCdnHost("edge.forgecdn.net"));
        Assert.False(CurseForgeApiClient.IsAllowedCdnHost("evil-edge.forgecdn.net"));
        Assert.False(CurseForgeApiClient.IsAllowedCdnHost("edge.forgecdn.net.attacker.example"));
        Assert.False(CurseForgeApiClient.IsAllowedCdnHost("media.forgecdn.net"));
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler(
        Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }
}
