namespace Siren.Core.Models;

public enum DutyCategory
{
    OpenWorld = 0,
    Dungeon = 1,
    Trial = 2,
    Raid = 3,
    Ultimate = 4,
    DeepOrVariantDungeon = 5,
    FieldOperation = 6,
    PvP = 7,
    OtherDuty = 8,
}

public sealed record ZoneContext(
    uint TerritoryId,
    string ZoneName,
    uint ContentTypeId,
    DutyCategory Category,
    bool IsHighEndDuty)
{
    public static readonly ZoneContext Unknown = new(0, string.Empty, 0, DutyCategory.OpenWorld, false);

    public static DutyCategory ClassifyDutyCategory(uint contentTypeId, bool isPvpZone)
    {
        if (isPvpZone || contentTypeId == 6)
        {
            return DutyCategory.PvP;
        }

        return contentTypeId switch
        {
            0 => DutyCategory.OpenWorld,
            2 => DutyCategory.Dungeon,
            4 => DutyCategory.Trial,
            5 or 37 => DutyCategory.Raid,
            28 => DutyCategory.Ultimate,
            21 or 30 or 39 => DutyCategory.DeepOrVariantDungeon,
            26 or 29 or 38 => DutyCategory.FieldOperation,
            _ => DutyCategory.OtherDuty,
        };
    }

    public static string GetCategoryLabel(DutyCategory category) => category switch
    {
        DutyCategory.OpenWorld => "Open World",
        DutyCategory.Dungeon => "Dungeon",
        DutyCategory.Trial => "Trial",
        DutyCategory.Raid => "Raid",
        DutyCategory.Ultimate => "Ultimate",
        DutyCategory.DeepOrVariantDungeon => "Deep / Variant Dungeon",
        DutyCategory.FieldOperation => "Field Operation",
        DutyCategory.PvP => "PvP",
        _ => "Other Duty",
    };
}
