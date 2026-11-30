using System.Collections.Generic;
using EnemySyncRevamped.Core.Client;
using HarmonyLib;
using HutongGames.PlayMaker;

namespace EnemySyncRevamped.Client;

/// <summary>
/// Tells whether the code running right now is a copy of an enemy that another player runs, and
/// whose moves are not aimed at the local player (see <see cref="EnemySyncClient.BlocksHeroEffects"/>).
/// Hero grabs, locks and direct hits made from such code are refused (Patches/HeroGatePatches.cs).
///
/// "Running right now" covers both the mod's own stack (state entries and updates, including
/// mirrored states applied from the mod's update) and PlayMaker's own stack (events, triggers),
/// so a copy's action that sends an event to the hero's own FSM is still recognised.
/// </summary>
internal static class HeroGate {
    // PlayMaker keeps one stack for the whole game (a readonly static field), so it is read once.
    private static readonly Stack<Fsm>? PlayMakerStack = TryGetPlayMakerStack();

    public static bool BlocksNow() {
        if (!EnemySync.Active) return false;

        var ours = RuntimeSpawns.ExecutingStack;
        for (int i = ours.Count - 1; i >= 0; i--) {
            if (TryGetRoot(ours[i], out var root)) return EnemySync.Client.BlocksHeroEffects(root);
        }

        var theirs = PlayMakerStack;
        if (theirs == null) return false;
        // Only entries pushed since the last moment no FSM was running: PlayMaker does not pop an
        // FSM whose action threw, and such a leftover must not decide anything later.
        if (theirs.Count < _idleDepth) _idleDepth = theirs.Count;
        int live = theirs.Count - _idleDepth;
        foreach (var fsm in theirs) {
            if (live-- <= 0) break;
            if (TryGetRoot(fsm, out var root)) return EnemySync.Client.BlocksHeroEffects(root);
        }
        return false;
    }

    private static int _idleDepth;

    /// <summary>Called every frame from a point where no FSM is running: what is on PlayMaker's stack then is left over.</summary>
    public static void MarkIdle() {
        var theirs = PlayMakerStack;
        if (theirs == null) return;
        if (theirs.Count > _idleDepth) Log.Verbose($"PlayMaker left {theirs.Count} FSM(s) on its stack after an error; ignoring them");
        _idleDepth = theirs.Count;
    }

    private static bool TryGetRoot(Fsm? fsm, out EnemyCore root) {
        // A sub-FSM (RunFSM action) belongs to its host FSM.
        while (fsm != null && fsm.IsSubFsm) fsm = fsm.Host;
        bool found = FsmGate.TryGetSynced(fsm, out root, out _);
        if (found) root = root.Root;
        return found;
    }

    private static Stack<Fsm>? TryGetPlayMakerStack() {
        try {
            return (Stack<Fsm>?)AccessTools.Field(typeof(FsmExecutionStack), "fsmExecutionStack")?.GetValue(null);
        } catch (System.Exception e) {
            Log.Info("PlayMaker's execution stack is not readable; only the mod's own stack is used: " + e.Message);
            return null;
        }
    }
}
