using System;
using System.Collections.Generic;
using System.Linq;
using EnemySyncRevamped.Core;
using Xunit;
using static EnemySyncRevamped.Tests.Simulation.Scenarios;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>
/// The "enemies don't spawn / stuck in the arena" and "enemy gone after resting at a bench"
/// reports.
/// </summary>
public class ArenaAndRoomScenarioTests {
    private static string WorstReport = "";

    /// <summary>Runs the world while checking no living arena enemy stays invisible after its intro.</summary>
    private static double RunWatchingIntros(SimWorld world, Func<bool> until, double timeout, params SimClient[] clients) {
        var invisibleSince = new Dictionary<SimEnemy, double>();
        double worst = 0;
        double end = world.Now + timeout;
        while (world.Now < end && !until()) {
            world.Step();
            foreach (var client in clients) {
                if (client.Room == null) continue;
                foreach (var enemy in client.Room.All) {
                    if (enemy.Active && !enemy.Dead && !enemy.Visible) {
                        if (!invisibleSince.ContainsKey(enemy)) invisibleSince[enemy] = world.Now;
                        double seconds = world.Now - invisibleSince[enemy];
                        if (seconds > worst) {
                            worst = seconds;
                            WorstReport = $"{enemy} invisible {seconds:F1}s, state history: {string.Join(" > ", enemy.Fsm.History)}" +
                                          Environment.NewLine + Describe(clients);
                        }
                    } else {
                        invisibleSince.Remove(enemy);
                    }
                }
            }
        }
        return worst;
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void Gauntlet_CompletesForBoth_WhenOnePlayerArrivesInTheMiddleOfIt(NetProfile network) {
        var gauntlet = Gauntlet();
        var world = new SimWorld(network);
        var host = world.AddClient(1, "Host", isHost: true);
        var friend = world.AddClient(2, "Friend");
        Tough(host, friend);
        host.BenchRoom = friend.BenchRoom = Bench();
        host.EnterRoom(gauntlet, 0);
        friend.EnterRoom(Bench(), 0);
        world.Run(1);

        // The host starts the arena alone and gets into the second wave.
        host.Brain.MoveTo = 20;
        FightEverything(host);
        double worst = RunWatchingIntros(world, () => host.Room!.Arena!.Wave >= 1 && host.Room.Enemies["w1a"].Dead, 40, host);
        Assert.True(host.Room!.Arena!.Wave >= 1, "host never reached wave 2\n" + Describe(host));

        // The friend arrives and walks into the arena.
        friend.EnterRoom(gauntlet, 0);
        friend.Brain.MoveTo = 20;
        FightEverything(friend);
        worst = Math.Max(worst, RunWatchingIntros(world,
            () => host.Room.Arena.Completed && friend.Room!.Arena!.Completed, 60, host, friend));

        Assert.True(host.Room.Arena.Completed, "host arena not completed\n" + Describe(host, friend));
        Assert.True(friend.Room!.Arena!.Completed, "friend arena not completed\n" + Describe(host, friend));
        Assert.True(worst < 2.0, $"an arena enemy stayed invisible for {worst:F1}s after appearing " + WorstReport);

        foreach (var client in new[] { host, friend }) {
            foreach (var key in gauntlet.Waves.SelectMany(w => w)) {
                var enemy = client.Enemy(key);
                Assert.True(enemy.Dead, $"{client}: {key} still alive");
                Assert.Equal(1, client.Count("death:" + key));
            }
        }

        // Enemies the host had already killed died on the friend's screen as soon as they
        // appeared: the friend never had to fight them.
        foreach (var key in gauntlet.Waves[0]) {
            Assert.Equal(0, friend.Enemy(key).LocalHeroHits);
        }
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void Gauntlet_BothPlayersInside_FinishTogether(NetProfile network) {
        var (world, host, friend) = TwoPlayers(network, Gauntlet());
        Tough(host, friend);
        host.Brain.MoveTo = 20;
        friend.Brain.MoveTo = 21;
        FightEverything(host, friend);

        double worst = RunWatchingIntros(world, () => host.Room!.Arena!.Completed && friend.Room!.Arena!.Completed, 60, host, friend);

        Assert.True(host.Room!.Arena!.Completed && friend.Room!.Arena!.Completed, Describe(host, friend));
        Assert.True(worst < 2.0, $"an arena enemy stayed invisible for {worst:F1}s after appearing " + WorstReport);
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void EnemyIsStillThere_AfterBothPlayersRestAtABenchAndComeBack(NetProfile network) {
        var march = HuntersMarch();
        var (world, host, friend) = TwoPlayers(network, march);
        Tough(host, friend);

        // Walk up to the big ant (someone takes it), then both leave without killing it.
        host.Brain.MoveTo = 12;
        friend.Brain.MoveTo = 10;
        Assert.True(world.RunUntil(() => host.Enemy("BigAnt").Core!.Role != GroupRole.Unowned, 10), Describe(host, friend));
        world.Run(2);
        host.Brain.MoveTo = friend.Brain.MoveTo = null;

        host.EnterRoom(Bench(), 0);
        world.Run(0.3);
        friend.EnterRoom(Bench(), 0);
        world.Run(5);

        host.EnterRoom(march, 0);
        world.Run(0.4);
        friend.EnterRoom(march, -2);
        world.Run(3);

        foreach (var client in new[] { host, friend }) {
            var ant = client.Enemy("BigAnt");
            Assert.True(ant.Active && !ant.Dead, $"{client}: the ant is gone\n{Describe(host, friend)}");
            Assert.Equal(60, ant.Hp);
            Assert.Equal(0, client.Count("death:BigAnt"));
        }
        Assert.False(world.Server.IsDead(march.Name, host.Enemy("BigAnt").Core!.Id));

        // And it is still one shared enemy: both fight it and it dies once for each.
        FightEverything(host, friend);
        Assert.True(world.RunUntil(() => host.Enemy("BigAnt").Dead && friend.Enemy("BigAnt").Dead, 30), Describe(host, friend));
        world.Run(1);
        Assert.Equal(1, host.Count("death:BigAnt"));
        Assert.Equal(1, friend.Count("death:BigAnt"));
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void KilledEnemy_RespawnsAfterEveryoneLeftTheRoom(NetProfile network) {
        var march = HuntersMarch();
        var (world, host, friend) = TwoPlayers(network, march);
        Tough(host, friend);
        FightEverything(host, friend);
        Assert.True(world.RunUntil(() => host.Enemy("BigAnt").Dead && friend.Enemy("BigAnt").Dead, 30), Describe(host, friend));
        host.Brain.AutoTarget = friend.Brain.AutoTarget = false;

        host.EnterRoom(Bench(), 0);
        friend.EnterRoom(Bench(), 0);
        world.Run(2);
        host.EnterRoom(march, 0);
        friend.EnterRoom(march, -2);
        world.Run(3);

        Assert.True(host.Enemy("BigAnt").Active && !host.Enemy("BigAnt").Dead, Describe(host, friend));
        Assert.True(friend.Enemy("BigAnt").Active && !friend.Enemy("BigAnt").Dead, Describe(host, friend));
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void OwnerLeavingTheRoom_HandsTheEnemyToThePlayerStillThere(NetProfile network) {
        var march = HuntersMarch();
        var (world, host, friend) = TwoPlayers(network, march);
        Tough(host, friend);
        host.Brain.MoveTo = 14;
        Assert.True(world.RunUntil(() => host.Enemy("BigAnt").Core!.Role == GroupRole.Owner, 10), Describe(host, friend));

        host.EnterRoom(Bench(), 0);
        Assert.True(world.RunUntil(() => friend.Enemy("BigAnt").Core!.Role == GroupRole.Owner, 5),
            "the enemy was not handed over\n" + Describe(host, friend));

        // The host comes back: it sees the same, living enemy, now run by the friend.
        host.EnterRoom(march, 0);
        world.Run(3);
        var hostAnt = host.Enemy("BigAnt");
        var friendAnt = friend.Enemy("BigAnt");
        Assert.True(hostAnt.Active && !hostAnt.Dead);
        Assert.Equal(GroupRole.Puppet, hostAnt.Core!.Role);
        Assert.True(Math.Abs(hostAnt.X - friendAnt.X) < 1.5f, $"positions disagree: {hostAnt.X} vs {friendAnt.X}");
    }
}
