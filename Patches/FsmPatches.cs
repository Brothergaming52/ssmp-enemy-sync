using System;
using EnemySyncRevamped.Client;
using EnemySyncRevamped.Core.Client;
using HarmonyLib;
using HutongGames.PlayMaker;

namespace EnemySyncRevamped.Patches;

/// <summary>Puppet enemies may not change FSM state by themselves (see <see cref="FsmGate"/>).</summary>
[HarmonyPatch(typeof(Fsm), nameof(Fsm.DoTransition))]
internal static class Patch_Fsm_DoTransition {
    private static bool Prefix(Fsm __instance, FsmTransition transition, ref bool __result) {
        if (!EnemySync.Active) return true;
        if (!FsmGate.ShouldBlock(__instance, transition)) return true;
        __result = false;
        return false;
    }
}

/// <summary>
/// Entering a state of a synced FSM, before its actions run: owners stream it (so states keep
/// their order even when one state's actions switch another FSM), and the actions run with the
/// state's random seed (see <see cref="RandomSync"/>). While a state is entered, the FSM is also
/// remembered as "currently running", so enemies it spawns can be attributed to it.
/// </summary>
[HarmonyPatch(typeof(Fsm), nameof(Fsm.EnterState))]
internal static class Patch_Fsm_EnterState {
    private static void Prefix(Fsm __instance, FsmState state, out bool __state) {
        RuntimeSpawns.PushFsm(__instance);
        __state = false;
        if (!EnemySync.Active || state == null) return;
        if (!FsmGate.TryGetSynced(__instance, out var root, out var slot)) return;
        uint seed = EnemySync.Client.OnFsmEnteringState(root, slot, state.Name);
        EnemySync.Client.Random.BeginEntry(slot, seed);
        __state = true;
    }

    private static Exception? Finalizer(Exception? __exception, bool __state) {
        if (__state) EnemySync.Client.Random.EndEntry();
        RuntimeSpawns.PopFsm();
        return __exception;
    }
}

/// <summary>
/// A state's per-frame work continues its random sequence. Enemies spawned by "spawn over time"
/// actions are attributed to the FSM updating them.
/// </summary>
internal static class FsmUpdateScope {
    public static void Begin(Fsm fsm, out bool scoped) {
        RuntimeSpawns.PushFsm(fsm);
        scoped = false;
        if (!EnemySync.Active || !FsmGate.TryGetSynced(fsm, out _, out var slot)) return;
        EnemySync.Client.Random.BeginUpdate(slot);
        scoped = true;
    }

    public static Exception? End(Exception? exception, bool scoped) {
        if (scoped) EnemySync.Client.Random.EndUpdate();
        RuntimeSpawns.PopFsm();
        return exception;
    }
}

[HarmonyPatch(typeof(Fsm), nameof(Fsm.UpdateState))]
internal static class Patch_Fsm_UpdateState {
    private static void Prefix(Fsm __instance, out bool __state) => FsmUpdateScope.Begin(__instance, out __state);

    private static Exception? Finalizer(Exception? __exception, bool __state) => FsmUpdateScope.End(__exception, __state);
}

[HarmonyPatch(typeof(Fsm), nameof(Fsm.FixedUpdateState))]
internal static class Patch_Fsm_FixedUpdateState {
    private static void Prefix(Fsm __instance, out bool __state) => FsmUpdateScope.Begin(__instance, out __state);

    private static Exception? Finalizer(Exception? __exception, bool __state) => FsmUpdateScope.End(__exception, __state);
}

[HarmonyPatch(typeof(Fsm), nameof(Fsm.LateUpdateState))]
internal static class Patch_Fsm_LateUpdateState {
    private static void Prefix(Fsm __instance, out bool __state) => FsmUpdateScope.Begin(__instance, out __state);

    private static Exception? Finalizer(Exception? __exception, bool __state) => FsmUpdateScope.End(__exception, __state);
}
