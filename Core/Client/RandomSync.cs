using System.Collections.Generic;

namespace EnemySyncRevamped.Core.Client;

/// <summary>The game's shared random number generator (UnityEngine.Random in the real game).</summary>
public interface IGameRandom {
    /// <summary>A copy of its current state.</summary>
    object Capture();

    void Restore(object state);

    void Seed(uint seed);
}

/// <summary>
/// Makes an enemy's random choices the same on every player's game.
///
/// When the owner's game enters a state of a synced FSM, it picks a seed, runs the state's
/// actions with the game's random generator set to that seed, and sends the seed with the state.
/// A copy entering the same state uses the same seed, so the state's random choices (which attack,
/// where rocks fall, how many minions) come out the same. The state's per-frame updates continue
/// the same random sequence. Outside these moments the game's own random sequence is untouched:
/// it is saved before and restored after.
///
/// Not covered: enemies nobody owns (each game runs them on its own anyway), C# code that runs
/// outside FSM states, and random draws whose order depends on frame timing.
/// </summary>
public sealed class RandomSync {
    private readonly IGameRandom _random;
    private readonly Stack<Scope> _scopes = new();
    private int _seededOpen;

    private readonly struct Scope {
        public readonly object? Saved;
        public readonly FsmSlot? Slot;
        public readonly int Entry;

        /// <summary>A seeded state: its sequence is kept for its updates.</summary>
        public readonly bool Seeded;

        public Scope(object? saved, FsmSlot? slot, int entry, bool seeded) {
            Saved = saved;
            Slot = slot;
            Entry = entry;
            Seeded = seeded;
        }
    }

    public RandomSync(IGameRandom random) {
        _random = random;
    }

    /// <summary>Scopes currently open (for tests).</summary>
    public int Depth => _scopes.Count;

    /// <summary>Before a state's actions run. Seed 0: the game's own sequence.</summary>
    public void BeginEntry(FsmSlot? slot, uint seed) {
        if (slot != null) {
            slot.RandomEntry++;
            slot.StateRandom = null;
        }
        if (seed != 0) {
            _scopes.Push(new Scope(_random.Capture(), slot, slot?.RandomEntry ?? 0, seeded: true));
            _seededOpen++;
            _random.Seed(seed);
            return;
        }
        // Unseeded, but inside a seeded state (e.g. a child object's FSM restarted by that state's
        // actions): whatever it draws must not use up the outer state's sequence, which the owner
        // keeps separate. Its draws are undone when it ends.
        _scopes.Push(_seededOpen > 0 ? new Scope(_random.Capture(), null, 0, seeded: false) : default);
    }

    /// <summary>After a state's entry actions ran (always called, even after an exception).</summary>
    public void EndEntry() => End();

    /// <summary>Before a state's per-frame update.</summary>
    public void BeginUpdate(FsmSlot? slot) {
        var stream = slot?.StateRandom;
        if (stream == null) {
            _scopes.Push(default);
            return;
        }
        _scopes.Push(new Scope(_random.Capture(), slot, slot!.RandomEntry, seeded: true));
        _seededOpen++;
        _random.Restore(stream);
    }

    /// <summary>After a state's per-frame update (always called).</summary>
    public void EndUpdate() => End();

    private void End() {
        if (_scopes.Count == 0) return;
        var scope = _scopes.Pop();
        if (scope.Saved == null) return;
        if (scope.Seeded) {
            _seededOpen--;
            // The state's later updates continue this sequence, unless the FSM has moved on to
            // another state meanwhile (that state has its own sequence).
            if (scope.Slot != null && scope.Slot.RandomEntry == scope.Entry) scope.Slot.StateRandom = _random.Capture();
        }
        _random.Restore(scope.Saved);
    }
}
