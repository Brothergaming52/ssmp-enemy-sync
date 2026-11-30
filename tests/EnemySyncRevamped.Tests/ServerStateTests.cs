using System.Linq;
using EnemySyncRevamped.Protocol;
using EnemySyncRevamped.Server;
using EnemySyncRevamped.Tests.Support;
using Xunit;

namespace EnemySyncRevamped.Tests;

public class ServerStateTests {
    private const string Room = "Bone_East_08";
    private const string OtherRoom = "Bone_East_09";
    private const uint Boss = 100;
    private const ushort A = 1, B = 2, C = 3;

    [Fact]
    public void OwnerKill_ReachesEveryoneInTheRoom_AndPlayersArrivingLaterToo() {
        // The Bell Beast report: the killing blow must reach the other player, and anyone
        // who enters afterwards must also see the boss as dead.
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Claim(A, Boss);
        h.ClearOutbox();

        var death = new EntityDeathPacket { EntityId = Boss, GroupId = Boss, Life = 0, HasDirection = true, Direction = 90 };
        h.Server.HandleDeath(A, death);

        Assert.Equal(new ushort[] { B }, h.RecipientsOf(death));
        Assert.True(h.Server.IsDead(Room, Boss));

        h.Join(C, Room);
        Assert.Same(death, h.SentTo<EntityDeathPacket>(C).Single());
    }

    [Fact]
    public void RepeatedDeathReports_AreRelayedOnlyOnce() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Claim(A, Boss);
        h.ClearOutbox();

        h.Server.HandleDeath(A, new EntityDeathPacket { EntityId = Boss, GroupId = Boss, Life = 0 });
        h.Server.HandleDeath(A, new EntityDeathPacket { EntityId = Boss, GroupId = Boss, Life = 0 });

        Assert.Single(h.SentTo<EntityDeathPacket>(B));
    }

    [Fact]
    public void DeathReportedByAPlayerWhoLostTheEnemyMeanwhile_StillCountsForEveryone() {
        // B ran the boss and killed it; ownership moved to A while the report was on its way.
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Join(C, Room);
        h.Claim(A, Boss);
        h.ClearOutbox();

        var death = new EntityDeathPacket { EntityId = Boss, GroupId = Boss, Life = 0 };
        h.Server.HandleDeath(B, death);

        Assert.True(h.Server.IsDead(Room, Boss));
        Assert.Equal(new[] { A, C }, h.RecipientsOf(death).OrderBy(id => id));
        Assert.Equal(A, h.Server.GetOwner(Room, Boss));
    }

    [Fact]
    public void DeathOfAnUnownedEnemy_IsAccepted_AndTheReporterBecomesOwner() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);

        h.Server.HandleDeath(B, new EntityDeathPacket { EntityId = Boss, GroupId = Boss, Life = 0 });

        Assert.True(h.Server.IsDead(Room, Boss));
        Assert.Equal(B, h.Server.GetOwner(Room, Boss));
        Assert.Single(h.SentTo<EntityDeathPacket>(A));
    }

    [Fact]
    public void EnemyThatRevives_CanDieAgain() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Claim(A, Boss);
        uint epoch = h.Server.GetEpoch(Room, Boss);
        h.Server.HandleDeath(A, new EntityDeathPacket { EntityId = Boss, GroupId = Boss, Life = 0 });

        h.Server.HandleEntityState(A, new EntityStatePacket { EntityId = Boss, GroupId = Boss, Epoch = epoch, Life = 1 });
        Assert.False(h.Server.IsDead(Room, Boss));

        h.ClearOutbox();
        h.Server.HandleDeath(A, new EntityDeathPacket { EntityId = Boss, GroupId = Boss, Life = 1 });
        Assert.True(h.Server.IsDead(Room, Boss));
        Assert.Single(h.SentTo<EntityDeathPacket>(B));

        // A late copy of the first death must not count again.
        h.ClearOutbox();
        h.Server.HandleDeath(A, new EntityDeathPacket { EntityId = Boss, GroupId = Boss, Life = 0 });
        Assert.Empty(h.Outbox);
    }

    [Fact]
    public void HitOnUnownedEnemy_MakesTheAttackerOwner_WithoutForwardingTheHit() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.ClearOutbox();

        h.Server.HandleDamage(B, new DamagePacket { EntityId = Boss, GroupId = Boss, Amount = 13 });

        Assert.Equal(B, h.Server.GetOwner(Room, Boss));
        Assert.DoesNotContain(h.Outbox, s => s.Id == PacketId.Damage);
    }

    [Fact]
    public void HitOnOwnedEnemy_GoesOnlyToTheOwner_WithTheRealAttackerId() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Join(C, Room);
        h.Claim(A, Boss);
        h.ClearOutbox();

        var hit = new DamagePacket { EntityId = Boss, GroupId = Boss, Amount = 13, AttackerId = 999 };
        h.Server.HandleDamage(B, hit);

        Assert.Equal(new ushort[] { A }, h.RecipientsOf(hit));
        Assert.Equal(B, hit.AttackerId);
    }

    [Fact]
    public void HitOnDeadEnemy_IsDropped() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Claim(A, Boss);
        h.Server.HandleDeath(A, new EntityDeathPacket { EntityId = Boss, GroupId = Boss, Life = 0 });
        h.ClearOutbox();

        h.Server.HandleDamage(B, new DamagePacket { EntityId = Boss, GroupId = Boss, Amount = 13 });

        Assert.Empty(h.Outbox);
    }

    [Fact]
    public void PlayerEnteringRoom_GetsOwnersLatestFsmStatesHpAndCocoonedTeammates() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Claim(A, Boss);
        uint epoch = h.Server.GetEpoch(Room, Boss);
        h.Server.HandleFsmState(A, new FsmStatePacket { GroupId = Boss, Epoch = epoch, FsmId = 7, Seq = 1, StateName = "Roar" });
        var latest = new FsmStatePacket { GroupId = Boss, Epoch = epoch, FsmId = 7, Seq = 2, StateName = "Charge", Seed = 0xC0FFEE };
        h.Server.HandleFsmState(A, latest);
        var hp = new EntityHpPacket { EntityId = Boss, GroupId = Boss, Epoch = epoch, Hp = 340, HpSeq = 5 };
        h.Server.HandleHp(A, hp);
        h.Server.HandleCocoonState(B, new CocoonStatePacket { Status = CocoonStatus.Cocooned, Hp = 20, MaxHp = 25 });
        h.ClearOutbox();

        h.Join(C, Room);

        var owner = h.SentTo<EntityOwnerPacket>(C).Single();
        Assert.Equal(A, owner.OwnerId);
        Assert.Equal(epoch, owner.Epoch);
        var fsm = h.SentTo<FsmStatePacket>(C).Single();
        Assert.Equal(latest.StateName, fsm.StateName);
        Assert.Equal(latest.Seq, fsm.Seq);
        Assert.True(fsm.IsRefresh, "a newcomer gets the current state, not a transition to wait on");
        Assert.Equal(latest.Seed, fsm.Seed);
        Assert.Same(hp, h.SentTo<EntityHpPacket>(C).Single());
        var cocoon = h.SentTo<CocoonStatePacket>(C).Single();
        Assert.Equal(B, cocoon.PlayerId);
        Assert.Equal(CocoonStatus.Cocooned, cocoon.Status);
    }

    [Fact]
    public void FsmStatesOfAPreviousOwner_AreNotPartOfTheSnapshot() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Claim(A, Boss);
        uint epoch = h.Server.GetEpoch(Room, Boss);
        h.Server.HandleFsmState(A, new FsmStatePacket { GroupId = Boss, Epoch = epoch, FsmId = 7, Seq = 1, StateName = "Roar" });
        h.Server.HandleRelease(A, new ReleasePacket { GroupId = Boss, Epoch = epoch });
        h.ClearOutbox();

        h.Join(C, Room);

        Assert.Empty(h.SentTo<FsmStatePacket>(C));
    }

    [Fact]
    public void PlayerLeavingRoomWhileCocooned_IsShownStandingAgainToEveryone() {
        // The "still shown as a cocoon" report: the clear must reach players in any room.
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Join(C, OtherRoom);
        h.Server.HandleCocoonState(A, new CocoonStatePacket { Status = CocoonStatus.Cocooned, Hp = 25, MaxHp = 25 });
        var cocooned = h.SentTo<CocoonStatePacket>(B).Single();
        Assert.Empty(h.SentTo<CocoonStatePacket>(C));
        h.ClearOutbox();

        h.Server.HandleSceneEnter(A, new SceneEnterPacket { Scene = "Bellshrine" });

        var toB = h.SentTo<CocoonStatePacket>(B).Single();
        var toC = h.SentTo<CocoonStatePacket>(C).Single();
        Assert.Equal(CocoonStatus.Standing, toB.Status);
        Assert.Equal(A, toB.PlayerId);
        Assert.True(toB.Seq > cocooned.Seq);
        Assert.Same(toB, toC);
    }

    [Fact]
    public void CocoonStatusNumbers_KeepIncreasing_WhenAPlayerReconnectsWithTheSameId() {
        // Clients drop status updates numbered below the last one they saw for that player.
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Server.HandleCocoonState(A, new CocoonStatePacket { Status = CocoonStatus.Cocooned });
        uint before = h.SentTo<CocoonStatePacket>(B).Max(p => p.Seq);

        h.Join(A, Room); // A's game reconnected
        h.ClearOutbox();
        h.Server.HandleCocoonState(A, new CocoonStatePacket { Status = CocoonStatus.Cocooned });

        Assert.True(h.SentTo<CocoonStatePacket>(B).Single().Seq > before);
    }

    [Fact]
    public void CocoonStrike_GoesOnlyToTheCocoonedPlayerInTheSameRoom() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Join(C, OtherRoom);

        h.Server.HandleCocoonHit(B, new CocoonHitPacket { TargetPlayerId = A, Damage = 5 });
        Assert.Empty(h.SentTo<CocoonHitPacket>(A));

        h.Server.HandleCocoonState(A, new CocoonStatePacket { Status = CocoonStatus.Cocooned });
        h.Server.HandleCocoonHit(C, new CocoonHitPacket { TargetPlayerId = A, Damage = 5 });
        Assert.Empty(h.SentTo<CocoonHitPacket>(A));

        var strike = new CocoonHitPacket { TargetPlayerId = A, Damage = 5, AttackerId = 77 };
        h.Server.HandleCocoonHit(B, strike);
        Assert.Equal(new ushort[] { A }, h.RecipientsOf(strike));
        Assert.Equal(B, strike.AttackerId);
    }

    [Fact]
    public void SpawnAnnouncements_AreOnlyRelayedFromTheSpawnersCurrentOwner() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Claim(A, Boss);
        uint epoch = h.Server.GetEpoch(Room, Boss);
        h.ClearOutbox();

        h.Server.HandleSpawnNotice(B, new SpawnNoticePacket { GroupId = Boss, Epoch = epoch, PrefabHash = 5, Ordinal = 0 });
        h.Server.HandleSpawnNotice(A, new SpawnNoticePacket { GroupId = Boss, Epoch = epoch - 1, PrefabHash = 5, Ordinal = 0 });
        Assert.Empty(h.Outbox);

        var notice = new SpawnNoticePacket { GroupId = Boss, Epoch = epoch, PrefabHash = 5, Ordinal = 0 };
        h.Server.HandleSpawnNotice(A, notice);
        Assert.Equal(new ushort[] { B }, h.RecipientsOf(notice));
    }

    [Fact]
    public void LivingSpawns_AreGivenToAPlayerEnteringTheRoom_UntilTheyDieOrTheOwnerRemovesThem() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Claim(A, Boss);
        uint epoch = h.Server.GetEpoch(Room, Boss);
        SpawnNoticePacket Notice(uint spawnId, byte flags = 0) =>
            new() { GroupId = Boss, Epoch = epoch, PrefabHash = 5, Ordinal = spawnId, SpawnId = spawnId, X = spawnId, Flags = flags };

        h.Server.HandleSpawnNotice(A, Notice(200));
        h.Server.HandleSpawnNotice(A, Notice(201));
        h.Server.HandleSpawnNotice(A, Notice(202));
        h.Server.HandleDeath(A, new EntityDeathPacket { EntityId = 200, GroupId = 200 });
        h.Server.HandleSpawnNotice(A, Notice(201, SpawnNoticePacket.FlagRemoved));
        // Only the spawner's or the spawn's owner may remove it.
        h.Server.HandleSpawnNotice(B, Notice(202, SpawnNoticePacket.FlagRemoved));
        h.ClearOutbox();

        h.Join(C, Room);

        var given = Assert.Single(h.SentTo<SpawnNoticePacket>(C), n => !n.IsFloor);
        Assert.Equal(202u, given.SpawnId);
        Assert.True(given.IsSnapshot);
        Assert.Equal(202f, given.X);

        // And the highest number used so far, dead spawns included, so C never reuses one.
        var floor = Assert.Single(h.SentTo<SpawnNoticePacket>(C), n => n.IsFloor);
        Assert.Equal(202u, floor.Ordinal);
    }

    [Fact]
    public void AnOlderCocoonStatusArrivingLate_DoesNotOverwriteANewerOne() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        // A went down (1), then was revived (2); the "down" message is resent and arrives last.
        h.Server.HandleCocoonState(A, new CocoonStatePacket { Status = CocoonStatus.Cocooned, Seq = 1 });
        h.Server.HandleCocoonState(A, new CocoonStatePacket { Status = CocoonStatus.Standing, Seq = 2 });
        h.ClearOutbox();

        h.Server.HandleCocoonState(A, new CocoonStatePacket { Status = CocoonStatus.Cocooned, Seq = 1 });

        Assert.Empty(h.SentTo<CocoonStatePacket>(B));
        h.Join(C, Room);
        Assert.Empty(h.SentTo<CocoonStatePacket>(C));
    }

    [Fact]
    public void Welcome_CarriesThePlayerIdAndTheHostSettings() {
        var h = new ServerHarness { Settings = new SyncSettings { CocoonHealth = 40, ReviveHealth = 3, ExtraEnemyHealthPerPlayer = 0.5f } };

        h.Server.HandleHello(B, new HelloPacket());

        var welcome = h.SentTo<WelcomePacket>(B).Single();
        Assert.Equal(B, welcome.PlayerId);
        Assert.Equal(40, welcome.Settings.CocoonHealth);
        Assert.Equal(3, welcome.Settings.ReviveHealth);
        Assert.Equal(0.5f, welcome.Settings.ExtraEnemyHealthPerPlayer);
        Assert.NotSame(h.Settings, welcome.Settings);
    }
}
