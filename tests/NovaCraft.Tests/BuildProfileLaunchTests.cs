using NovaCraft.Builds;

namespace NovaCraft.Tests;

public sealed class BuildProfileLaunchTests
{
    [Fact]
    public void Apply_UsesSelectedBuildDirectoryAndRuntimeSettings()
    {
        var settings = new LauncherSettings
        {
            GameDirectory = "old",
            LastVersion = "old-version",
            ModLoader = "vanilla",
            MaximumRamMb = 1024,
            FpsBoost = false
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
            RuntimeSettingsInitialized = true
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
        Assert.Equal(build.Id, settings.ActiveBuildId);
        Assert.Equal(build.Id, settings.ActiveInstanceId);
    }
}
