namespace NovaCraft.Services;

/// <summary>
/// Serializes Modrinth-managed file mutations inside one mods directory.
/// </summary>
internal static class ModrinthModFileOperationGate
{
    internal static readonly SemaphoreSlim Gate = new(1, 1);
}
