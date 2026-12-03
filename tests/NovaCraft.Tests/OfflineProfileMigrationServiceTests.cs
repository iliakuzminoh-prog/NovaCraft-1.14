using NovaCraft;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class OfflineProfileMigrationServiceTests
{
    const string LegacyNovaPlayer = "4dad07a8-2fba-9e0b-2f4f-7e553fc44e6e";

    [Fact]
    public void UserCanKeepLegacyUuid()
    {
        var profile = new OfflineProfile { Username = "NovaPlayer", Uuid = LegacyNovaPlayer };
        var promptCalled = false;

        var changed = OfflineProfileMigrationService.MigrateProfiles(
            new[] { profile },
            (name, oldUuid, canonical) =>
            {
                promptCalled = true;
                Assert.Equal("NovaPlayer", name);
                Assert.Equal(LegacyNovaPlayer, oldUuid);
                Assert.Equal(OfflineProfileRules.OfflineUuid("NovaPlayer"), canonical);
                return true;
            });

        Assert.True(changed);
        Assert.True(promptCalled);
        Assert.Equal(LegacyNovaPlayer, profile.Uuid);
        Assert.Equal(LegacyNovaPlayer, profile.LegacyUuid);
        Assert.True(profile.LegacyUuidDecisionMade);
    }

    [Fact]
    public void ChoosingCanonicalUuidRetainsOldUuidForRecovery()
    {
        var profile = new OfflineProfile { Username = "NovaPlayer", Uuid = LegacyNovaPlayer };

        OfflineProfileMigrationService.MigrateProfiles(new[] { profile }, (_, _, _) => false);

        Assert.Equal(OfflineProfileRules.OfflineUuid("NovaPlayer"), profile.Uuid);
        Assert.Equal(LegacyNovaPlayer, profile.LegacyUuid);
        Assert.True(profile.LegacyUuidDecisionMade);
    }

    [Fact]
    public void MalformedUuidIsReplacedButPreservedAsLegacyData()
    {
        const string malformed = "broken-uuid-value";
        var profile = new OfflineProfile { Username = "NovaPlayer", Uuid = malformed };
        var promptCalled = false;

        OfflineProfileMigrationService.MigrateProfiles(
            new[] { profile },
            (_, _, _) => { promptCalled = true; return true; });

        Assert.False(promptCalled);
        Assert.Equal(OfflineProfileRules.OfflineUuid("NovaPlayer"), profile.Uuid);
        Assert.Equal(malformed, profile.LegacyUuid);
        Assert.True(profile.LegacyUuidDecisionMade);
    }

    [Fact]
    public void ExistingCanonicalUuidIsNotChanged()
    {
        var canonical = OfflineProfileRules.OfflineUuid("NovaPlayer");
        var profile = new OfflineProfile { Username = "NovaPlayer", Uuid = canonical };

        var changed = OfflineProfileMigrationService.MigrateProfiles(new[] { profile }, (_, _, _) => true);

        Assert.True(changed);
        Assert.Equal(canonical, profile.Uuid);
        Assert.Equal(string.Empty, profile.LegacyUuid);
        Assert.True(profile.LegacyUuidDecisionMade);
    }

    [Fact]
    public void PreviouslyDecidedProfileIsNeverChangedOrPromptedAgain()
    {
        var profile = new OfflineProfile
        {
            Username = "NovaPlayer",
            Uuid = LegacyNovaPlayer,
            LegacyUuid = "saved-before",
            LegacyUuidDecisionMade = true
        };

        var changed = OfflineProfileMigrationService.MigrateProfiles(
            new[] { profile },
            (_, _, _) => throw new InvalidOperationException("The saved choice must not be prompted again."));

        Assert.False(changed);
        Assert.Equal(LegacyNovaPlayer, profile.Uuid);
        Assert.Equal("saved-before", profile.LegacyUuid);
    }
}
