using Siren.Core.Config;
using Siren.Core.Models;
using Siren.Core.Security;

namespace Siren.Core.Tracking;

public sealed class CastTracker
{
    private const float CastRestartToleranceSeconds = 0.25f;
    private static readonly TimeSpan EntityExpiry = TimeSpan.FromSeconds(15);
    private const int MaxRecentCasts = 50;

    private readonly CalloutFormatter formatter;
    private readonly Dictionary<uint, EntityCastState> states = [];
    private readonly Dictionary<(uint EntityId, uint ActionId), DateTimeOffset> lastAnnounced = [];
    private readonly LinkedList<CastAnnouncementEvent> recentCasts = [];
    private readonly List<ActiveCastState> activeCasts = [];
    private volatile ActiveCastState[] activeCastsSnapshot = [];

    public CastTracker(CalloutFormatter? formatter = null)
    {
        this.formatter = formatter ?? new CalloutFormatter();
    }

    public IReadOnlyList<ActiveCastState> ActiveCasts => activeCasts;

    public IReadOnlyCollection<CastAnnouncementEvent> RecentCasts => recentCasts;

    public bool IsCastStillActive(uint entityId, uint actionId, float minRemainingSeconds)
    {
        var snapshot = activeCastsSnapshot;
        for (var i = 0; i < snapshot.Length; i++)
        {
            var cast = snapshot[i];
            if (cast.EntityId == entityId && cast.ActionId == actionId)
            {
                return cast.RemainingSeconds >= minRemainingSeconds;
            }
        }

        return false;
    }

    public void Reset()
    {
        states.Clear();
        lastAnnounced.Clear();
        activeCasts.Clear();
        activeCastsSnapshot = [];
    }

    public void ClearRecentCasts() => recentCasts.Clear();

    public IReadOnlyList<CastAnnouncementEvent> Update(
        IReadOnlyList<CastSnapshot> frameSnapshots,
        SirenSettings settings,
        DateTimeOffset nowUtc,
        DateTimeOffset? lastExternalTtsUtc = null)
    {
        ArgumentNullException.ThrowIfNull(frameSnapshots);
        ArgumentNullException.ThrowIfNull(settings);

        // Deduplicate by EntityId, merging WatchSourceFlags when the same actor comes from multiple sources.
        var merged = new Dictionary<uint, CastSnapshot>(frameSnapshots.Count);
        foreach (var snap in frameSnapshots)
        {
            if (snap.EntityId == 0)
            {
                continue;
            }

            if (merged.TryGetValue(snap.EntityId, out var existing))
            {
                var combinedSources = existing.Sources | snap.Sources;
                var preferred = snap.IsCasting && !existing.IsCasting ? snap : existing;
                merged[snap.EntityId] = preferred with { Sources = combinedSources };
            }
            else
            {
                merged[snap.EntityId] = snap;
            }
        }

        activeCasts.Clear();
        var emitted = new List<CastAnnouncementEvent>();
        var debounce = TimeSpan.FromMilliseconds(Math.Max(0, settings.DebounceMilliseconds));

        foreach (var snap in merged.Values)
        {
            states.TryGetValue(snap.EntityId, out var prev);

            var isValidCast = snap.IsCasting && snap.ActionId != 0;
            if (isValidCast)
            {
                activeCasts.Add(new ActiveCastState(
                    snap.EntityId,
                    TextSanitizer.SanitizeText(snap.CasterName),
                    snap.ActionId,
                    TextSanitizer.SanitizeText(snap.ActionName),
                    snap.ActionIconId,
                    snap.DamageType,
                    snap.IsInterruptible,
                    snap.CurrentCastTime,
                    snap.TotalCastTime,
                    snap.CastTargetName is null ? null : TextSanitizer.SanitizeText(snap.CastTargetName),
                    snap.Sources));

                var isNewCast = prev is null
                                || !prev.WasCasting
                                || prev.LastActionId != snap.ActionId
                                || snap.CurrentCastTime + CastRestartToleranceSeconds < prev.LastCurrentCastTime;

                if (isNewCast && settings.Enabled && settings.AnnounceEnemyCasts && snap.TotalCastTime >= settings.MinCastTimeSeconds)
                {
                    if (settings.AnnounceInterruptibleOnly && !snap.IsInterruptible)
                    {
                        states[snap.EntityId] = new EntityCastState
                        {
                            WasCasting = isValidCast,
                            LastActionId = snap.ActionId,
                            LastCurrentCastTime = snap.CurrentCastTime,
                            LastSeenUtc = nowUtc,
                        };
                        continue;
                    }

                    var key = (snap.EntityId, snap.ActionId);
                    var withinDebounce = debounce > TimeSpan.Zero
                                         && lastAnnounced.TryGetValue(key, out var previousTime)
                                         && (nowUtc - previousTime) < debounce;

                    if (!withinDebounce)
                    {
                        lastAnnounced[key] = nowUtc;
                        var suppressedByCactbot = settings.CactbotBridge.SuppressCastCalloutsWhileCactbotActive
                                                  && settings.CactbotBridge.CactbotSuppressWindowMilliseconds > 0
                                                  && lastExternalTtsUtc is DateTimeOffset extTime
                                                  && (nowUtc - extTime).TotalMilliseconds >= 0
                                                  && (nowUtc - extTime).TotalMilliseconds < settings.CactbotBridge.CactbotSuppressWindowMilliseconds;

                        CastAnnouncementEvent ev;
                        var sanitizedSnap = snap with
                        {
                            CasterName = TextSanitizer.SanitizeText(snap.CasterName),
                            ActionName = TextSanitizer.SanitizeText(snap.ActionName),
                            CastTargetName = snap.CastTargetName is null ? null : TextSanitizer.SanitizeText(snap.CastTargetName),
                        };

                        if (suppressedByCactbot)
                        {
                            ev = new CastAnnouncementEvent(
                                sanitizedSnap,
                                string.Empty,
                                nowUtc,
                                WasMuted: true,
                                MuteReason: "Cactbot active");
                        }
                        else
                        {
                            var formatResult = formatter.Format(snap, settings);
                            ev = new CastAnnouncementEvent(
                                sanitizedSnap,
                                formatResult.Text,
                                nowUtc,
                                formatResult.IsMuted,
                                formatResult.MuteReason);
                        }

                        emitted.Add(ev);
                        RecordRecent(ev);
                    }
                }
            }

            states[snap.EntityId] = new EntityCastState
            {
                WasCasting = isValidCast,
                LastActionId = isValidCast ? snap.ActionId : 0,
                LastCurrentCastTime = isValidCast ? snap.CurrentCastTime : 0f,
                LastSeenUtc = nowUtc,
            };
        }

        // Entities missing this frame are marked non-casting if expired (keeps short flickers from re-firing).
        PruneExpired(nowUtc);

        activeCasts.Sort(CompareActiveCasts);
        activeCastsSnapshot = activeCasts.Count == 0 ? [] : [.. activeCasts];
        return emitted;
    }

    private void RecordRecent(CastAnnouncementEvent ev)
    {
        recentCasts.AddFirst(ev);
        while (recentCasts.Count > MaxRecentCasts)
        {
            recentCasts.RemoveLast();
        }
    }

    private void PruneExpired(DateTimeOffset nowUtc)
    {
        List<uint>? expiredEntities = null;
        foreach (var (id, state) in states)
        {
            if (nowUtc - state.LastSeenUtc > EntityExpiry)
            {
                expiredEntities ??= [];
                expiredEntities.Add(id);
            }
        }

        if (expiredEntities is not null)
        {
            foreach (var id in expiredEntities)
            {
                states.Remove(id);
            }
        }

        List<(uint, uint)>? expiredDebounce = null;
        foreach (var (key, time) in lastAnnounced)
        {
            if (nowUtc - time > EntityExpiry)
            {
                expiredDebounce ??= [];
                expiredDebounce.Add(key);
            }
        }

        if (expiredDebounce is not null)
        {
            foreach (var key in expiredDebounce)
            {
                lastAnnounced.Remove(key);
            }
        }
    }

    private static int CompareActiveCasts(ActiveCastState a, ActiveCastState b)
    {
        var priorityCmp = GetSourcePriority(a.Sources).CompareTo(GetSourcePriority(b.Sources));
        if (priorityCmp != 0)
        {
            return priorityCmp;
        }

        var remainCmp = a.RemainingSeconds.CompareTo(b.RemainingSeconds);
        return remainCmp != 0 ? remainCmp : a.EntityId.CompareTo(b.EntityId);
    }

    private static int GetSourcePriority(WatchSourceFlags flags)
    {
        if (flags.HasFlag(WatchSourceFlags.Boss))
        {
            return 0;
        }

        if (flags.HasFlag(WatchSourceFlags.Target))
        {
            return 1;
        }

        if (flags.HasFlag(WatchSourceFlags.FocusTarget))
        {
            return 2;
        }

        if (flags.HasFlag(WatchSourceFlags.TargetOfTarget))
        {
            return 3;
        }

        return 4;
    }

    private sealed class EntityCastState
    {
        public bool WasCasting { get; set; }
        public uint LastActionId { get; set; }
        public float LastCurrentCastTime { get; set; }
        public DateTimeOffset LastSeenUtc { get; set; }
    }
}
