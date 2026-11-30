using System.Linq;
using EnemySyncRevamped.Protocol;
using EnemySyncRevamped.Server;
using EnemySyncRevamped.Tests.Support;
using Xunit;

namespace EnemySyncRevamped.Tests;

public class ServerOwnershipTests {
    private const string Room = "Bone_East_08";
    private const string OtherRoom = "Bone_East_09";
    private const uint Boss = 100;
    private const ushort A = 1, B = 2, C = 3, D = 4;

    [Fact]
    public void ClaimOnUnownedEnemy_GrantsOwnership_AndOnlyPlayersInThatRoomAreTold() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Join(C, OtherRoom);
        h.ClearOutbox();

        h.Claim(A, Boss);

        Assert.Equal(A, h.Server.GetOwner(Room, Boss));
        var owner = h.SentTo<EntityOwnerPacket>(A).Single();
        Assert.Equal(new ushort[] { A, B }, h.RecipientsOf(owner).OrderBy(x => x));
        Assert.Empty(h.SentTo<EntityOwnerPacket>(C));
    }

    [Fact]
    public void SecondClaim_WhileOwnerIsActiveAndClose_IsDenied_AndClaimerLearnsTheOwner() {
        var h = new ServerHarness();
        h.Join(A, Room, position: (0, 0));
        h.Join(B, Room, position: (2, 0));
        h.Claim(A, Boss);
        h.ClearOutbox();

        h.Claim(B, Boss);

        Assert.Equal(A, h.Server.GetOwner(Room, Boss));
        var reply = h.SentTo<EntityOwnerPacket>(B).Single();
        Assert.Equal(A, reply.OwnerId);
        Assert.Empty(h.SentTo<EntityOwnerPacket>(A));
    }

    [Theory]
    [InlineData(20f, 15f, A)] // host preferred when the other player is not much closer
    [InlineData(20f, 5f, C)]  // a clearly closer player wins over the host
    public void OwnerLeavingRoom_HandsEnemyToBestRemainingPlayer(float hostDistance, float otherDistance, ushort expected) {
        var h = new ServerHarness();
        h.Join(A, Room, isHost: true, position: (hostDistance, 0));
        h.Join(B, Room, position: (1, 0));
        h.Join(C, Room, position: (otherDistance, 0));
        h.Claim(B, Boss, x: 0, y: 0);
        uint epochBefore = h.Server.GetEpoch(Room, Boss);
        h.ClearOutbox();

        h.Server.HandleSceneEnter(B, new SceneEnterPacket { Scene = OtherRoom });

        Assert.Equal(expected, h.Server.GetOwner(Room, Boss));
        Assert.True(h.Server.GetEpoch(Room, Boss) > epochBefore);
        Assert.Contains(h.SentTo<EntityOwnerPacket>(A), p => p.OwnerId == expected);
        Assert.Contains(h.SentTo<EntityOwnerPacket>(C), p => p.OwnerId == expected);
    }

    [Fact]
    public void Disconnect_BehavesLikeLeavingTheRoom() {
        var h = new ServerHarness();
        h.Join(A, Room, position: (0, 0));
        h.Join(B, Room, position: (3, 0));
        h.Claim(A, Boss);

        h.Server.HandlePlayerDisconnect(A);

        Assert.Equal(B, h.Server.GetOwner(Room, Boss));
        Assert.Equal(new ushort[] { B }, h.Server.GetMembers(Room));
    }

    [Fact]
    public void ReconnectingWithTheSamePlayerId_StartsClean_AndHandsItsEnemiesOver() {
        var h = new ServerHarness();
        h.Join(A, Room, position: (0, 0));
        h.Join(B, Room, position: (1, 0));
        h.Claim(A, Boss);

        h.Server.HandleHello(A, new HelloPacket());

        Assert.Equal(B, h.Server.GetOwner(Room, Boss));
        Assert.Equal(new ushort[] { B }, h.Server.GetMembers(Room));
    }

    [Fact]
    public void LastPlayerLeaving_ForgetsTheRoom_SoNoEnemyStaysDeadOnTheNextVisit() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Claim(A, Boss);
        h.Server.HandleDeath(A, new EntityDeathPacket { EntityId = Boss, GroupId = Boss, Life = 0 });
        Assert.True(h.Server.IsDead(Room, Boss));

        h.Server.HandleSceneEnter(A, new SceneEnterPacket { Scene = OtherRoom });
        Assert.False(h.Server.HasScene(Room));

        h.ClearOutbox();
        h.Server.HandleSceneEnter(A, new SceneEnterPacket { Scene = Room });
        Assert.False(h.Server.IsDead(Room, Boss));
        Assert.Empty(h.SentTo<EntityDeathPacket>(A));
    }

    [Fact]
    public void Release_IsOnlyAcceptedFromTheOwnerWithTheCurrentEpoch() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Claim(A, Boss);
        uint epoch = h.Server.GetEpoch(Room, Boss);

        h.Server.HandleRelease(B, new ReleasePacket { GroupId = Boss, Epoch = epoch });
        h.Server.HandleRelease(A, new ReleasePacket { GroupId = Boss, Epoch = epoch - 1 });
        Assert.Equal(A, h.Server.GetOwner(Room, Boss));

        h.Server.HandleRelease(A, new ReleasePacket { GroupId = Boss, Epoch = epoch });
        Assert.Equal(EnemySyncServer.NoOwner, h.Server.GetOwner(Room, Boss));
    }

    [Fact]
    public void Release_HandsTheEnemyToTheNearestStandingTeammate() {
        var h = new ServerHarness();
        h.Join(A, Room, position: (10, 0));
        h.Join(B, Room, position: (14, 0));
        h.Join(C, Room, position: (12, 0));
        h.Join(D, Room, position: (30, 0));
        h.Claim(A, Boss, x: 12, y: 0);
        // C is closest but downed; B (2 away) is nearer than D (18 away).
        h.Server.HandleCocoonState(C, new CocoonStatePacket { Status = CocoonStatus.Cocooned });

        h.Server.HandleRelease(A, new ReleasePacket { GroupId = Boss, Epoch = h.Server.GetEpoch(Room, Boss), HandOver = true });

        Assert.Equal(B, h.Server.GetOwner(Room, Boss));
    }

    [Fact]
    public void Release_IsNotHandedBackToWhoeverJustGaveItUp() {
        // A and B both paused next to it: without this they would pass it back and forth.
        var h = new ServerHarness();
        h.Join(A, Room, position: (10, 0));
        h.Join(B, Room, position: (14, 0));
        h.Join(C, Room, position: (35, 0));
        h.Claim(A, Boss, x: 12, y: 0);

        h.Server.HandleRelease(A, new ReleasePacket { GroupId = Boss, Epoch = h.Server.GetEpoch(Room, Boss), HandOver = true });
        Assert.Equal(B, h.Server.GetOwner(Room, Boss));
        h.Server.HandleRelease(B, new ReleasePacket { GroupId = Boss, Epoch = h.Server.GetEpoch(Room, Boss), HandOver = true });
        Assert.Equal(C, h.Server.GetOwner(Room, Boss));

        // Later on, A can be given it again.
        h.Now += 10;
        h.Server.HandleRelease(C, new ReleasePacket { GroupId = Boss, Epoch = h.Server.GetEpoch(Room, Boss), HandOver = true });
        Assert.Equal(A, h.Server.GetOwner(Room, Boss));
    }

    [Fact]
    public void Release_GoesToNobody_WhenTheEnemyIsInactive_OrNoTeammateIsNear() {
        var h = new ServerHarness();
        h.Join(A, Room, position: (10, 0));
        h.Join(B, Room, position: (14, 0));
        h.Claim(A, Boss, x: 12, y: 0);
        h.Server.HandleRelease(A, new ReleasePacket { GroupId = Boss, Epoch = h.Server.GetEpoch(Room, Boss), HandOver = false });
        Assert.Equal(EnemySyncServer.NoOwner, h.Server.GetOwner(Room, Boss));

        h.Now += 10;
        h.Claim(A, Boss, x: 12, y: 0);
        h.Positions[B] = (200, 0);
        h.Server.HandleRelease(A, new ReleasePacket { GroupId = Boss, Epoch = h.Server.GetEpoch(Room, Boss), HandOver = true });
        Assert.Equal(EnemySyncServer.NoOwner, h.Server.GetOwner(Room, Boss));
    }

    [Fact]
    public void PacketsFromAPreviousOwner_AreNotRelayed() {
        var h = new ServerHarness();
        h.Join(A, Room);
        h.Join(B, Room);
        h.Claim(A, Boss);
        uint oldEpoch = h.Server.GetEpoch(Room, Boss);
        h.Server.HandleRelease(A, new ReleasePacket { GroupId = Boss, Epoch = oldEpoch });
        h.Claim(B, Boss);
        uint newEpoch = h.Server.GetEpoch(Room, Boss);
        h.ClearOutbox();

        var stale = new EntityStatePacket { EntityId = Boss, GroupId = Boss, Epoch = oldEpoch };
        h.Server.HandleEntityState(A, stale);
        h.Server.HandleFsmState(A, new FsmStatePacket { GroupId = Boss, Epoch = oldEpoch, FsmId = 1, Seq = 9, StateName = "Attack" });
        Assert.Empty(h.Outbox);

        var current = new EntityStatePacket { EntityId = Boss, GroupId = Boss, Epoch = newEpoch };
        h.Server.HandleEntityState(B, current);
        Assert.Equal(new ushort[] { A }, h.RecipientsOf(current));
    }

    [Fact]
    public void StimulusClaim_HandsASleepingBossToWhoeverWakesIt() {
        // A owns the boss (it walked close first) but B's game is the one triggering the wake-up.
        var h = new ServerHarness();
        h.Join(A, Room, position: (0, 0));
        h.Join(B, Room, position: (1, 0));
        h.Claim(A, Boss);
        uint epoch = h.Server.GetEpoch(Room, Boss);

        // Right after A took it, a stimulus does not steal it yet.
        h.Now = 0.5;
        h.Claim(B, Boss, ClaimReason.Stimulus);
        Assert.Equal(A, h.Server.GetOwner(Room, Boss));

        // A keeps sending heartbeats and refresh snapshots, but its boss never left its sleeping state.
        h.Now = 3.0;
        h.Server.HandleEntityState(A, new EntityStatePacket { EntityId = Boss, GroupId = Boss, Epoch = epoch });
        h.Server.HandleFsmState(A, new FsmStatePacket { GroupId = Boss, Epoch = epoch, FsmId = 1, Seq = 1, IsRefresh = true, StateName = "Sleep" });
        h.Claim(B, Boss, ClaimReason.Proximity);
        Assert.Equal(A, h.Server.GetOwner(Room, Boss));

        h.Claim(B, Boss, ClaimReason.Stimulus);
        Assert.Equal(B, h.Server.GetOwner(Room, Boss));
    }

    [Fact]
    public void StimulusClaim_NeverStealsAnEnemyTheOwnerIsFighting_EvenDuringALongPause() {
        var h = new ServerHarness();
        h.Join(A, Room, position: (0, 0));
        h.Join(B, Room, position: (1, 0));
        h.Claim(A, Boss);
        uint epoch = h.Server.GetEpoch(Room, Boss);

        h.Now = 1.0;
        h.Server.HandleFsmState(A, new FsmStatePacket { GroupId = Boss, Epoch = epoch, FsmId = 1, Seq = 1, StateName = "Attack" });
        h.Now = 3.5;
        h.Server.HandleEntityState(A, new EntityStatePacket { EntityId = Boss, GroupId = Boss, Epoch = epoch });

        h.Claim(B, Boss, ClaimReason.Stimulus);

        Assert.Equal(A, h.Server.GetOwner(Room, Boss));
    }

    [Theory]
    [InlineData(100f, true)]
    [InlineData(20f, false)]
    public void ClaimFromNearbyPlayer_TakesEnemyOnlyWhenOwnerIsFarAway(float ownerX, bool expectTransfer) {
        var h = new ServerHarness();
        h.Join(A, Room, position: (ownerX, 0));
        h.Join(B, Room, position: (5, 0));
        h.Claim(A, Boss, x: 0, y: 0);
        uint epoch = h.Server.GetEpoch(Room, Boss);
        h.Server.HandleEntityState(A, new EntityStatePacket { EntityId = Boss, GroupId = Boss, Epoch = epoch, X = 0, Y = 0 });

        h.Claim(B, Boss);

        Assert.Equal(expectTransfer ? B : A, h.Server.GetOwner(Room, Boss));
    }

    [Fact]
    public void OwnerThatStopsSendingAnything_LosesTheEnemy() {
        var h = new ServerHarness();
        h.Join(A, Room, position: (0, 0));
        h.Join(B, Room, position: (1, 0));
        h.Claim(A, Boss);

        h.Now = 10;
        h.Claim(B, Boss);

        Assert.Equal(B, h.Server.GetOwner(Room, Boss));
    }

    [Fact]
    public void CocoonedOwner_LosesTheEnemy_AndCocoonedPlayersCannotClaim() {
        var h = new ServerHarness();
        h.Join(A, Room, position: (0, 0));
        h.Join(B, Room, position: (1, 0));
        h.Claim(A, Boss);

        h.Server.HandleCocoonState(B, new CocoonStatePacket { Status = CocoonStatus.Cocooned });
        h.Claim(B, Boss);
        Assert.Equal(A, h.Server.GetOwner(Room, Boss));

        h.Server.HandleCocoonState(B, new CocoonStatePacket { Status = CocoonStatus.Standing });
        h.Server.HandleCocoonState(A, new CocoonStatePacket { Status = CocoonStatus.Cocooned });
        h.Claim(B, Boss);
        Assert.Equal(B, h.Server.GetOwner(Room, Boss));
    }
}
