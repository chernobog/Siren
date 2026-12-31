using Siren.Core.Config;
using Siren.Core.Models;
using Siren.Core.Tracking;
using Xunit;

namespace Siren.Tests;

public sealed class CastTrackerTests
{
    private static CastSnapshot MakeCast(
        uint entityId,
        uint actionId,
        string actionName,
        float currentTime,
        float totalTime,
        WatchSourceFlags sources,
        bool isCasting = true,
        bool interruptible = false,
        DamageType damageType = DamageType.Magic) =>
        new(
            EntityId: entityId,
            GameObjectId: entityId,
            CasterName: "Test Boss",
            MaxHp: 1_000_000,
            InCombat: true,
            IsCasting: isCasting,
            ActionId: actionId,
            ActionName: actionName,
            ActionIconId: 100,
            DamageType: damageType,
            IsInterruptible: interruptible,
            CurrentCastTime: currentTime,
            TotalCastTime: totalTime,
            CastTargetName: "Tank",
            Sources: sources);

    [Fact]
    public void DeduplicatesSameEntityAcrossMultipleSourcesAndMergesFlags()
    {
        var tracker = new CastTracker();
        var settings = new SirenSettings();
        var t0 = DateTimeOffset.UtcNow;

        var emitted = tracker.Update(
            [
                MakeCast(10, 500, "Flare", 0.2f, 4.0f, WatchSourceFlags.Target),
                MakeCast(10, 500, "Flare", 0.2f, 4.0f, WatchSourceFlags.FocusTarget),
                MakeCast(10, 500, "Flare", 0.2f, 4.0f, WatchSourceFlags.Boss),
            ],
            settings,
            t0);

        var ev = Assert.Single(emitted);
        Assert.Equal("Flare", ev.FormattedText);
        Assert.True(ev.Snapshot.Sources.HasFlag(WatchSourceFlags.Target));
        Assert.True(ev.Snapshot.Sources.HasFlag(WatchSourceFlags.FocusTarget));
        Assert.True(ev.Snapshot.Sources.HasFlag(WatchSourceFlags.Boss));
        Assert.Single(tracker.ActiveCasts);
    }

    [Fact]
    public void DetectsBackToBackSameActionWhenCastTimeResets()
    {
        var tracker = new CastTracker();
        var settings = new SirenSettings { DebounceMilliseconds = 350 };
        var t0 = DateTimeOffset.UtcNow;

        var first = tracker.Update([MakeCast(10, 500, "Flare", 0.1f, 3.0f, WatchSourceFlags.Boss)], settings, t0);
        Assert.Single(first);

        var mid = tracker.Update([MakeCast(10, 500, "Flare", 2.5f, 3.0f, WatchSourceFlags.Boss)], settings, t0.AddSeconds(2.4));
        Assert.Empty(mid);

        // Cast time reset indicates a brand new back-to-back cast of the same action ID.
        var second = tracker.Update([MakeCast(10, 500, "Flare", 0.1f, 3.0f, WatchSourceFlags.Boss)], settings, t0.AddSeconds(3.1));
        Assert.Single(second);
    }

    [Fact]
    public void DetectsImmediateSwitchToDifferentActionId()
    {
        var tracker = new CastTracker();
        var settings = new SirenSettings();
        var t0 = DateTimeOffset.UtcNow;

        var first = tracker.Update([MakeCast(10, 500, "Flare", 0.5f, 4.0f, WatchSourceFlags.Target)], settings, t0);
        Assert.Single(first);

        var second = tracker.Update([MakeCast(10, 501, "Holy", 0.1f, 3.0f, WatchSourceFlags.Target)], settings, t0.AddMilliseconds(100));
        var ev = Assert.Single(second);
        Assert.Equal(501u, ev.Snapshot.ActionId);
        Assert.Equal("Holy", ev.FormattedText);
    }

    [Fact]
    public void DebounceSuppressesJitterDoubleTriggerWithinWindow()
    {
        var tracker = new CastTracker();
        var settings = new SirenSettings { DebounceMilliseconds = 500 };
        var t0 = DateTimeOffset.UtcNow;

        Assert.Single(tracker.Update([MakeCast(10, 500, "Flare", 0.5f, 3.0f, WatchSourceFlags.Target)], settings, t0));
        Assert.Empty(tracker.Update([MakeCast(10, 500, "Flare", 0.0f, 3.0f, WatchSourceFlags.Target, isCasting: false)], settings, t0.AddMilliseconds(100)));
        Assert.Empty(tracker.Update([MakeCast(10, 500, "Flare", 0.1f, 3.0f, WatchSourceFlags.Target)], settings, t0.AddMilliseconds(250)));

        // After debounce expires, restarting should announce again.
        Assert.Empty(tracker.Update([MakeCast(10, 500, "Flare", 0.0f, 3.0f, WatchSourceFlags.Target, isCasting: false)], settings, t0.AddMilliseconds(550)));
        Assert.Single(tracker.Update([MakeCast(10, 500, "Flare", 0.1f, 3.0f, WatchSourceFlags.Target)], settings, t0.AddMilliseconds(600)));
    }

    [Fact]
    public void FiltersShortCastsAndResetsOnTerritoryChange()
    {
        var tracker = new CastTracker();
        var settings = new SirenSettings { MinCastTimeSeconds = 2.0f };
        var t0 = DateTimeOffset.UtcNow;

        Assert.Empty(tracker.Update([MakeCast(10, 500, "Quick", 0.1f, 1.5f, WatchSourceFlags.Target)], settings, t0));
        Assert.Single(tracker.Update([MakeCast(10, 501, "Long", 0.1f, 2.5f, WatchSourceFlags.Target)], settings, t0.AddSeconds(1)));

        tracker.Reset();
        Assert.Empty(tracker.ActiveCasts);

        // Same cast after Reset should announce again.
        Assert.Single(tracker.Update([MakeCast(10, 501, "Long", 0.5f, 2.5f, WatchSourceFlags.Target)], settings, t0.AddSeconds(1.1)));
    }

    [Fact]
    public void OrdersActiveCastsBySourcePriority()
    {
        var tracker = new CastTracker();
        var settings = new SirenSettings();
        var t0 = DateTimeOffset.UtcNow;

        tracker.Update(
            [
                MakeCast(1, 10, "ToT Cast", 0.1f, 5.0f, WatchSourceFlags.TargetOfTarget),
                MakeCast(2, 11, "Focus Cast", 0.1f, 5.0f, WatchSourceFlags.FocusTarget),
                MakeCast(3, 12, "Target Cast", 0.1f, 5.0f, WatchSourceFlags.Target),
                MakeCast(4, 13, "Boss Cast", 0.1f, 5.0f, WatchSourceFlags.Boss),
            ],
            settings,
            t0);

        Assert.Equal([4u, 3u, 2u, 1u], tracker.ActiveCasts.Select(c => c.EntityId).ToArray());
    }

    [Fact]
    public void CastTracker_DoesNotEmitOrRecordRecentWhenAnnounceEnemyCastsIsFalse()
    {
        var tracker = new CastTracker();
        var settings = new SirenSettings
        {
            Enabled = true,
            AnnounceEnemyCasts = false,
        };
        var t0 = DateTimeOffset.UtcNow;

        var emitted = tracker.Update(
            [MakeCast(10, 500, "Flare", 0.2f, 4.0f, WatchSourceFlags.Boss)],
            settings,
            t0);

        Assert.Empty(emitted);
        Assert.Empty(tracker.RecentCasts);
        Assert.Single(tracker.ActiveCasts);
    }
}
