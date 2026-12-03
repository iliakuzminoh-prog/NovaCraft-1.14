using NovaCraft.Builds;

namespace NovaCraft.Tests;

public sealed class BuildProfileLaunchTests
{
    [Fact]
    public void Apply_FallsBackToFirstExistingAccountWhenSavedAccountWasDeleted()
    {
        var firstProfile = new OfflineProfile
        {
            Id = "11111111111111111111111111111111",
            Username = "NovaTester"
        };
        var settings = new LauncherSettings
        {
            OfflineProfiles = new List<OfflineProfile> { firstProfile },
            ActiveProfileId = "22222222222222222222222222222222",
            Username = "OldName"
        };
        var build = new BuildProfile
        {
            Id = "33333333333333333333333333333333",
            AccountProfileId = "44444444444444444444444444444444",
            AccountProfileInitialized = true
        };

        BuildProfileLaunch.Apply(settings, build);

        Assert.Equal(firstProfile.Id, settings.ActiveProfileId);
        Assert.Equal(firstProfile.Username, settings.Username);
        Assert.Equal(firstProfile.Id, build.AccountProfileId);
    }

    [Fact]
    public void Capture_StoresCurrentRuntimeAndAccountSettingsInBuild()
    {
        var settings = new LauncherSettings
        {
            MaximumRamMb = 3072,
            FpsBoost = true,
            JavaPathOverride = Path.Combine(Path.GetTempPath(), "java", "bin", "javaw.exe"),
            ExtraJvmArguments = "-XX:+UseG1GC -Dprofile=captured",
            ScreenWidth = 1920,
            ScreenHeight = 1080,
            FullScreen = true,
            ActiveProfileId = "22222222222222222222222222222222"
        };
        var build = new BuildProfile();

        BuildProfileLaunch.Capture(settings, build);

        Assert.Equal(3072, build.MaximumRamMb);
        Assert.True(build.FpsBoost);
        Assert.Equal(settings.JavaPathOverride, build.JavaPathOverride);
        Assert.Equal(settings.ExtraJvmArguments, build.ExtraJvmArguments);
        Assert.Equal(1920, build.ScreenWidth);
        Assert.Equal(1080, build.ScreenHeight);
        Assert.True(build.FullScreen);
        Assert.True(build.RuntimeSettingsInitialized);
        Assert.Equal(settings.ActiveProfileId, build.AccountProfileId);
        Assert.True(build.AccountProfileInitialized);
    }

    [Fact]
    public void Apply_UsesSelectedBuildDirectoryAndRuntimeSettings()
    {
        var settings = new LauncherSettings
        {
            GameDirectory = "old",
            LastVersion = "old-version",
            ModLoader = "vanilla",
            MaximumRamMb = 1024,
            FpsBoost = false,
            OfflineProfiles = new List<OfflineProfile>
            {
                new()
                {
                    Id = "11111111111111111111111111111111",
                    Username = "NovaTester"
                }
            }
        };

        var build = new BuildProfile
        {
            Name = "Forge test",
            MinecraftVersion = "1.20.1",
            Loader = "forge",
            GameDirectory = Path.Combine(Path.GetTempPath(), "NovaCraft-test-instance"),
            MaximumRamMb = 4096,
            FpsBoost = true,
            JavaPathOverride = Path.Combine(Path.GetTempPath(), "java", "bin", "javaw.exe"),
            ExtraJvmArguments = "-XX:+UseG1GC -Dprofile=test",
            ScreenWidth = 1600,
            ScreenHeight = 900,
            FullScreen = true,
            RuntimeSettingsInitialized = true,
            AccountProfileId = "11111111111111111111111111111111",
            AccountProfileInitialized = true
        };

        BuildProfileLaunch.Apply(settings, build);

        Assert.Equal(build.GameDirectory, settings.GameDirectory);
        Assert.Equal(build.MinecraftVersion, settings.LastVersion);
        Assert.Equal(build.Loader, settings.ModLoader);
        Assert.Equal(build.MaximumRamMb, settings.MaximumRamMb);
        Assert.Equal(build.FpsBoost, settings.FpsBoost);
        Assert.Equal(build.JavaPathOverride, settings.JavaPathOverride);
        Assert.Equal(build.ExtraJvmArguments, settings.ExtraJvmArguments);
        Assert.Equal(build.ScreenWidth, settings.ScreenWidth);
        Assert.Equal(build.ScreenHeight, settings.ScreenHeight);
        Assert.Equal(build.FullScreen, settings.FullScreen);
        Assert.Equal(build.AccountProfileId, settings.ActiveProfileId);
        Assert.Equal("NovaTester", settings.Username);
        Assert.Equal(build.Id, settings.ActiveBuildId);
        Assert.Equal(build.Id, settings.ActiveInstanceId);
    }
}
