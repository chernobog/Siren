using Siren.Core.Config;
using Siren.Core.Models;

namespace Siren.Core.Tracking;

public static class ZoneFilterEvaluator
{
    public static bool IsCastTrackingMuted(ZoneContext zone, SirenSettings settings, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(settings);

        if (zone.TerritoryId != 0 && settings.MutedTerritoryIds.Contains(zone.TerritoryId))
        {
            reason = "Zone muted";
            return true;
        }

        if (settings.MuteInHighEndDutiesOnly && zone.IsHighEndDuty)
        {
            reason = "High-end duty muted";
            return true;
        }

        var categoryMuted = zone.Category switch
        {
            DutyCategory.OpenWorld => settings.MuteInOpenWorld,
            DutyCategory.Dungeon => settings.MuteInDungeons,
            DutyCategory.Trial => settings.MuteInTrials,
            DutyCategory.Raid => settings.MuteInRaids,
            DutyCategory.Ultimate => settings.MuteInUltimates,
            DutyCategory.DeepOrVariantDungeon => settings.MuteInDeepAndVariantDungeons,
            DutyCategory.FieldOperation => settings.MuteInFieldOperations,
            DutyCategory.PvP => settings.MuteInPvP,
            _ => false,
        };

        if (categoryMuted)
        {
            reason = $"{ZoneContext.GetCategoryLabel(zone.Category)} muted";
            return true;
        }

        reason = null;
        return false;
    }

    public static void ApplyCactbotDutyPreset(SirenSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.MuteInTrials = true;
        settings.MuteInRaids = true;
        settings.MuteInUltimates = true;
    }

    public static void ClearDutyFilters(SirenSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.AnnounceInterruptibleOnly = false;
        settings.MuteInOpenWorld = false;
        settings.MuteInDungeons = false;
        settings.MuteInTrials = false;
        settings.MuteInRaids = false;
        settings.MuteInUltimates = false;
        settings.MuteInDeepAndVariantDungeons = false;
        settings.MuteInFieldOperations = false;
        settings.MuteInPvP = false;
        settings.MuteInHighEndDutiesOnly = false;
    }
}
