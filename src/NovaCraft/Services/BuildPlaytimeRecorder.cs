using NovaCraft.Builds;

namespace NovaCraft.Services;

/// <summary>
/// Persists per-build launch time and elapsed sessions into builds.json.
/// Session duration can only be recorded while NovaCraft remains alive to receive
/// the child process Exited event; launch time is recorded immediately at start.
/// </summary>
public static class BuildPlaytimeRecorder
{
    private const long MaximumPlaytimeSeconds = 10L * 365 * 24 * 60 * 60;

    public static bool RecordStarted(
        string buildsFilePath,
        string buildId,
        DateTimeOffset startedUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(buildsFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildId);

        var store = new BuildProfileStore(buildsFilePath);
        var builds = store.Load().ToList();
        var profile = builds.FirstOrDefault(item =>
            string.Equals(item.Id, buildId, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
            return false;

        profile.LastPlayedUtc = startedUtc.ToUniversalTime();
        store.Save(builds);
        return true;
    }

    public static bool RecordEnded(
        string buildsFilePath,
        string buildId,
        DateTimeOffset startedUtc,
        DateTimeOffset endedUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(buildsFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildId);

        var elapsed = endedUtc - startedUtc;
        if (elapsed < TimeSpan.Zero)
            return false;

        var seconds = (long)Math.Floor(elapsed.TotalSeconds);
        if (seconds <= 0)
            return true;

        var store = new BuildProfileStore(buildsFilePath);
        var builds = store.Load().ToList();
        var profile = builds.FirstOrDefault(item =>
            string.Equals(item.Id, buildId, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
            return false;

        profile.TotalPlayTimeSeconds = Math.Min(
            MaximumPlaytimeSeconds,
            profile.TotalPlayTimeSeconds > MaximumPlaytimeSeconds - seconds
                ? MaximumPlaytimeSeconds
                : profile.TotalPlayTimeSeconds + seconds);
        profile.LastPlayedUtc ??= startedUtc.ToUniversalTime();
        store.Save(builds);
        return true;
    }
}
