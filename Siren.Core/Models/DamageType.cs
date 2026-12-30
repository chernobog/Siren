namespace Siren.Core.Models;

public enum DamageType
{
    Unknown = 0,
    Physical = 1,
    Magic = 2,
    Unaspected = 3,
}

public static class DamageTypeMapper
{
    /// <summary>
    /// Maps Lumina AttackType RowId to simplified DamageType.
    /// 1-4: Slash/Pierce/Blunt/Shot (Physical), 5: Magic, 6: Unaspected/Unique, 7-8: Physical/LimitBreak.
    /// </summary>
    public static DamageType FromAttackTypeRowId(uint rowId) => rowId switch
    {
        1 or 2 or 3 or 4 or 7 or 8 => DamageType.Physical,
        5 => DamageType.Magic,
        6 => DamageType.Unaspected,
        _ => DamageType.Unknown,
    };
}
