namespace NovaCraft.Builds;

public static class BuildProfileLaunch
{
    internal static void Apply(LauncherSettings settings, BuildProfile build)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(build);

        settings.LastVersion = build.MinecraftVersion;
        settings.ModLoader = build.Loader;
        settings.GameDirectory = build.GameDirectory;
        settings.MaximumRamMb = build.MaximumRamMb;
        settings.FpsBoost = build.FpsBoost;
        settings.JavaPathOverride = build.JavaPathOverride;
        settings.ExtraJvmArguments = build.ExtraJvmArguments;
        settings.ScreenWidth = build.ScreenWidth;
        settings.ScreenHeight = build.ScreenHeight;
        settings.FullScreen = build.FullScreen;

        if (build.AccountProfileInitialized)
        {
            var profiles = settings.OfflineProfiles ?? new List<OfflineProfile>();
            var selectedProfile = profiles.FirstOrDefault(profile =>
                string.Equals(profile.Id, build.AccountProfileId, StringComparison.OrdinalIgnoreCase));
            if (selectedProfile is null && profiles.Count > 0)
            {
                selectedProfile = profiles[0];
                build.AccountProfileId = selectedProfile.Id;
            }

            if (selectedProfile is not null)
            {
                settings.ActiveProfileId = selectedProfile.Id;
                settings.Username = selectedProfile.Username;
            }
        }

        settings.ActiveBuildId = build.Id;
        settings.ActiveInstanceId = build.Id;
    }

    internal static void Capture(LauncherSettings settings, BuildProfile build)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(build);

        build.MaximumRamMb = settings.MaximumRamMb;
        build.FpsBoost = settings.FpsBoost;
        build.JavaPathOverride = settings.JavaPathOverride;
        build.ExtraJvmArguments = settings.ExtraJvmArguments;
        build.ScreenWidth = settings.ScreenWidth;
        build.ScreenHeight = settings.ScreenHeight;
        build.FullScreen = settings.FullScreen;
        build.RuntimeSettingsInitialized = true;
        build.AccountProfileId = settings.ActiveProfileId;
        build.AccountProfileInitialized = true;
    }
}
