using System;
using System.Collections.Generic;

namespace EnemySyncRevamped.Core;

public readonly struct MirroredState {
    public readonly uint FsmId;
    public readonly string StateName;

    /// <summary>When true, skip the state if the FSM is already in it (do not restart its actions).</summary>
    public readonly bool SkipIfCurrent;

    /// <summary>The random seed the owner used for this state (0: none).</summary>
    public readonly uint Seed;

    public MirroredState(uint fsmId, string stateName, bool skipIfCurrent, uint seed = 0) {
        FsmId = fsmId;
        StateName = stateName;
        SkipIfCurrent = skipIfCurrent;
        Seed = seed;
    }
}

/// <summary>
/// Holds FSM transitions received from an enemy's owner until the local copy can play them.
/// Packets may arrive late, twice or out of order; this keeps them ordered by sequence number,
/// drops anything older than what was already played, and forgets everything from a previous
/// owner (lower epoch).
/// </summary>
public sealed class FsmMirrorBuffer {
    /// <summary>Oldest transitions are dropped beyond this many per FSM.</summary>
    public const int MaxPendingPerFsm = 32;

    /// <summary>When more than this many transitions are waiting, only the newest one is played.</summary>
    public const int CatchUpThreshold = 12;

    /// <summary>
    /// How long to wait for a missing transition before playing the ones after it. Transitions are
    /// sent reliably, so a gap means one is late (overtaken by a newer one), not lost.
    /// </summary>
    public const double GapWait = 1.1;

    /// <summary>
    /// Transitions that waited this long were not played because the copy could not play them
    /// (inactive, not started, in its spawn grace). Replaying them in a burst would only replay the
    /// past: the copy goes straight to the newest state instead.
    /// </summary>
    public const double StaleAfter = 2.0;

    private sealed class Entry {
        public uint LastAppliedSeq;
        public double GapSince = -1;
        public readonly List<(uint Seq, string State, bool Refresh, uint Seed, double ArrivedAt)> Pending = new();
    }

    private readonly Dictionary<uint, Entry> _entries = new();

    public uint Epoch { get; private set; }

    public bool HasPending {
        get {
            foreach (var entry in _entries.Values) {
                if (entry.Pending.Count > 0) return true;
            }
            return false;
        }
    }

    public IEnumerable<uint> FsmIds => _entries.Keys;

    /// <summary>Returns true if the transition was stored (it is new and from the current owner).</summary>
    public bool Offer(uint epoch, uint fsmId, uint seq, string stateName, bool isRefresh, uint seed = 0, double now = 0) {
        if (string.IsNullOrEmpty(stateName)) return false;
        if (epoch < Epoch) return false;
        if (epoch > Epoch) AdvanceEpoch(epoch);

        if (!_entries.TryGetValue(fsmId, out var entry)) {
            entry = new Entry();
            _entries[fsmId] = entry;
        }

        if (seq <= entry.LastAppliedSeq) return false;

        var pending = entry.Pending;
        int index = pending.Count;
        while (index > 0 && pending[index - 1].Seq > seq) index--;
        if (index > 0 && pending[index - 1].Seq == seq) return false;

        pending.Insert(index, (seq, stateName, isRefresh, seed, now));
        if (pending.Count > MaxPendingPerFsm) pending.RemoveAt(0);
        return true;
    }

    /// <summary>A new owner took over: everything from the previous owner is obsolete.</summary>
    public void AdvanceEpoch(uint epoch) {
        if (epoch <= Epoch) return;
        Epoch = epoch;
        _entries.Clear();
    }

    /// <summary>
    /// Moves the transitions to play for one FSM into <paramref name="output"/>.
    /// With <paramref name="latestOnly"/> (or when far behind) only the newest state is returned,
    /// marked so it is skipped if the FSM is already in it.
    /// </summary>
    public bool TryDrain(uint fsmId, bool latestOnly, int maxCount, List<MirroredState> output, double now) {
        if (!_entries.TryGetValue(fsmId, out var entry)) return false;
        var pending = entry.Pending;
        if (pending.Count == 0) return false;

        if (latestOnly || pending.Count > CatchUpThreshold || now - pending[0].ArrivedAt > StaleAfter) {
            var last = pending[pending.Count - 1];
            output.Add(new MirroredState(fsmId, last.State, true, last.Seed));
            entry.LastAppliedSeq = last.Seq;
            entry.GapSince = -1;
            pending.Clear();
            return true;
        }

        // A transition is missing before the next one waiting (owners number each stream from 1).
        // Skipping it could skip a state whose actions matter (e.g. the one that reveals an enemy
        // after its spawn intro), so wait for it briefly. A "current state" snapshot needs no wait.
        if (pending[0].Seq > entry.LastAppliedSeq + 1 && !pending[0].Refresh) {
            if (entry.GapSince < 0) entry.GapSince = now;
            if (now - entry.GapSince < GapWait) return false;
        }
        entry.GapSince = -1;

        // Play the run without gaps; a later gap gets its own wait on the next call.
        int limit = Math.Min(Math.Max(1, maxCount), pending.Count);
        int count = 1;
        while (count < limit && pending[count].Seq == pending[count - 1].Seq + 1) count++;
        for (int i = 0; i < count; i++) {
            output.Add(new MirroredState(fsmId, pending[i].State, pending[i].Refresh, pending[i].Seed));
        }
        entry.LastAppliedSeq = pending[count - 1].Seq;
        pending.RemoveRange(0, count);
        return true;
    }

    public void Clear() {
        _entries.Clear();
    }

    /// <summary>Forget everything including the epoch (new room visit / reconnect).</summary>
    public void Reset() {
        _entries.Clear();
        Epoch = 0;
    }
}
