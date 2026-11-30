using System.Linq;
using EnemySyncRevamped.Core;
using EnemySyncRevamped.Core.Client;
using Xunit;
using static EnemySyncRevamped.Tests.Simulation.Scenarios;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>Enemies created during play (a boss summoning minions) are shared like placed ones.</summary>
public class SummonScenarioTests {
    private const string Boss = "BellBeast";

    private static (SimWorld World, SimClient Owner, SimClient Other) WakeSummoningBoss(NetProfile network, int seed = 1) {
        var (world, host, friend) = TwoPlayers(network, BossArena(summons: true), seed);
        Tough(host, friend);
        host.Brain.MoveTo = 26;
        friend.Brain.MoveTo = 27;
        Assert.True(world.RunUntil(() => host.Enemy(Boss).State != "Sleep" && friend.Enemy(Boss).State != "Sleep", 10), Describe(host, friend));
        var owner = host.Enemy(Boss).Core!.Role == GroupRole.Owner ? host : friend;
        return (world, owner, owner == host ? friend : host);
    }

    private static uint[] MinionIds(SimClient client) =>
        client.Room!.Minions.Where(m => m.Core != null).Select(m => m.Core!.Id).OrderBy(id => id).ToArray();

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void SummonedMinions_AreTheSameEnemiesOnBothScreens_AndDieForBoth(NetProfile network) {
        var (world, owner, other) = WakeSummoningBoss(network);

        // Let the boss summon a few times without anyone fighting.
        Assert.True(world.RunUntil(() => owner.Room!.Minions.Count >= 3, 30), Describe(owner, other));
        world.Run(1.5);

        Assert.Equal(MinionIds(owner), MinionIds(other));
        Assert.True(MinionIds(owner).Length >= 3, Describe(owner, other));
        foreach (var minion in other.Room!.Minions) {
            Assert.Equal(GroupRole.Puppet, minion.Core!.Root.Role);
        }

        // Only the owner fights the minions; they must die on the other screen too.
        owner.Brain.AutoTarget = true;
        owner.Brain.MoveTo = null;
        other.Brain.MoveTo = 0;
        Assert.True(world.RunUntil(() => owner.Room!.Minions.Take(3).All(m => m.Dead), 30), Describe(owner, other));
        world.Run(1.5);
        foreach (var minion in other.Room!.Minions.Take(3)) {
            Assert.True(minion.Dead, $"{minion} still alive on the other screen\n{Describe(owner, other)}");
            Assert.Equal(0, minion.LocalHeroHits);
        }
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void ACopyThatMissesASummon_GetsItCreated_AndLaterSummonsStillPairCorrectly(NetProfile network) {
        var (world, owner, other) = WakeSummoningBoss(network);
        other.Enemy(Boss).SkipNextSummon = true;

        Assert.True(world.RunUntil(() => owner.Room!.Minions.Count >= 3, 40), Describe(owner, other));
        world.Run(2.5);

        // Every minion is on both screens: the one this game skipped was made from the owner's announcement.
        Assert.Equal(MinionIds(owner), MinionIds(other));
        Assert.Equal(1, other.Count("minion-created"));
        Assert.Equal(0, other.Count("minion-discarded"));

        // The others are paired with the summon that made them on each screen, not shifted by the
        // missed one: both copies appeared at (almost) the same moment.
        var skipped = owner.Room!.Minions.OrderBy(m => m.CreatedAt).First();
        foreach (var mine in other.Room!.Minions) {
            var theirs = owner.Room.Minions.Single(m => m.Core?.Id == mine.Core!.Id);
            if (theirs == skipped) {
                Assert.True(mine.CreatedAt - theirs.CreatedAt >= SpawnTracker.CreateDelay, "the skipped summon was paired with a later one");
                continue;
            }
            // (A copy's own summon can come a little late on a bad network, but never later than
            // the moment it would have been created instead; summons are seconds apart.)
            Assert.True(System.Math.Abs(theirs.CreatedAt - mine.CreatedAt) < SpawnTracker.CreateDelay,
                $"minion paired with a different summon ({theirs.CreatedAt:F2}s vs {mine.CreatedAt:F2}s)");
        }
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void FullFightWithSummons_EndsWithEverythingDeadOnBothScreens(NetProfile network) {
        var (world, owner, other) = WakeSummoningBoss(network);
        FightEverything(owner, other);

        Assert.True(world.RunUntil(() => owner.Enemy(Boss).Dead && other.Enemy(Boss).Dead, 90), Describe(owner, other));
        Assert.True(world.RunUntil(() => owner.Room!.Minions.All(m => m.Dead) && other.Room!.Minions.All(m => m.Dead), 30),
            "minions left alive\n" + Describe(owner, other));
        world.Run(3);
        Assert.Equal(1, owner.Count("reward:" + Boss));
        Assert.Equal(1, other.Count("reward:" + Boss));
    }
}

/// <summary>
/// The same scenarios on the bad network with many different random seeds, to shake out rare
/// orderings of late, lost and duplicated packets.
/// </summary>
public class SoakScenarioTests {
    public static System.Collections.Generic.IEnumerable<object[]> Seeds() =>
        Enumerable.Range(1, 25).Select(seed => new object[] { seed });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void BossFightWithSummons_OnABadNetwork(int seed) {
        var (world, host, friend) = TwoPlayers(NetProfile.Bad, BossArena(summons: true), seed);
        Tough(host, friend);
        host.Brain.MoveTo = 26;
        friend.Brain.MoveTo = 27;
        Assert.True(world.RunUntil(() => host.Enemy("BellBeast").State != "Sleep" && friend.Enemy("BellBeast").State != "Sleep", 10), Describe(host, friend));
        FightEverything(host, friend);

        Assert.True(world.RunUntil(() => host.Enemy("BellBeast").Dead && friend.Enemy("BellBeast").Dead, 120), Describe(host, friend));
        Assert.True(world.RunUntil(() => host.Room!.Minions.All(m => m.Dead) && friend.Room!.Minions.All(m => m.Dead), 30), Describe(host, friend));
        world.Run(3);
        foreach (var client in new[] { host, friend }) {
            Assert.Equal(1, client.Count("death:BellBeast"));
            Assert.Equal(1, client.Count("reward:BellBeast"));
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void LateEntryGauntlet_OnABadNetwork(int seed) {
        var gauntlet = Gauntlet();
        var world = new SimWorld(NetProfile.Bad, seed);
        var host = world.AddClient(1, "Host", isHost: true);
        var friend = world.AddClient(2, "Friend");
        Tough(host, friend);
        host.BenchRoom = friend.BenchRoom = Bench();
        host.EnterRoom(gauntlet, 0);
        friend.EnterRoom(Bench(), 0);
        world.Run(1);
        host.Brain.MoveTo = 20;
        FightEverything(host);
        Assert.True(world.RunUntil(() => host.Room!.Arena!.Wave >= 1, 40), Describe(host));

        friend.EnterRoom(gauntlet, 0);
        friend.Brain.MoveTo = 20;
        FightEverything(friend);
        Assert.True(world.RunUntil(() => host.Room!.Arena!.Completed && friend.Room!.Arena!.Completed, 60), Describe(host, friend));
        foreach (var key in gauntlet.Waves.SelectMany(w => w)) {
            Assert.Equal(1, host.Count("death:" + key));
            Assert.Equal(1, friend.Count("death:" + key));
        }
    }
}
