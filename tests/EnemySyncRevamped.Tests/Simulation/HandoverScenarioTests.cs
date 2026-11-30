using System.Collections.Generic;
using System.Linq;
using EnemySyncRevamped.Core;
using Xunit;
using static EnemySyncRevamped.Tests.Simulation.Scenarios;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>
/// Ownership changes hands all the time (pausing, going down, leaving, walking away). A copy that
/// was following the owner has had its own one-time "state finished" events refused; after the
/// handover the boss must keep acting, not freeze in the state it was in.
/// </summary>
public class HandoverScenarioTests {
    private const string Boss = "BellBeast";

    public static IEnumerable<object[]> Runs() {
        foreach (var network in new[] { NetProfile.Lan, NetProfile.Bad }) {
            for (int seed = 1; seed <= 3; seed++) yield return new object[] { network, seed };
        }
    }

    private static SimClient OwnerOf(SimClient a, SimClient b) => a.Enemy(Boss).Core!.Root.Role == GroupRole.Owner ? a : b;

    /// <summary>The boss changes state on both screens in the next few seconds.</summary>
    private static void AssertBossKeepsActing(SimWorld world, string what, SimClient host, SimClient friend) {
        int hostBefore = host.Enemy(Boss).Fsm.History.Count;
        int friendBefore = friend.Enemy(Boss).Fsm.History.Count;
        world.Run(4);
        int hostMoves = host.Enemy(Boss).Fsm.History.Count - hostBefore;
        int friendMoves = friend.Enemy(Boss).Fsm.History.Count - friendBefore;
        Assert.True(hostMoves >= 2 && friendMoves >= 2,
            $"the boss froze after {what}: {hostMoves} state changes on the host, {friendMoves} on the friend " +
            $"(host in {host.Enemy(Boss).State}, friend in {friend.Enemy(Boss).State})\n" + Describe(host, friend));
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public void BossKeepsActing_WhenItsOwnerPausesAgainAndAgain(NetProfile network, int seed) {
        var (world, host, friend) = TwoPlayers(network, BossArena(), seed);
        Tough(host, friend);
        host.Brain.MoveTo = 26;
        friend.Brain.MoveTo = 27;
        Assert.True(world.RunUntil(() => host.Enemy(Boss).Core!.Root.Role != GroupRole.Unowned
                                         && host.Enemy(Boss).State is "Idle" or "Attack", 15), Describe(host, friend));

        for (int round = 0; round < 6; round++) {
            var owner = OwnerOf(host, friend);
            var other = owner == host ? friend : host;
            HoldUntilACopyWaitsOnARefusedExit(world, owner, other);
            // Pausing gives the boss up; the other player takes it.
            owner.Paused = true;
            world.Run(1.5 + round * 0.13);
            owner.Paused = false;
            AssertBossKeepsActing(world, $"pause #{round + 1} of {owner}", host, friend);
        }
    }

    /// <summary>
    /// A lag spike on the owner's side: the other player's copy finishes its state and has its
    /// FINISHED refused (it must wait for the owner), which is exactly when a handover freezes it.
    /// </summary>
    private static void HoldUntilACopyWaitsOnARefusedExit(SimWorld world, SimClient owner, SimClient other) {
        world.Net.Stall(owner.Id, world.Now + 2.5);
        Assert.True(world.RunUntil(() => other.Enemy(Boss).Fsm.StateFinished, 2.4),
            $"the copy never waited on a refused exit\n" + Describe(owner, other));
    }

    [Fact]
    public void ACopysGrabsAndLocks_OnlyTakeTheLocalHero_WhenTheEnemyIsAfterThem() {
        var (world, host, friend) = TwoPlayers(NetProfile.Lan, BossArena());
        host.Brain.MoveTo = 26;
        Assert.True(world.RunUntil(() => host.Enemy(Boss).Core!.Role == GroupRole.Owner, 15), Describe(host, friend));
        world.Run(1);
        var hostBoss = host.Enemy(Boss).Core!;
        var friendBoss = friend.Enemy(Boss).Core!;

        // The host runs the boss: on the host's screen it may grab the host.
        Assert.False(host.Sync.BlocksHeroEffects(hostBoss));
        // But not while the boss is after the friend: that move is for the friend, on the friend's screen.
        hostBoss.TargetId = friend.Sync.LocalId;
        Assert.True(host.Sync.BlocksHeroEffects(hostBoss));
        hostBoss.TargetId = host.Sync.LocalId;
        Assert.False(host.Sync.BlocksHeroEffects(hostBoss));
        // The friend's copy replays the host's moves, aimed at the host: they must not grab the friend...
        Assert.True(friend.Sync.BlocksHeroEffects(friendBoss));
        // ...unless the boss is after the friend right now (target rotation).
        friendBoss.RemoteTargetId = friend.Sync.LocalId;
        Assert.False(friend.Sync.BlocksHeroEffects(friendBoss));
        friendBoss.RemoteTargetId = host.Sync.LocalId;
        Assert.True(friend.Sync.BlocksHeroEffects(friendBoss));

        // Dead or no longer synced: the game runs it like single player.
        world.Disconnect(friend);
        Assert.False(friend.Sync.BlocksHeroEffects(friendBoss));
    }

    [Fact]
    public void AnEnemyThatDiesWhileATeammatesKillIsApplied_StillReportsItsOwnDeath() {
        // The host runs the boss, the friend runs a grunt. When the friend applies the boss's
        // death, the boss's death code may kill other enemies too (e.g. its summons): those
        // follow their own rules, so the friend's grunt reports its death to everyone.
        var room = new RoomTemplate {
            Name = "Two_Enemies",
            Enemies = {
                new EnemySpec { Key = Boss, Kind = EnemyKind.Boss, X = 50, Hp = 240 },
                new EnemySpec { Key = "Grunt", Kind = EnemyKind.Grunt, X = -10, Hp = 40 }
            }
        };
        var world = new SimWorld(NetProfile.Lan);
        var host = world.AddClient(1, "Host", isHost: true);
        var friend = world.AddClient(2, "Friend");
        host.EnterRoom(room, 45);
        friend.EnterRoom(room, -10);
        Assert.True(world.RunUntil(() => host.Enemy(Boss).Core!.Role == GroupRole.Owner
                                         && friend.Enemy("Grunt").Core!.Role == GroupRole.Owner, 10), Describe(host, friend));

        var friendBoss = friend.Enemy(Boss).Core!;
        var friendGrunt = friend.Enemy("Grunt").Core!;
        using (friend.Sync.RemoteDeathScope(friendBoss)) {
            Assert.True(friend.Sync.AllowDie(friendBoss, null, 0, 0));
            Assert.True(friend.Sync.AllowDie(friendGrunt, null, 0, 0));
        }
        Assert.True(friendGrunt.IsDeadNet, "the grunt's death was not reported");
        Assert.True(world.RunUntil(() => host.Enemy("Grunt").Dead, 2), "the grunt is still alive for the host\n" + Describe(host, friend));
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public void BossKeepsActing_WhenItsOwnerLeavesTheRoomAndComesBack(NetProfile network, int seed) {
        var arena = BossArena();
        var (world, host, friend) = TwoPlayers(network, arena, seed);
        Tough(host, friend);
        host.Brain.MoveTo = 26;
        friend.Brain.MoveTo = 27;
        Assert.True(world.RunUntil(() => host.Enemy(Boss).Core!.Root.Role != GroupRole.Unowned
                                         && host.Enemy(Boss).State is "Idle" or "Attack", 15), Describe(host, friend));

        for (int round = 0; round < 3; round++) {
            var owner = OwnerOf(host, friend);
            var other = owner == host ? friend : host;
            HoldUntilACopyWaitsOnARefusedExit(world, owner, other);
            owner.EnterRoom(Bench(), 0);
            int before = other.Enemy(Boss).Fsm.History.Count;
            world.Run(4);
            Assert.True(other.Enemy(Boss).Fsm.History.Count - before >= 2,
                $"the boss froze for {other} after {owner} left (in {other.Enemy(Boss).State})\n" + Describe(host, friend));
            owner.EnterRoom(arena, 0);
            owner.Brain.MoveTo = 26;
            world.Run(2);
        }
    }
}
