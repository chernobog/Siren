namespace Siren.Core.Tracking;

public static class CastEligibilityEvaluator
{
    public static bool IsEligibleNpc(
        bool isBattleNpc,
        bool isCombatant,
        bool isPartyOrAllianceMember,
        bool isDead,
        bool isTargetable,
        bool ignoreUntargetable)
    {
        if (!isBattleNpc || !isCombatant || isPartyOrAllianceMember || isDead)
        {
            return false;
        }

        if (ignoreUntargetable && !isTargetable)
        {
            return false;
        }

        return true;
    }
}
