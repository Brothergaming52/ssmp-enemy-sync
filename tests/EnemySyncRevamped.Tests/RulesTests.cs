using EnemySyncRevamped.Core;
using Xunit;

namespace EnemySyncRevamped.Tests;

public class CocoonRulesTests {
    [Theory]
    [InlineData(3, 0, 2, false)]
    [InlineData(3, 0, 3, true)]
    [InlineData(2, 1, 3, true)]
    [InlineData(2, 2, 3, false)] // blue health absorbs part of the hit
    [InlineData(1, 0, 0, false)]
    public void IsLethal_CountsBlueHealth(int health, int blue, int damage, bool expected) {
        Assert.Equal(expected, CocoonRules.IsLethal(health, blue, damage));
    }

    [Theory]
    [InlineData(5, 1, 1)]
    [InlineData(5, 0, 1)]
    [InlineData(5, 9, 5)]
    [InlineData(0, 3, 1)]
    public void ReviveHealth_IsAlwaysBetweenOneAndMax(int max, int configured, int expected) {
        Assert.Equal(expected, CocoonRules.ReviveHealth(max, configured));
    }

    [Fact]
    public void Cocoon_OnlyWhenSomeoneCanStillRevive() {
        Assert.True(CocoonRules.ShouldCocoon(true, 1));
        Assert.False(CocoonRules.ShouldCocoon(true, 0));
        Assert.False(CocoonRules.ShouldCocoon(false, 2));
    }

    [Fact]
    public void CocoonHealth_BreaksOnceAndNeverGoesNegative() {
        var cocoon = new CocoonHealth();
        cocoon.Reset(25);

        Assert.False(cocoon.ApplyStrike(10));
        Assert.True(cocoon.ApplyStrike(20));
        Assert.Equal(0, cocoon.Current);
        Assert.False(cocoon.ApplyStrike(5));
    }

    [Fact]
    public void TeamWipe_WaitsForTheDebounce_AndResetsWhenATeammateIsUpAgain() {
        var detector = new TeamWipeDetector(1.0f);

        Assert.False(detector.Update(true, 0, 10.0));
        Assert.False(detector.Update(true, 0, 10.5));
        Assert.False(detector.Update(true, 1, 10.8)); // teammate status arrived: still standing
        Assert.False(detector.Update(true, 0, 11.0));
        Assert.False(detector.Update(true, 0, 11.9));
        Assert.True(detector.Update(true, 0, 12.0));
        Assert.False(detector.Update(false, 0, 13.0));
    }

    [Fact]
    public void GiveUpHold_FiresOnceAndRestartsAfterRelease() {
        var hold = new HoldTimer(1.5f);

        Assert.False(hold.Update(true, 1.0f));
        Assert.True(hold.Update(true, 0.6f));
        Assert.False(hold.Update(true, 0.6f));
        Assert.False(hold.Update(false, 0.1f));
        Assert.Equal(0f, hold.Progress);
    }
}

public class OwnershipPolicyTests {
    private readonly OwnershipPolicy _policy = new();

    private static OwnershipInput Input(float distance, bool canFight = true, bool active = true, bool ownerAway = false, double now = 0) {
        return new OwnershipInput { DistanceToHero = distance, HeroCanFight = canFight, EnemyActive = active, OwnerAway = ownerAway, Now = now };
    }

    [Fact]
    public void UnownedEnemy_IsClaimedOnlyWhenCloseAndTheHeroCanFight() {
        var timers = OwnershipTimers.Create();
        Assert.Equal(OwnershipAction.Claim, _policy.Decide(GroupRole.Unowned, Input(10), ref timers));
        Assert.Equal(OwnershipAction.None, _policy.Decide(GroupRole.Unowned, Input(30), ref timers));
        Assert.Equal(OwnershipAction.None, _policy.Decide(GroupRole.Unowned, Input(10, canFight: false), ref timers));
        Assert.Equal(OwnershipAction.None, _policy.Decide(GroupRole.Unowned, Input(10, active: false), ref timers));
    }

    [Fact]
    public void Owner_ReleasesAfterBeingFarAwayForAWhile_NotImmediately() {
        var timers = OwnershipTimers.Create();
        Assert.Equal(OwnershipAction.None, _policy.Decide(GroupRole.Owner, Input(60, now: 0), ref timers));
        Assert.Equal(OwnershipAction.None, _policy.Decide(GroupRole.Owner, Input(60, now: 4), ref timers));
        Assert.Equal(OwnershipAction.None, _policy.Decide(GroupRole.Owner, Input(10, now: 4.5), ref timers));
        Assert.Equal(OwnershipAction.None, _policy.Decide(GroupRole.Owner, Input(60, now: 5), ref timers));
        Assert.Equal(OwnershipAction.Release, _policy.Decide(GroupRole.Owner, Input(60, now: 10.1), ref timers));
    }

    [Fact]
    public void Owner_ReleasesImmediatelyWhenItsHeroCannotFight() {
        var timers = OwnershipTimers.Create();
        Assert.Equal(OwnershipAction.Release, _policy.Decide(GroupRole.Owner, Input(1, canFight: false), ref timers));
    }

    [Fact]
    public void Puppet_IsClaimedOnlyWhenTheOwnerIsAway() {
        var timers = OwnershipTimers.Create();
        Assert.Equal(OwnershipAction.None, _policy.Decide(GroupRole.Puppet, Input(5), ref timers));
        Assert.Equal(OwnershipAction.Claim, _policy.Decide(GroupRole.Puppet, Input(5, ownerAway: true), ref timers));
        Assert.Equal(OwnershipAction.None, _policy.Decide(GroupRole.Puppet, Input(20, ownerAway: true), ref timers));
    }
}

public class DamageScalingTests {
    [Theory]
    [InlineData(1, 1f, 1f)]
    [InlineData(2, 1f, 0.5f)]
    [InlineData(3, 0.5f, 0.5f)]
    [InlineData(4, 0f, 1f)]
    [InlineData(0, 1f, 1f)]
    public void Factor(int players, float extra, float expected) {
        Assert.Equal(expected, DamageScaling.Factor(players, extra), 4);
    }

    [Fact]
    public void Accumulator_KeepsFractionsSoSmallTicksAddUp() {
        var accumulator = new ScaledDamageAccumulator();
        int total = 0;
        for (int i = 0; i < 10; i++) total += accumulator.Apply(1, 0.5f);
        Assert.Equal(5, total);
    }
}

public class EntityKeyTests {
    [Fact]
    public void SameNamedSiblings_GetDistinctSegments() {
        var names = new[] { "Crawler", "Spikes", "Crawler", "Crawler" };

        var segments = new string[names.Length];
        for (int i = 0; i < names.Length; i++) {
            segments[i] = EntityKeys.Segment(names[i], EntityKeys.SameNameIndex(names, i));
        }

        Assert.Equal(new[] { "Crawler", "Spikes", "Crawler~1", "Crawler~2" }, segments);
    }

    [Fact]
    public void IdAllocator_GivesDifferentIdsForTheSameKey_InTheSameOrderEverywhere() {
        var first = new IdAllocator();
        var second = new IdAllocator();

        uint a1 = first.Allocate("Room:Enemies/Crawler");
        uint a2 = first.Allocate("Room:Enemies/Crawler");
        uint b1 = second.Allocate("Room:Enemies/Crawler");
        uint b2 = second.Allocate("Room:Enemies/Crawler");

        Assert.NotEqual(a1, a2);
        Assert.Equal(a1, b1);
        Assert.Equal(a2, b2);
        Assert.Equal(Fnv1a.Hash("Room:Enemies/Crawler"), a1);
    }
}

public class SpawnNameTests {
    [Theory]
    [InlineData("Crawler(Clone)", "Crawler")]
    [InlineData("Crawler(Clone)(Clone)", "Crawler")]
    [InlineData("Crawler (3)", "Crawler")]
    [InlineData("Crawler(Clone) (12)", "Crawler")]
    [InlineData("Bone Beast (Big)", "Bone Beast (Big)")]
    [InlineData("Spawn 2", "Spawn 2")]
    public void PoolAndCloneSuffixes_AreRemoved_SoEveryClientUsesTheSameName(string name, string expected) {
        Assert.Equal(expected, EnemySyncRevamped.Core.Client.SpawnTracker.NormalizePrefabName(name));
    }
}
