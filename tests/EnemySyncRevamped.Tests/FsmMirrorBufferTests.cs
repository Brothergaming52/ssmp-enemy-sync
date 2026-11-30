using System.Collections.Generic;
using System.Linq;
using EnemySyncRevamped.Core;
using Xunit;

namespace EnemySyncRevamped.Tests;

public class FsmMirrorBufferTests {
    private const uint Fsm = 7;

    private static List<MirroredState> Drain(FsmMirrorBuffer buffer, bool latestOnly = false, int max = 16, double now = 0) {
        var output = new List<MirroredState>();
        buffer.TryDrain(Fsm, latestOnly, max, output, now);
        return output;
    }

    [Fact]
    public void ALateTransition_IsWaitedFor_InsteadOfBeingSkipped() {
        // "Appear" (2) is overtaken by "Chase" (3) on the network. Playing 3 first would skip the
        // state that reveals the enemy.
        var buffer = new FsmMirrorBuffer();
        buffer.Offer(1, Fsm, 1, "Spawn", false);
        Drain(buffer, now: 0);

        buffer.Offer(1, Fsm, 3, "Chase", false);
        Assert.Empty(Drain(buffer, now: 0.1));
        Assert.Empty(Drain(buffer, now: 0.3));

        buffer.Offer(1, Fsm, 2, "Appear", false);
        Assert.Equal(new[] { "Appear", "Chase" }, Drain(buffer, now: 0.35).Select(s => s.StateName));
    }

    [Fact]
    public void FirstTransitionsArrivingLate_AreWaitedFor_ButACurrentStateSnapshotIsPlayedAtOnce() {
        var buffer = new FsmMirrorBuffer();
        buffer.Offer(1, Fsm, 3, "Chase", false);
        Assert.Empty(Drain(buffer, now: 0));
        buffer.Offer(1, Fsm, 1, "Spawn", false);
        buffer.Offer(1, Fsm, 2, "Appear", false);
        Assert.Equal(new[] { "Spawn", "Appear", "Chase" }, Drain(buffer, now: 0.2).Select(s => s.StateName));

        var joiner = new FsmMirrorBuffer();
        joiner.Offer(1, Fsm, 57, "Chase", true);
        Assert.Equal(new[] { "Chase" }, Drain(joiner, now: 0).Select(s => s.StateName));
    }

    [Fact]
    public void ATransitionThatNeverArrives_DoesNotBlockTheEnemyForever() {
        var buffer = new FsmMirrorBuffer();
        buffer.Offer(1, Fsm, 1, "Spawn", false, now: 0);
        Drain(buffer, now: 0);

        buffer.Offer(1, Fsm, 3, "Chase", false, now: 1.0);
        Assert.Empty(Drain(buffer, now: 1.0));
        Assert.Empty(Drain(buffer, now: 1.0 + FsmMirrorBuffer.GapWait - 0.05));
        // Released by the gap wait itself (well before the stale cut-off), in order.
        var played = Drain(buffer, now: 1.0 + FsmMirrorBuffer.GapWait + 0.01);
        Assert.True(FsmMirrorBuffer.GapWait + 0.01 < FsmMirrorBuffer.StaleAfter);
        var only = Assert.Single(played);
        Assert.Equal("Chase", only.StateName);
        Assert.False(only.SkipIfCurrent);
    }

    [Fact]
    public void ABacklogTheCopyCouldNotPlay_GoesStraightToTheNewestState() {
        // The copy was inactive while the owner kept going: replaying all of it later would
        // replay the past in a burst.
        var buffer = new FsmMirrorBuffer();
        buffer.Offer(1, Fsm, 1, "Idle", false, now: 0);
        buffer.Offer(1, Fsm, 2, "Attack", false, now: 0.5);
        buffer.Offer(1, Fsm, 3, "Recover", false, now: 1.0);

        var played = Assert.Single(Drain(buffer, now: FsmMirrorBuffer.StaleAfter + 0.1));
        Assert.Equal("Recover", played.StateName);
        Assert.True(played.SkipIfCurrent);
    }

    [Fact]
    public void TransitionsArrivingOutOfOrder_ArePlayedInOrder_AndDuplicatesOnce() {
        var buffer = new FsmMirrorBuffer();
        buffer.Offer(1, Fsm, 3, "Attack", false);
        buffer.Offer(1, Fsm, 1, "Antic", false);
        buffer.Offer(1, Fsm, 2, "Jump", false);
        Assert.False(buffer.Offer(1, Fsm, 2, "Jump", false));

        Assert.Equal(new[] { "Antic", "Jump", "Attack" }, Drain(buffer).Select(s => s.StateName));
    }

    [Fact]
    public void TransitionOlderThanWhatWasAlreadyPlayed_IsDropped() {
        var buffer = new FsmMirrorBuffer();
        buffer.Offer(1, Fsm, 5, "Attack", true);
        Drain(buffer);

        Assert.False(buffer.Offer(1, Fsm, 4, "Antic", false));
        Assert.False(buffer.HasPending);
    }

    [Fact]
    public void NewOwner_DiscardsEverythingFromThePreviousOwner() {
        var buffer = new FsmMirrorBuffer();
        buffer.Offer(1, Fsm, 10, "Old Attack", false);

        Assert.True(buffer.Offer(2, Fsm, 1, "Idle", true));
        Assert.False(buffer.Offer(1, Fsm, 11, "Late Old", false));

        var played = Drain(buffer);
        Assert.Equal("Idle", Assert.Single(played).StateName);
        Assert.Equal(2u, buffer.Epoch);
    }

    [Fact]
    public void LatestOnly_PlaysJustTheNewestState_WithoutRestartingItIfAlreadyThere() {
        var buffer = new FsmMirrorBuffer();
        buffer.Offer(1, Fsm, 1, "Antic", false);
        buffer.Offer(1, Fsm, 2, "Charge", false);

        var played = Assert.Single(Drain(buffer, latestOnly: true));
        Assert.Equal("Charge", played.StateName);
        Assert.True(played.SkipIfCurrent);
        Assert.False(buffer.Offer(1, Fsm, 1, "Antic", false));
    }

    [Fact]
    public void WhenFarBehind_ItCatchesUpToTheNewestState() {
        var buffer = new FsmMirrorBuffer();
        for (uint seq = 1; seq <= FsmMirrorBuffer.CatchUpThreshold + 3; seq++) {
            buffer.Offer(1, Fsm, seq, "State " + seq, false);
        }

        var played = Assert.Single(Drain(buffer));
        Assert.Equal("State " + (FsmMirrorBuffer.CatchUpThreshold + 3), played.StateName);
    }

    [Fact]
    public void DrainRespectsTheLimit_AndKeepsTheRestForLater() {
        var buffer = new FsmMirrorBuffer();
        buffer.Offer(1, Fsm, 1, "A", false);
        buffer.Offer(1, Fsm, 2, "B", false);
        buffer.Offer(1, Fsm, 3, "C", false);

        Assert.Equal(new[] { "A", "B" }, Drain(buffer, max: 2).Select(s => s.StateName));
        Assert.Equal(new[] { "C" }, Drain(buffer, max: 2).Select(s => s.StateName));
    }

    [Fact]
    public void Reset_AcceptsAnOwnerStartingOverAtEpochOne() {
        var buffer = new FsmMirrorBuffer();
        buffer.Offer(5, Fsm, 3, "Attack", false);
        Drain(buffer);

        buffer.Reset();

        Assert.True(buffer.Offer(1, Fsm, 1, "Idle", true));
    }
}
