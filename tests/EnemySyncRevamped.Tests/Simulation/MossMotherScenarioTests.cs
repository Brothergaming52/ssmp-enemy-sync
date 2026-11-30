using System;
using System.Collections.Generic;
using System.Linq;
using EnemySyncRevamped.Core;
using EnemySyncRevamped.Core.Client;
using Xunit;
using static EnemySyncRevamped.Tests.Simulation.Scenarios;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>
/// The Moss Mother reports: minions not appearing for the second player, hits from invisible
/// things, and enemies that ignore a teammate's hits or never hurt them. The fake boss slams the
/// ceiling; each game rolls its own rock and minion positions and its own number of minions, and
/// minions come from a small pre-made set, like the real game.
/// </summary>
public class MossMotherScenarioTests {
    private const string Boss = "MossMother";

    /// <summary>
    /// Longest a living minion may exist on one screen only: a minion the other game did not make
    /// itself is created there after <see cref="SpawnTracker.CreateDelay"/>, plus network delay.
    /// </summary>
    private const double MaxOnOneScreen = SpawnTracker.CreateDelay + 1.5;

    public static IEnumerable<object[]> Runs() {
        foreach (var network in new[] { NetProfile.Lan, NetProfile.Bad }) {
            for (int seed = 1; seed <= 6; seed++) yield return new object[] { network, seed };
        }
    }

    /// <summary>
    /// With random sync off, each game rolls its own slams: the spawn reconciliation (remove extras,
    /// create missing ones) must keep the screens in agreement on its own. That is also what happens
    /// for random choices made outside synced states.
    /// </summary>
    public static IEnumerable<object[]> FightRuns() {
        foreach (bool randomSync in new[] { true, false }) {
            foreach (var run in Runs()) yield return new object[] { run[0], run[1], randomSync };
        }
    }

    /// <summary>Checks every frame that each living minion exists on every screen in the room, and is visible where the others see it.</summary>
    private sealed class MinionWatch {
        private readonly SimClient[] _clients;
        private readonly Dictionary<SimEnemy, double> _unmatchedSince = new();
        private readonly Dictionary<SimEnemy, double> _hiddenSince = new();
        public double WorstUnmatched;
        public double WorstHidden;
        public string Report = "";

        public MinionWatch(params SimClient[] clients) {
            _clients = clients;
        }

        public bool Run(SimWorld world, Func<bool> until, double timeout) {
            double end = world.Now + timeout;
            while (world.Now < end) {
                if (until()) return true;
                world.Step();
                Check(world.Now);
            }
            return until();
        }

        private void Check(double now) {
            foreach (var client in _clients) {
                if (client.Room == null) continue;
                var others = _clients.Where(o => o != client && o.Sync.Active && o.Room != null && o.Room.Name == client.Room.Name).ToList();
                foreach (var minion in client.Room.Minions) {
                    if (!minion.Active || minion.Dead || others.Count == 0) {
                        _unmatchedSince.Remove(minion);
                        _hiddenSince.Remove(minion);
                        continue;
                    }
                    var partners = others.Select(o => o.Room!.Minions.FirstOrDefault(m =>
                        m.Core != null && minion.Core != null && m.Core.Id == minion.Core.Id && m.Active && !m.Dead)).ToList();
                    Track(_unmatchedSince, minion, partners.Any(p => p == null), now, ref WorstUnmatched,
                        "has no living copy on the other screen");
                    Track(_hiddenSince, minion, !minion.Visible && partners.Any(p => p != null && p.Visible), now, ref WorstHidden,
                        "is invisible while the other screen shows it");
                }
            }
        }

        private void Track(Dictionary<SimEnemy, double> since, SimEnemy minion, bool bad, double now, ref double worst, string what) {
            if (!bad) {
                since.Remove(minion);
                return;
            }
            if (!since.TryGetValue(minion, out double start)) {
                since[minion] = now;
                return;
            }
            double seconds = now - start;
            if (seconds <= worst) return;
            worst = seconds;
            Report = $"{minion} {what} for {seconds:F1}s (state {minion.State}, id {minion.Core?.Id.ToString() ?? "none"}, " +
                     $"history {string.Join(" > ", minion.Fsm.History.TakeLast(8))})" + Environment.NewLine + Describe(_clients);
        }
    }

    private static bool NoLivingMinions(SimClient client) => client.Room!.Minions.All(m => !m.Active || m.Dead);

    private static int InvisibleHits(SimClient client) => client.Events.Count(e => e.StartsWith("invisible-hit"));

    private static IEnumerable<SimEnemy> LivingMinions(SimClient client) =>
        client.Room!.Minions.Where(m => m.Active && !m.Dead && m.Core != null);

    [Theory]
    [MemberData(nameof(FightRuns))]
    public void FightingTogether_EveryMinionIsSharedAndVisible_AndNothingInvisibleHits(NetProfile network, int seed, bool randomSync) {
        var (world, host, friend) = TwoPlayers(network, MossMotherArena(), seed, randomSync);
        Tough(host, friend);
        host.Brain.MoveTo = 26;
        friend.Brain.MoveTo = 33;
        FightEverything(host, friend);

        var watch = new MinionWatch(host, friend);
        bool finished = watch.Run(world,
            () => host.Enemy(Boss).Dead && friend.Enemy(Boss).Dead && NoLivingMinions(host) && NoLivingMinions(friend), 300);

        Assert.True(finished, "the fight did not finish\n" + Describe(host, friend));
        Assert.True(host.Count("minion-dropped") + friend.Count("minion-dropped") >= 4, "too few minions to test anything\n" + Describe(host, friend));
        Assert.True(InvisibleHits(host) + InvisibleHits(friend) == 0,
            $"invisible hits: host {InvisibleHits(host)}, friend {InvisibleHits(friend)}\n" + Describe(host, friend));
        Assert.True(watch.WorstUnmatched < MaxOnOneScreen, $"a minion was on one screen only for {watch.WorstUnmatched:F1}s: " + watch.Report);
        Assert.True(watch.WorstHidden < 1.0, $"a minion was invisible on one screen for {watch.WorstHidden:F1}s: " + watch.Report);
        Assert.Equal(1, host.Count("reward:" + Boss));
        Assert.Equal(1, friend.Count("reward:" + Boss));
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public void EverySlamRollsTheSameRocksAndMinionsOnBothScreens(NetProfile network, int seed) {
        var (world, host, friend) = TwoPlayers(network, MossMotherArena(), seed);
        Tough(host, friend);
        host.Brain.Target = Boss;
        friend.Brain.MoveTo = 33;
        Assert.True(world.RunUntil(() => host.Events.Count(e => e.StartsWith("minion-roll")) >= 3, 120), Describe(host, friend));
        world.Run(2);

        // Each game rolled its slams with the owner's seeds: same rock places, same minion counts.
        string[] Rolls(SimClient c) => c.Events.Where(e => e.StartsWith("rocks:") || e.StartsWith("minion-roll:")).ToArray();
        var hostRolls = Rolls(host);
        var friendRolls = Rolls(friend);
        int common = Math.Min(hostRolls.Length, friendRolls.Length);
        Assert.True(common >= 4, Describe(host, friend));
        Assert.Equal(hostRolls.Take(common), friendRolls.Take(common));
    }

    public static IEnumerable<object[]> RemovalRuns() {
        foreach (var network in new[] { NetProfile.Lan, NetProfile.Bad }) {
            yield return new object[] { network, false };
            yield return new object[] { network, true };
        }
    }

    [Theory]
    [MemberData(nameof(RemovalRuns))]
    public void MinionRemovedByItsOwnersGameWithoutDying_DisappearsForEveryone(NetProfile network, bool destroyed) {
        var (world, host, friend) = TwoPlayers(network, MossMotherArena(), 2);
        Tough(host, friend);
        host.Brain.Target = Boss;
        friend.Brain.MoveTo = 33;

        SimEnemy? ownerCopy = null;
        SimClient? owner = null;
        SimClient? other = null;
        Assert.True(world.RunUntil(() => {
            foreach (var (a, b) in new[] { (host, friend), (friend, host) }) {
                ownerCopy = LivingMinions(a).FirstOrDefault(m => m.Core!.Root.Role == GroupRole.Owner && m.State is "Chase" or "Bite"
                                                                && LivingMinions(b).Any(c => c.Core!.Id == m.Core.Id));
                owner = a;
                other = b;
                if (ownerCopy != null) return true;
            }
            return false;
        }, 120), Describe(host, friend));
        host.Brain.Target = null;
        uint id = ownerCopy!.Core!.Id;

        // The owner's game puts it away without a death (a scripted despawn, for example), and
        // not back into the boss's set, so the boss does not bring it back under its old ID.
        // Or destroys it (many summons are destroyed when they despawn): unregistered at once.
        ownerCopy.Pooled = false;
        var core = ownerCopy.Core;
        ownerCopy.SetActive(false);
        if (destroyed) {
            owner!.Sync.Unregister(core);
            ownerCopy.Core = null;
        }
        var watch = new MinionWatch(host, friend);
        watch.Run(world, () => false, 4);

        Assert.False(other!.Room!.Minions.Any(m => m.Core?.Id == id && m.Active), $"minion {id} is still on the other screen\n" + Describe(host, friend));
        Assert.True(watch.WorstUnmatched < MaxOnOneScreen, $"a minion was on one screen only for {watch.WorstUnmatched:F1}s: " + watch.Report);

        // A player arriving later does not get it either.
        var late = world.AddClient(3, "Late");
        Tough(late);
        late.EnterRoom(MossMotherArena(), 20);
        world.Run(4);
        Assert.DoesNotContain(late.Room!.Minions, m => m.Core?.Id == id && m.Active);
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void MinionsDroppedWhileNobodyRanTheBoss_EndUpAsTheNewOwnersOnes(NetProfile network) {
        var room = MossMotherArena();
        room.Enemies[0].MinionsBelow = 1.1f;
        var (world, host, friend) = TwoPlayers(network, room, 4);
        Tough(host, friend);

        // Nobody takes the boss yet: each game runs it alone and rolls its own minions, until the
        // two games have different numbers of them.
        host.Sync.Policy.ClaimRadius = friend.Sync.Policy.ClaimRadius = 0;
        host.Brain.MoveTo = 26;
        friend.Brain.MoveTo = 34;
        Assert.True(world.RunUntil(() => LivingMinions(host).Any() && LivingMinions(friend).Any()
                                         && LivingMinions(host).Count() != LivingMinions(friend).Count(), 60),
            "the games never rolled different numbers of minions\n" + Describe(host, friend));
        Assert.Equal(GroupRole.Unowned, host.Enemy(Boss).Core!.Role);
        room.Enemies[0].MinionsBelow = 0; // no more minions from here on: only the extras matter

        // The player with fewer minions takes the boss: the other screen must remove its extras.
        var (owner, other) = LivingMinions(host).Count() < LivingMinions(friend).Count() ? (host, friend) : (friend, host);
        owner.Sync.Policy.ClaimRadius = 18;
        Assert.True(world.RunUntil(() => owner.Enemy(Boss).Core!.Role == GroupRole.Owner, 10), Describe(host, friend));
        world.Run(SpawnTracker.ConfirmWait + 1.5);

        var ownerIds = LivingMinions(owner).Select(m => m.Core!.Id).OrderBy(id => id).ToList();
        var otherIds = LivingMinions(other).Select(m => m.Core!.Id).OrderBy(id => id).ToList();
        Assert.NotEmpty(ownerIds);
        Assert.Equal(ownerIds, otherIds);
        Assert.True(other.Count("minion-discarded") >= 1, Describe(host, friend));
        Assert.DoesNotContain(host.Room!.Minions, m => m.Active && !m.Dead && m.Core == null);
        Assert.DoesNotContain(friend.Room!.Minions, m => m.Active && !m.Dead && m.Core == null);
    }

    [Theory]
    [MemberData(nameof(Networks), MemberType = typeof(Scenarios))]
    public void PlayerArrivingMidFight_GetsTheMinionsAlreadyThere(NetProfile network) {
        var world = new SimWorld(network, 3);
        var host = world.AddClient(1, "Host", isHost: true);
        var friend = world.AddClient(2, "Friend");
        Tough(host, friend);
        host.BenchRoom = friend.BenchRoom = Bench();
        host.EnterRoom(MossMotherArena(), 0);
        friend.EnterRoom(Bench(), 0);
        world.Run(1);

        // The host fights the boss alone, ignoring its minions, until some are running around.
        host.Brain.Target = Boss;
        Assert.True(world.RunUntil(() => LivingMinions(host).Count(m => m.State is "Chase" or "Bite") >= 2, 120), Describe(host));
        host.Brain.Target = null;

        friend.EnterRoom(MossMotherArena(), 4);
        var alreadyThere = LivingMinions(host).Select(m => m.Core!.Id).ToHashSet();
        var watch = new MinionWatch(host, friend);
        watch.Run(world, () => false, 3);

        // Every minion that was there when the friend arrived is on the friend's screen, run by the host.
        var hostMinions = LivingMinions(host).Where(m => alreadyThere.Contains(m.Core!.Id)).ToList();
        Assert.NotEmpty(hostMinions);
        foreach (var minion in hostMinions) {
            var copy = friend.Room!.Minions.FirstOrDefault(m => m.Core?.Id == minion.Core!.Id);
            Assert.True(copy != null && copy.Active && !copy.Dead, $"{minion} is missing for the arriving player\n" + Describe(host, friend));
            Assert.True(copy!.Visible, $"{copy} is invisible\n" + Describe(host, friend));
            Assert.Equal(GroupRole.Puppet, copy.Core!.Root.Role);
            // It follows the owner's copy (a moment behind on a slow network, during lunges).
            Assert.True(copy.Core.FollowsRemotePose, $"{copy} does not follow its owner\n" + Describe(host, friend));
            Assert.True(Math.Abs(copy.X - minion.X) < 3f, $"{copy} is at {copy.X:F1}, the owner's at {minion.X:F1}");
        }
        // And nothing else is on one screen only for long (new drops included).
        Assert.True(watch.WorstUnmatched < MaxOnOneScreen, $"a minion was on one screen only for {watch.WorstUnmatched:F1}s: " + watch.Report);
        Assert.Equal(0, InvisibleHits(friend));
    }
}
