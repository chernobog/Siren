using Siren.Core.Config;
using Siren.Core.Models;
using Siren.Core.Security;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ActionSheet = Lumina.Excel.Sheets.Action;
using TerritoryTypeSheet = Lumina.Excel.Sheets.TerritoryType;

namespace Siren.Game;

public sealed class DalamudCastSource
{
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly ITargetManager targetManager;
    private readonly IObjectTable objectTable;
    private readonly IDataManager dataManager;

    private readonly Dictionary<uint, ActionMetadata> actionCache = [];
    private uint cachedTerritoryId = uint.MaxValue;
    private ZoneContext cachedZoneContext = ZoneContext.Unknown;

    public DalamudCastSource(
        IClientState clientState,
        ICondition condition,
        ITargetManager targetManager,
        IObjectTable objectTable,
        IDataManager dataManager)
    {
        this.clientState = clientState;
        this.condition = condition;
        this.targetManager = targetManager;
        this.objectTable = objectTable;
        this.dataManager = dataManager;
    }

    public ZoneContext GetCurrentZoneContext()
    {
        if (!clientState.IsLoggedIn)
        {
            return ZoneContext.Unknown;
        }

        uint territoryId = clientState.TerritoryType;
        if (territoryId == 0)
        {
            return ZoneContext.Unknown;
        }

        if (territoryId == cachedTerritoryId)
        {
            return cachedZoneContext;
        }

        var zoneName = string.Empty;
        uint contentTypeId = 0;
        var isHighEnd = false;
        var isPvp = false;

        var sheet = dataManager.GetExcelSheet<TerritoryTypeSheet>();
        if (sheet is not null && sheet.TryGetRow(territoryId, out var row))
        {
            isPvp = row.IsPvpZone;

            var cfcRef = row.ContentFinderCondition;
            if (cfcRef.RowId != 0 && cfcRef.ValueNullable is { } cfc)
            {
                contentTypeId = cfc.ContentType.RowId;
                isHighEnd = cfc.HighEndDuty;
                isPvp = isPvp || cfc.PvP;
                zoneName = cfc.Name.ToString();
            }

            if (string.IsNullOrWhiteSpace(zoneName))
            {
                zoneName = row.PlaceName.ValueNullable?.Name.ToString() ?? string.Empty;
            }
        }

        if (string.IsNullOrWhiteSpace(zoneName))
        {
            zoneName = $"Zone #{territoryId}";
        }

        zoneName = TextSanitizer.SanitizeText(zoneName).Trim();
        var context = new ZoneContext(
            territoryId,
            zoneName,
            contentTypeId,
            ZoneContext.ClassifyDutyCategory(contentTypeId, isPvp),
            isHighEnd);

        cachedTerritoryId = territoryId;
        cachedZoneContext = context;
        return context;
    }

    /// <summary>
    /// Collects watched enemy cast snapshots. Must be called on the main framework thread.
    /// </summary>
    public List<CastSnapshot> CollectSnapshots(SirenSettings settings)
    {
        var results = new List<CastSnapshot>();
        if (!clientState.IsLoggedIn)
        {
            return results;
        }

        if (settings.CombatOnly && !condition[ConditionFlag.InCombat])
        {
            return results;
        }

        var candidates = new Dictionary<uint, (IBattleNpc Npc, WatchSourceFlags Flags)>();

        if (settings.WatchTarget)
        {
            TryAddCandidate(candidates, targetManager.Target, WatchSourceFlags.Target, settings.IgnoreUntargetable);
        }

        if (settings.WatchFocusTarget)
        {
            TryAddCandidate(candidates, targetManager.FocusTarget, WatchSourceFlags.FocusTarget, settings.IgnoreUntargetable);
        }

        if (settings.WatchTargetOfTarget)
        {
            TryAddCandidate(candidates, targetManager.Target?.TargetObject, WatchSourceFlags.TargetOfTarget, settings.IgnoreUntargetable);
        }

        if (settings.WatchBosses)
        {
            var localMaxHp = objectTable.LocalPlayer?.MaxHp ?? 0u;
            var multiplier = Math.Max(1.0f, settings.BossHpMultiplier);
            var thresholdFromPlayer = (uint)Math.Min(uint.MaxValue, localMaxHp * (double)multiplier);
            var bossHpThreshold = Math.Max(settings.BossMinAbsoluteHp, thresholdFromPlayer);

            foreach (var obj in objectTable)
            {
                if (!TryGetEligibleNpc(obj, settings.IgnoreUntargetable, out var npc))
                {
                    continue;
                }

                if (npc.MaxHp >= bossHpThreshold && (npc.IsCasting || npc.StatusFlags.HasFlag(StatusFlags.InCombat)))
                {
                    AddOrMerge(candidates, npc, WatchSourceFlags.Boss);
                }
            }
        }

        foreach (var (npc, flags) in candidates.Values)
        {
            var meta = npc.IsCasting && npc.CastActionId != 0
                ? ResolveAction(npc.CastActionId)
                : ActionMetadata.Empty;

            string? castTargetName = null;
            if (npc.IsCasting && npc.CastTargetObjectId is not 0 and not 0xE000_0000UL)
            {
                castTargetName = objectTable.SearchById(npc.CastTargetObjectId)?.Name.TextValue;
            }

            results.Add(new CastSnapshot(
                EntityId: npc.EntityId,
                GameObjectId: npc.GameObjectId,
                CasterName: npc.Name.TextValue,
                MaxHp: npc.MaxHp,
                InCombat: npc.StatusFlags.HasFlag(StatusFlags.InCombat),
                IsCasting: npc.IsCasting,
                ActionId: npc.CastActionId,
                ActionName: meta.Name,
                ActionIconId: meta.IconId,
                DamageType: meta.DamageType,
                IsInterruptible: npc.IsCastInterruptible,
                CurrentCastTime: npc.CurrentCastTime,
                TotalCastTime: npc.TotalCastTime,
                CastTargetName: castTargetName,
                Sources: flags));
        }

        return results;
    }

    private static bool TryGetEligibleNpc(
        IGameObject? obj,
        bool ignoreUntargetable,
        out IBattleNpc npc)
    {
        if (obj is not IBattleNpc battleNpc)
        {
            npc = null!;
            return false;
        }

        var isEligible = Siren.Core.Tracking.CastEligibilityEvaluator.IsEligibleNpc(
            isBattleNpc: battleNpc.ObjectKind == ObjectKind.BattleNpc,
            isCombatant: battleNpc.BattleNpcKind == BattleNpcSubKind.Combatant,
            isPartyOrAllianceMember: battleNpc.StatusFlags.HasFlag(StatusFlags.PartyMember)
                || battleNpc.StatusFlags.HasFlag(StatusFlags.AllianceMember),
            isDead: battleNpc.IsDead,
            isTargetable: battleNpc.IsTargetable,
            ignoreUntargetable: ignoreUntargetable);

        if (!isEligible)
        {
            npc = null!;
            return false;
        }

        npc = battleNpc;
        return true;
    }

    private static void TryAddCandidate(
        Dictionary<uint, (IBattleNpc Npc, WatchSourceFlags Flags)> candidates,
        IGameObject? obj,
        WatchSourceFlags sourceFlag,
        bool ignoreUntargetable)
    {
        if (!TryGetEligibleNpc(obj, ignoreUntargetable, out var npc))
        {
            return;
        }

        AddOrMerge(candidates, npc, sourceFlag);
    }

    private static void AddOrMerge(
        Dictionary<uint, (IBattleNpc Npc, WatchSourceFlags Flags)> candidates,
        IBattleNpc npc,
        WatchSourceFlags sourceFlag)
    {
        if (npc.EntityId == 0)
        {
            return;
        }

        if (candidates.TryGetValue(npc.EntityId, out var existing))
        {
            candidates[npc.EntityId] = (existing.Npc, existing.Flags | sourceFlag);
        }
        else
        {
            candidates[npc.EntityId] = (npc, sourceFlag);
        }
    }

    private ActionMetadata ResolveAction(uint actionId)
    {
        if (actionCache.TryGetValue(actionId, out var cached))
        {
            return cached;
        }

        var sheet = dataManager.GetExcelSheet<ActionSheet>();
        ActionMetadata meta;
        if (sheet is not null && sheet.TryGetRow(actionId, out var row))
        {
            var name = row.Name.ToString();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = $"Action #{actionId}";
            }

            meta = new ActionMetadata(
                name,
                row.Icon,
                DamageTypeMapper.FromAttackTypeRowId(row.AttackType.RowId));
        }
        else
        {
            meta = new ActionMetadata($"Action #{actionId}", 0, DamageType.Unknown);
        }

        if (actionCache.Count < 4096)
        {
            actionCache[actionId] = meta;
        }

        return meta;
    }

    private readonly record struct ActionMetadata(string Name, uint IconId, DamageType DamageType)
    {
        public static readonly ActionMetadata Empty = new(string.Empty, 0, DamageType.Unknown);
    }
}
