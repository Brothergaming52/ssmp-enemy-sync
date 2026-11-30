using System.Linq;
using EnemySyncRevamped.Core;
using Xunit;
using static EnemySyncRevamped.Tests.Simulation.Scenarios;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>
/// The Bell Beast report: the boss must die properly for every player in the room, whoever lands
/// the final hit: death sequence, reward, "defeated" save flag, arena unlocked.
/// </summary>
public class BossScenarioTests {
    private const string Boss = "BellBeast";

    private static void AssertBossDefeatedFor(SimClient client) {
        var boss = client.Enemy(Boss);
        Assert.True(boss.Dead, $"{client}: boss not dead\n{Describe(client)}");
        Assert.Equal(1, client.Count("death:" + Boss));
        Assert.Equal(1, client.Count("reward:" + Boss));
        Assert.Contains("defeated:" + Boss, client.SaveFlags);
        Assert.Contains("Death", boss.Fsm.History);
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void BossDiesForBothPlayers_WhenTheOwnerLandsTheFinalHit(NetProfile network) {
        RunBossFight(network, finalHitByOwner: true);
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void BossDiesForBothPlayers_WhenTheOtherPlayerLandsTheFinalHit(NetProfile network) {
        RunBossFight(network, finalHitByOwner: false);
    }

    private static void RunBossFight(NetProfile network, bool finalHitByOwner) {
        var (world, host, friend) = TwoPlayers(network, BossArena());
        Tough(host, friend);
        host.Brain.MoveTo = 26;
        friend.Brain.MoveTo = 27;

        // Someone wakes the boss and takes ownership.
        Assert.True(world.RunUntil(() => host.Enemy(Boss).State != "Sleep" && friend.Enemy(Boss).State != "Sleep", 10),
            "boss never woke on both screens\n" + Describe(host, friend));
        FightEverything(host, friend);

        var owner = host.Enemy(Boss).Core!.Role == GroupRole.Owner ? host : friend;
        var other = owner == host ? friend : host;
        Assert.Equal(GroupRole.Puppet, other.Enemy(Boss).Core!.Role);

        // Fight until the boss is low, then only one player keeps hitting.
        Assert.True(world.RunUntil(() => owner.Enemy(Boss).Hp < 40, 60), "boss never got low\n" + Describe(host, friend));
        var finisher = finalHitByOwner ? owner : other;
        var idle = finisher == owner ? other : owner;
        idle.Brain.AutoTarget = false;
        idle.Brain.MoveTo = 0;

        // The finisher stops right after landing what is a killing blow on their own screen:
        // from then on, the death must come through the sync, not from more local hits.
        Assert.True(world.RunUntil(() => finisher.Enemy(Boss).Hp <= 0 || finisher.Enemy(Boss).Dead, 60),
            "the finisher never landed the final blow\n" + Describe(host, friend));
        finisher.Brain.AutoTarget = false;
        finisher.Brain.MoveTo = 0;
        int finisherHits = finisher.Enemy(Boss).LocalHeroHits;

        Assert.True(world.RunUntil(() => host.Enemy(Boss).Dead && friend.Enemy(Boss).Dead, 5),
            "boss did not die on both screens\n" + Describe(host, friend));
        world.Run(3);
        Assert.Equal(finisherHits, finisher.Enemy(Boss).LocalHeroHits);

        AssertBossDefeatedFor(host);
        AssertBossDefeatedFor(friend);
        Assert.True(world.Server.IsDead(host.Room!.Name, host.Enemy(Boss).Core!.Id));
        Assert.False(host.Enemy(Boss).Active);
        Assert.False(friend.Enemy(Boss).Active);
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void SleepingBoss_WakesForBoth_WhenThePlayerWhoDoesNotOwnItTriggersIt(NetProfile network) {
        var (world, host, friend) = TwoPlayers(network, BossArena());

        // The host walks close enough to take the boss, but not close enough to wake it.
        host.Brain.MoveTo = 15;
        Assert.True(world.RunUntil(() => host.Enemy(Boss).Core!.Role == GroupRole.Owner, 10), Describe(host, friend));
        world.Run(2.5);
        Assert.Equal("Sleep", host.Enemy(Boss).State);

        // The friend walks into the boss's wake-up range.
        friend.Brain.MoveTo = 24;
        Assert.True(world.RunUntil(() => host.Enemy(Boss).Fsm.History.Contains("Roar") && friend.Enemy(Boss).Fsm.History.Contains("Roar"), 10),
            "the boss did not wake on both screens\n" + Describe(host, friend));
        Assert.Equal(GroupRole.Owner, friend.Enemy(Boss).Core!.Role);
        Assert.Equal(GroupRole.Puppet, host.Enemy(Boss).Core!.Role);
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void OwnerDisconnectingMidFight_TheOtherPlayerTakesOverAndCanFinishIt(NetProfile network) {
        var (world, host, friend) = TwoPlayers(network, BossArena());
        Tough(host, friend);
        host.Brain.MoveTo = 22;
        friend.Brain.MoveTo = 12;
        Assert.True(world.RunUntil(() => host.Enemy(Boss).Core!.Role == GroupRole.Owner && host.Enemy(Boss).State != "Sleep", 10), Describe(host, friend));
        FightEverything(host, friend);
        Assert.True(world.RunUntil(() => host.Enemy(Boss).Hp < 160, 30), Describe(host, friend));

        world.Disconnect(host);

        Assert.True(world.RunUntil(() => friend.Enemy(Boss).Core!.Role == GroupRole.Owner, 5),
            "friend never took over the boss\n" + Describe(friend));
        Assert.True(world.RunUntil(() => friend.Enemy(Boss).Dead, 60), "friend could not finish the boss\n" + Describe(friend));
        world.Run(3);
        AssertBossDefeatedFor(friend);
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void HealthStaysInAgreement_DuringTheFight(NetProfile network) {
        var (world, host, friend) = TwoPlayers(network, BossArena());
        Tough(host, friend);
        host.Brain.MoveTo = 26;
        friend.Brain.MoveTo = 27;
        Assert.True(world.RunUntil(() => host.Enemy(Boss).State != "Sleep" && friend.Enemy(Boss).State != "Sleep", 10));
        FightEverything(host, friend);
        world.Run(8);

        // Stop hitting and let updates settle: both copies must show the owner's health.
        host.Brain.AutoTarget = friend.Brain.AutoTarget = false;
        host.Brain.MoveTo = friend.Brain.MoveTo = 0;
        world.Run(10);
        int hostHp = host.Enemy(Boss).Hp;
        Assert.True(hostHp < 240, "no damage was dealt");
        Assert.Equal(hostHp, friend.Enemy(Boss).Hp);
    }
}
