using System;
using EnemySyncRevamped.Core.Client;
using HutongGames.PlayMaker;

namespace EnemySyncRevamped.Client;

/// <summary>
/// Decides whether a PlayMaker transition may happen. Puppet enemies cannot change state by
/// themselves; they only enter the states their owner sends, through <see cref="Apply"/>.
/// </summary>
internal static class FsmGate {
    /// <summary>
    /// Enters an owner's state. SetState switches directly (exit, then enter) without a transition,
    /// so the gate is not involved. The FSM is marked as running meanwhile, so the old state's exit
    /// actions and the new state's actions are recognised as this enemy's (hero gate, spawns).
    /// </summary>
    public static void Apply(Fsm fsm, string stateName) {
        RuntimeSpawns.PushFsm(fsm);
        try {
            fsm.SetState(stateName);
        } catch (Exception e) {
            Log.WarnOnce("setstate-" + stateName, $"Could not enter mirrored state '{stateName}': {e.Message}");
        } finally {
            RuntimeSpawns.PopFsm();
        }
    }

    /// <summary>Called from the Fsm.DoTransition prefix. Returns true to block the transition.</summary>
    public static bool ShouldBlock(Fsm fsm, FsmTransition? transition) {
        if (!EnemySync.Active || fsm == null) return false;
        if (!TryGetSynced(fsm, out var root, out var slot)) return false;
        return EnemySync.Client.ShouldBlockTransition(root, slot, transition?.EventName);
    }

    /// <summary>
    /// The synced group and slot of a running FSM. Sub-FSMs (run by RunFSM actions) share their
    /// host's component but are not that FSM: they run freely inside their host's states.
    /// </summary>
    public static bool TryGetSynced(Fsm? fsm, out EnemyCore root, out FsmSlot slot) {
        root = null!;
        slot = null!;
        if (fsm == null || fsm.IsSubFsm || !(fsm.Owner is PlayMakerFSM owner) || owner.Fsm != fsm) return false;
        return EnemyRegistry.TryGetFsm(owner, out root, out slot);
    }
}
