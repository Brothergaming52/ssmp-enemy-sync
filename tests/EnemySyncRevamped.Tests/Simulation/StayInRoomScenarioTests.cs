using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static EnemySyncRevamped.Tests.Simulation.Scenarios;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>
/// Community reports on the original addon: bosses rolling out of the arena, enemies flying
/// straight up out of the map at a stun or attack, "go in one by one" as the workaround.
/// Every enemy on every screen is checked every frame; players enter together.
/// </summary>
public class StayInRoomScenarioTests {
    /// <summary>A normal hop peaks around 1.4; anything far above that has escaped gravity.</summary>
    private const float MaxHeight = 3f;

    public static IEnumerable<object[]> Runs() {
        foreach (var network in new[] { NetProfile.Lan, NetProfile.Bad }) {
            for (int seed = 1; seed <= 10; seed++) yield return new object[] { network, seed };
        }
    }

    /// <summary>Runs until the condition holds, failing on the first enemy found outside the room.</summary>
    private static void RunInsideTheRoom(SimWorld world, Func<bool> until, double timeout, params SimClient[] clients) {
        double end = world.Now + timeout;
        while (world.Now < end && !until()) {
            world.Step();
            foreach (var client in clients) {
                if (client.Room == null) continue;
                foreach (var enemy in client.Room.All) {
                    if (!enemy.Active) continue;
                    bool outside = enemy.X < SimEnemy.WallLeft - 0.5f || enemy.X > SimEnemy.WallRight + 0.5f
                                   || enemy.Y > MaxHeight || enemy.Y < -0.5f;
                    Assert.False(outside,
                        $"{enemy} left the room at x={enemy.X:F1} y={enemy.Y:F1} (state {enemy.State}, t={world.Now:F2})\n{Describe(clients)}");
                }
            }
        }
        Assert.True(until(), "scenario did not finish\n" + Describe(clients));
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public void BossWithSummons_PlayersEnteringTogether(NetProfile network, int seed) {
        var (world, host, friend) = TwoPlayers(network, BossArena(summons: true), seed);
        Tough(host, friend);
        host.Brain.MoveTo = 26;
        friend.Brain.MoveTo = 26;
        FightEverything(host, friend);
        RunInsideTheRoom(world, () => host.Enemy("BellBeast").Dead && friend.Enemy("BellBeast").Dead
                                      && host.Room!.Minions.All(m => m.Dead) && friend.Room!.Minions.All(m => m.Dead), 150, host, friend);
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public void Gauntlet_PlayersEnteringTogether(NetProfile network, int seed) {
        var (world, host, friend) = TwoPlayers(network, Gauntlet(), seed);
        Tough(host, friend);
        host.Brain.MoveTo = 20;
        friend.Brain.MoveTo = 20;
        FightEverything(host, friend);
        RunInsideTheRoom(world, () => host.Room!.Arena!.Completed && friend.Room!.Arena!.Completed, 90, host, friend);
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public void Gauntlet_SecondPlayerArrivingMidFight(NetProfile network, int seed) {
        var gauntlet = Gauntlet();
        var world = new SimWorld(network, seed);
        var host = world.AddClient(1, "Host", isHost: true);
        var friend = world.AddClient(2, "Friend");
        Tough(host, friend);
        host.BenchRoom = friend.BenchRoom = Bench();
        host.EnterRoom(gauntlet, 0);
        friend.EnterRoom(Bench(), 0);
        world.Run(1);
        host.Brain.MoveTo = 20;
        FightEverything(host);
        RunInsideTheRoom(world, () => host.Room!.Arena!.Wave >= 1, 40, host);

        friend.EnterRoom(gauntlet, 0);
        friend.Brain.MoveTo = 20;
        FightEverything(friend);
        RunInsideTheRoom(world, () => host.Room!.Arena!.Completed && friend.Room!.Arena!.Completed, 90, host, friend);
    }
}
