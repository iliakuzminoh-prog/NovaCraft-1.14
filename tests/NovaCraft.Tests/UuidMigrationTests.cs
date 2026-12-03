using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class UuidMigrationTests
{
    // Output of the previous C# implementation: new Guid(MD5("OfflinePlayer:NovaPlayer")).ToString().
    const string LegacyNovaPlayer = "4dad07a8-2fba-9e0b-2f4f-7e553fc44e6e";

    [Fact]
    public void LegacyGuidUuidMatchesPreviousNovaCraftImplementation()
    {
        Assert.Equal(LegacyNovaPlayer, OfflineProfileRules.LegacyGuidUuid("NovaPlayer"));
    }

    [Fact]
    public void LegacyGuidUuidIsFlaggedForMigration()
    {
        Assert.True(OfflineProfileRules.IsLegacyOrInvalidUuid("NovaPlayer", LegacyNovaPlayer));
        Assert.True(OfflineProfileRules.IsLegacyOrInvalidUuid("NovaPlayer", LegacyNovaPlayer.ToUpperInvariant()));
    }

    [Fact]
    public void CanonicalUuidIsNotFlagged()
    {
        var canonical = OfflineProfileRules.OfflineUuid("NovaPlayer");
        Assert.False(OfflineProfileRules.IsLegacyOrInvalidUuid("NovaPlayer", canonical));
    }

    [Fact]
    public void NameBasedUuidForAnotherNicknameIsPreserved()
    {
        var oldNameUuid = OfflineProfileRules.OfflineUuid("OldNick");
        Assert.False(OfflineProfileRules.IsLegacyOrInvalidUuid("NewNick", oldNameUuid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-uuid")]
    [InlineData("a807ad4dba2f3b9eaf4f7e553fc44e6e")]
    [InlineData("3f2504e0-4f89-41d3-9a0c-0305e82c3301")]
    public void MissingMalformedOrRandomUuidIsFlagged(string? uuid)
    {
        Assert.True(OfflineProfileRules.IsLegacyOrInvalidUuid("NovaPlayer", uuid));
    }

    [Theory]
    [InlineData("a807ad4d-ba2f-3b9e-af4f-7e553fc44e6e", true)]
    [InlineData("a807ad4d-ba2f-4b9e-af4f-7e553fc44e6e", false)]
    [InlineData("a807ad4d-ba2f-3b9e-cf4f-7e553fc44e6e", false)]
    [InlineData("A807AD4D-BA2F-3B9E-AF4F-7E553FC44E6E", true)]
    public void NameBasedUuidFormatChecksVersionAndVariant(string uuid, bool expected)
    {
        Assert.Equal(expected, OfflineProfileRules.HasNameBasedUuidFormat(uuid));
    }

    [Fact]
    public void OfflineUuidControlValueStillMatchesJavaNameUuid()
    {
        Assert.Equal(
            "a807ad4d-ba2f-3b9e-af4f-7e553fc44e6e",
            OfflineProfileRules.OfflineUuid("NovaPlayer"));
    }
}
