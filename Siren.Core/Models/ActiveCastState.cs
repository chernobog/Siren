namespace Siren.Core.Models;

public sealed record ActiveCastState(
    uint EntityId,
    string CasterName,
    uint ActionId,
    string ActionName,
    uint ActionIconId,
    DamageType DamageType,
    bool IsInterruptible,
    float CurrentCastTime,
    float TotalCastTime,
    string? CastTargetName,
    WatchSourceFlags Sources)
{
    public float RemainingSeconds => Math.Max(0f, TotalCastTime - CurrentCastTime);

    public float Progress => TotalCastTime > 0f
        ? Math.Clamp(CurrentCastTime / TotalCastTime, 0f, 1f)
        : 0f;
}
