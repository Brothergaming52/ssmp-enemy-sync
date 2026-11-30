using EnemySyncRevamped.Client;
using GlobalEnums;
using HarmonyLib;
using UnityEngine;

namespace EnemySyncRevamped.Patches;

// A copy of an enemy run by another player replays its owner's moves. Grabs, control locks,
// pushes, silk drains and scripted hits in those moves were aimed at the owner's player, so they
// must not take the local hero (unless the enemy is after the local player: see HeroGate).
// Only taking things away is refused: giving control back, unparenting, restoring gravity and
// similar releases always go through, so nobody can get stuck.

[HarmonyPatch(typeof(HeroController), nameof(HeroController.RelinquishControl))]
internal static class Gate_RelinquishControl {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.RelinquishControlNotVelocity))]
internal static class Gate_RelinquishControlNotVelocity {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.StopAnimationControl))]
internal static class Gate_StopAnimationControl {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.StopAnimationControlVersioned))]
internal static class Gate_StopAnimationControlVersioned {
    private static bool Prefix(ref int __result) {
        if (!HeroGate.BlocksNow()) return true;
        __result = 0;
        return false;
    }
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.SetHeroParent))]
internal static class Gate_SetHeroParent {
    private static bool Prefix(Transform newParent) => newParent == null || !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.AffectedByGravity))]
internal static class Gate_AffectedByGravity {
    private static bool Prefix(bool gravityApplies) => gravityApplies || !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.AddInputBlocker))]
internal static class Gate_AddInputBlocker {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.StartRoarLock))]
internal static class Gate_StartRoarLock {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.StartRoarLockNoRecoil))]
internal static class Gate_StartRoarLockNoRecoil {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.ShoveOff))]
internal static class Gate_ShoveOff {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.SetSilkRegenBlocked))]
internal static class Gate_SetSilkRegenBlocked {
    private static bool Prefix(bool isBlocked) => !isBlocked || !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.SetIsMaggoted))]
internal static class Gate_SetIsMaggoted {
    private static bool Prefix(bool value) => !value || !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeSilk), new[] { typeof(int) })]
internal static class Gate_TakeSilk {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeSilk), new[] { typeof(int), typeof(SilkSpool.SilkTakeSource) })]
internal static class Gate_TakeSilkFromSource {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

// Scripted hits (an FSM action hitting the hero directly, e.g. during a grab). Hits from an
// enemy's hitbox touching the hero do not run inside an FSM action and are not affected.

[HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeQuickDamage), new[] { typeof(int), typeof(bool) })]
internal static class Gate_TakeQuickDamage {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeQuickDamage), new[] { typeof(int), typeof(bool), typeof(bool) })]
internal static class Gate_TakeQuickDamageFractured {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeQuickDamageSimple))]
internal static class Gate_TakeQuickDamageSimple {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeChompDamage))]
internal static class Gate_TakeChompDamage {
    private static bool Prefix() => !HeroGate.BlocksNow();
}

// The direct-hit actions change the hero (parry, invincibility) before calling TakeDamage, so
// they are stopped as a whole.

[HarmonyPatch(typeof(HutongGames.PlayMaker.Actions.DamageHeroDirectly), nameof(HutongGames.PlayMaker.Actions.DamageHeroDirectly.OnEnter))]
internal static class Gate_DamageHeroDirectly {
    private static bool Prefix(HutongGames.PlayMaker.Actions.DamageHeroDirectly __instance) {
        if (!HeroGate.BlocksNow()) return true;
        __instance.Finish();
        return false;
    }
}

[HarmonyPatch(typeof(HutongGames.PlayMaker.Actions.DamageHeroDirectlyV2), nameof(HutongGames.PlayMaker.Actions.DamageHeroDirectlyV2.OnEnter))]
internal static class Gate_DamageHeroDirectlyV2 {
    private static bool Prefix(HutongGames.PlayMaker.Actions.DamageHeroDirectlyV2 __instance) {
        if (!HeroGate.BlocksNow()) return true;
        __instance.Finish();
        return false;
    }
}

/// <summary>
/// Enemy roars reach the hero as events sent to its FSMs (by the roar emitter actions), not
/// through StartRoarLock. A copy's roar aimed at another player does not stun the local hero.
/// "ROAR EXIT" always goes through.
/// </summary>
[HarmonyPatch(typeof(FSMUtility), nameof(FSMUtility.SendEventToGameObject), new[] { typeof(GameObject), typeof(string), typeof(bool) })]
internal static class Gate_RoarEvents {
    private static bool Prefix(GameObject go, string eventName) {
        if (go == null || eventName == null || !eventName.StartsWith("ROAR ", System.StringComparison.Ordinal) || eventName == "ROAR EXIT") return true;
        var hero = HeroController.SilentInstance;
        if (hero == null || go != hero.gameObject) return true;
        return !HeroGate.BlocksNow();
    }
}
