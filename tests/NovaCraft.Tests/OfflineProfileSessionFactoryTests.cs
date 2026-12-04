using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class OfflineProfileSessionFactoryTests
{
    [Fact]
    public void CreateUsesCmlLibOfflineSessionAndPreservesProfileIdentity()
    {
        const string username = "NovaPlayer";
        const string uuid = "123e4567-e89b-32d3-a456-426614174000";

        var session = OfflineProfileSessionFactory.Create(username, uuid);

        Assert.Equal(username, session.Username);
        Assert.Equal(uuid, session.UUID);
        Assert.False(string.IsNullOrWhiteSpace(session.AccessToken));
    }

    [Theory]
    [InlineData("", "123e4567-e89b-32d3-a456-426614174000")]
    [InlineData("NovaPlayer", "")]
    [InlineData("NovaPlayer", "not-a-guid")]
    public void CreateRejectsInvalidIdentity(string username, string uuid)
    {
        Assert.Throws<ArgumentException>(() =>
            OfflineProfileSessionFactory.Create(username, uuid));
    }
}
