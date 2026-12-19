using System.Net;
using System.Text;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ElyByAuthClientTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> respond;

        public FakeHandler(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> respond)
        {
            this.respond = respond;
        }

        public List<(string Path, string Body)> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.AbsolutePath, body));
            var (status, text) = respond(request);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(text, Encoding.UTF8, "application/json"),
            };
        }
    }

    private static ElyByAuthClient CreateClient(FakeHandler handler)
    {
        var http = new HttpClient(handler);
        return new ElyByAuthClient(http, new Uri("https://authserver.example.invalid"));
    }

    private const string SuccessBody =
        "{\"accessToken\":\"access-1\",\"clientToken\":\"client-1\"," +
        "\"availableProfiles\":[{\"id\":\"0123456789abcdef0123456789abcdef\",\"name\":\"Steve\"}]," +
        "\"selectedProfile\":{\"id\":\"0123456789abcdef0123456789abcdef\",\"name\":\"Steve\"}}";

    [Fact]
    public async Task AuthenticateReturnsSessionAndSendsClientToken()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, SuccessBody));
        var client = CreateClient(handler);

        var session = await client.AuthenticateAsync("steve", "secret", "client-1");

        Assert.Equal("access-1", session.AccessToken);
        Assert.Equal("client-1", session.ClientToken);
        Assert.NotNull(session.SelectedProfile);
        Assert.Equal("Steve", session.SelectedProfile!.Name);
        Assert.Equal("/auth/authenticate", handler.Requests[0].Path);
        Assert.Contains("\"clientToken\":\"client-1\"", handler.Requests[0].Body);
    }

    [Fact]
    public async Task AuthenticateWithWrongPasswordIsInvalidCredentials()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.Forbidden,
            "{\"error\":\"ForbiddenOperationException\",\"errorMessage\":\"Invalid credentials. Invalid username or password.\"}"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ElyByAuthException>(() => client.AuthenticateAsync("steve", "bad", "client-1"));

        Assert.Equal(ElyByAuthErrorKind.InvalidCredentials, ex.Kind);
    }

    [Fact]
    public async Task AuthenticateWithTwoFactorAccountAsksForCode()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.Forbidden,
            "{\"error\":\"ForbiddenOperationException\",\"errorMessage\":\"Account protected with two factor auth.\"}"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ElyByAuthException>(() => client.AuthenticateAsync("steve", "pw", "client-1"));

        Assert.Equal(ElyByAuthErrorKind.TwoFactorRequired, ex.Kind);
    }

    [Fact]
    public async Task RefreshWithExpiredTokenIsTokenInvalid()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.Forbidden,
            "{\"error\":\"ForbiddenOperationException\",\"errorMessage\":\"Token expired.\"}"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ElyByAuthException>(() =>
            client.RefreshAsync(new ElyBySession("old", "client-1", null)));

        Assert.Equal(ElyByAuthErrorKind.TokenInvalid, ex.Kind);
        Assert.Equal("/auth/refresh", handler.Requests[0].Path);
    }

    [Fact]
    public async Task ValidateReturnsTrueForEmptySuccessBody()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.NoContent, string.Empty));
        var client = CreateClient(handler);

        Assert.True(await client.ValidateAsync("access-1"));
    }

    [Fact]
    public async Task ValidateReturnsFalseForExpiredToken()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.Forbidden,
            "{\"error\":\"ForbiddenOperationException\",\"errorMessage\":\"Token expired.\"}"));
        var client = CreateClient(handler);

        Assert.False(await client.ValidateAsync("access-1"));
    }

    [Fact]
    public async Task SignOutSendsCredentialsOnlyToSignoutPath()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.NoContent, string.Empty));
        var client = CreateClient(handler);

        await client.SignOutAsync("steve", "secret");

        Assert.Equal("/auth/signout", handler.Requests[0].Path);
        Assert.Contains("\"password\":\"secret\"", handler.Requests[0].Body);
    }

    [Fact]
    public async Task SuccessWithoutAccessTokenIsUnexpected()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, "{\"clientToken\":\"client-1\"}"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ElyByAuthException>(() => client.AuthenticateAsync("steve", "pw", "client-1"));

        Assert.Equal(ElyByAuthErrorKind.Unexpected, ex.Kind);
    }

    [Fact]
    public async Task ServerErrorWithoutJsonIsUnexpected()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.InternalServerError, "<html>oops</html>"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<ElyByAuthException>(() => client.AuthenticateAsync("steve", "pw", "client-1"));

        Assert.Equal(ElyByAuthErrorKind.Unexpected, ex.Kind);
    }
}
