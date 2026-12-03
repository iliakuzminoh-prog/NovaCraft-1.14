using NovaCraft.Services;

namespace NovaCraft;

public static class OfflineProfileMigrationService
{
    public static bool MigrateProfiles(
        IEnumerable<OfflineProfile> profiles,
        Func<string, string, string, bool>? keepLegacyUuid = null)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var changed = false;

        foreach (var profile in profiles)
        {
            if (profile is null || profile.LegacyUuidDecisionMade)
                continue;

            var canonicalUuid = OfflineProfileRules.OfflineUuid(profile.Username);
            if (!OfflineProfileRules.IsLegacyOrInvalidUuid(profile.Username, profile.Uuid))
            {
                profile.LegacyUuidDecisionMade = true;
                changed = true;
                continue;
            }

            var oldUuid = profile.Uuid;
            if (Guid.TryParse(oldUuid, out _))
            {
                var keepOld = keepLegacyUuid is not null
                    ? keepLegacyUuid(profile.Username, oldUuid!, canonicalUuid)
                    : ConfirmKeepLegacyUuid(profile.Username, oldUuid!, canonicalUuid);

                profile.LegacyUuid = oldUuid!;
                profile.Uuid = keepOld ? oldUuid! : canonicalUuid;
            }
            else
            {
                // Keep malformed legacy data for diagnostics and recovery instead of silently discarding it.
                profile.LegacyUuid = oldUuid ?? string.Empty;
                profile.Uuid = canonicalUuid;
            }

            profile.LegacyUuidDecisionMade = true;
            changed = true;
        }

        return changed;
    }

    private static bool ConfirmKeepLegacyUuid(string username, string oldUuid, string canonicalUuid)
    {
        var choice = MessageBox.Show(
            "У профиля «" + username + "» найден старый или некорректный офлайн-UUID.\n\n" +
            "Старый UUID: " + oldUuid + "\n" +
            "Корректный UUID Minecraft: " + canonicalUuid + "\n\n" +
            "Да — оставить старый UUID для доступа к прежним данным на серверах, где он использовался.\n" +
            "Нет — перейти на UUID, рассчитанный по алгоритму Minecraft. Старое значение всё равно останется сохранено.",
            "Миграция UUID профиля",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        return choice == DialogResult.Yes;
    }
}
