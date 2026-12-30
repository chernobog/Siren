namespace Siren.Core.Models;

public sealed record CastSnapshot(
    uint EntityId,
    ulong GameObjectId,
    string CasterName,
    uint MaxHp,
    bool InCombat,
    bool IsCasting,
    uint ActionId,
    string ActionName,
    uint ActionIconId,
    DamageType DamageType,
    bool IsInterruptible,
    float CurrentCastTime,
    float TotalCastTime,
    string? CastTargetName,
    WatchSourceFlags Sources);
