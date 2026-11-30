using System.Linq;
using EnemySyncRevamped.Core.Client;
using EnemySyncRevamped.Tests.Simulation;
using Xunit;

namespace EnemySyncRevamped.Tests;

public class RandomSyncTests {
    private sealed class NoFsm : IFsmHandle {
        public string Name => "Control";
        public bool IsReady => true;
        public string ActiveState => "";
        public bool StateFinished => false;
        public bool HasState(string state) => true;
        public void EnterMirroredState(string state) { }
        public void SendEvent(string eventName) { }
    }

    private static FsmSlot Slot() => new(new NoFsm(), 1);

    private static uint[] Draw(SimGameRandom random, int count) => Enumerable.Range(0, count).Select(_ => random.NextUInt()).ToArray();

    [Fact]
    public void AStateGetsTheSameDrawsOnEveryGame_WhateverEachGamesOwnSequenceWas_AndThatSequenceIsUntouched() {
        var ownerGame = new SimGameRandom(111);
        var copyGame = new SimGameRandom(999);
        var owner = new RandomSync(ownerGame);
        var copy = new RandomSync(copyGame);
        var ownerAfter = new SimGameRandom(111);

        owner.BeginEntry(Slot(), 4242);
        var ownerDraws = Draw(ownerGame, 5);
        owner.EndEntry();
        copy.BeginEntry(Slot(), 4242);
        var copyDraws = Draw(copyGame, 5);
        copy.EndEntry();

        Assert.Equal(ownerDraws, copyDraws);
        // The owner's game continues exactly as if the state had not drawn anything.
        Assert.Equal(Draw(ownerAfter, 3), Draw(ownerGame, 3));
        Assert.Equal(0, owner.Depth);
    }

    [Fact]
    public void UpdatesContinueTheStatesSequence_ButNotIntoTheNextState() {
        var a = new SimGameRandom(1);
        var b = new SimGameRandom(2);
        var syncA = new RandomSync(a);
        var syncB = new RandomSync(b);
        var slotA = Slot();
        var slotB = Slot();

        // Game A draws everything on entry; game B draws part on entry and the rest in an update.
        syncA.BeginEntry(slotA, 77);
        var allAtOnce = Draw(a, 4);
        syncA.EndEntry();
        syncB.BeginEntry(slotB, 77);
        var first = Draw(b, 2);
        syncB.EndEntry();
        b.NextUInt(); // the game's own draws between frames do not matter
        syncB.BeginUpdate(slotB);
        var rest = Draw(b, 2);
        syncB.EndUpdate();
        Assert.Equal(allAtOnce, first.Concat(rest).ToArray());

        // An update that switches to another state: the new state keeps its own sequence.
        syncB.BeginUpdate(slotB);
        syncB.BeginEntry(slotB, 5);
        b.NextUInt();
        syncB.EndEntry();
        b.NextUInt();
        syncB.EndUpdate();

        var fresh = new RandomSync(new SimGameRandom(3));
        var reference = Slot();
        fresh.BeginEntry(reference, 5);
        var expected = new SimGameRandom(0);
        expected.Seed(5);
        expected.NextUInt();
        fresh.EndEntry();
        syncB.BeginUpdate(slotB);
        Assert.Equal(expected.NextUInt(), b.NextUInt());
        syncB.EndUpdate();
    }

    [Fact]
    public void ANestedSeededStateDoesNotShiftTheOuterOne() {
        var game = new SimGameRandom(10);
        var sync = new RandomSync(game);
        var reference = new SimGameRandom(0);
        reference.Seed(900);

        sync.BeginEntry(Slot(), 900);
        uint first = game.NextUInt();
        sync.BeginEntry(Slot(), 31); // another FSM entered from inside this state's actions
        game.NextUInt();
        game.NextUInt();
        sync.EndEntry();
        uint second = game.NextUInt();
        sync.EndEntry();

        Assert.Equal(reference.NextUInt(), first);
        Assert.Equal(reference.NextUInt(), second);
    }

    [Fact]
    public void AnUnseededStateInsideASeededOne_DoesNotUseUpItsSequence() {
        // On the owner, a child FSM restarted by a state's actions gets its own seed; on a copy it
        // is entered unseeded. Either way the outer state's draws must stay the same.
        var game = new SimGameRandom(10);
        var sync = new RandomSync(game);
        var reference = new SimGameRandom(0);
        reference.Seed(900);

        sync.BeginEntry(Slot(), 900);
        sync.BeginEntry(Slot(), 0);
        game.NextUInt();
        sync.EndEntry();
        uint first = game.NextUInt();
        sync.EndEntry();

        Assert.Equal(reference.NextUInt(), first);
        Assert.Equal(0, sync.Depth);
    }

    [Fact]
    public void SeedZero_LeavesTheGamesOwnSequenceAlone() {
        var game = new SimGameRandom(5);
        var reference = new SimGameRandom(5);
        var sync = new RandomSync(game);
        var slot = Slot();

        sync.BeginEntry(slot, 0);
        Assert.Equal(reference.NextUInt(), game.NextUInt());
        sync.EndEntry();
        sync.BeginUpdate(slot);
        Assert.Equal(reference.NextUInt(), game.NextUInt());
        sync.EndUpdate();
        Assert.Equal(0, sync.Depth);
    }
}
