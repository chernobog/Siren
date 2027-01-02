using Siren.Core.Config;
using Siren.Core.Tracking;
using Xunit;

namespace Siren.Tests;

public sealed class CastEligibilityTests
{
    [Fact]
    public void IgnoreUntargetableDefaultsTrueAndClones()
    {
        var settings = new SirenSettings();
        Assert.True(settings.IgnoreUntargetable);

        settings.IgnoreUntargetable = false;
        var clone = settings.Clone();
        Assert.False(clone.IgnoreUntargetable);
    }

    [Theory]
    [InlineData(true, true, false, false, false, true, false)]
    [InlineData(true, true, false, false, false, false, true)]
    [InlineData(true, true, false, false, true, true, true)]
    [InlineData(true, true, true, false, true, true, false)]
    [InlineData(true, true, false, true, true, true, false)]
    [InlineData(false, true, false, false, true, true, false)]
    [InlineData(true, false, false, false, true, true, false)]
    public void EvaluatesNpcEligibilityCorrectly(
        bool isBattleNpc,
        bool isCombatant,
        bool isPartyOrAlliance,
        bool isDead,
        bool isTargetable,
        bool ignoreUntargetable,
        bool expected)
    {
        var actual = CastEligibilityEvaluator.IsEligibleNpc(
            isBattleNpc,
            isCombatant,
            isPartyOrAlliance,
            isDead,
            isTargetable,
            ignoreUntargetable);
        Assert.Equal(expected, actual);
    }
}
