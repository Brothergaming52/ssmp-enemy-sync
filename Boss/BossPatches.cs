using System;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using EnemySyncing.Networking;
using SSMP.Math;
using EnemySyncing.Patches;
using Vector3 = UnityEngine.Vector3;
using Quaternion = UnityEngine.Quaternion;

namespace EnemySyncing.Boss;

[HarmonyPatch(typeof(CreateObject), "OnEnter")]
internal class Patch_CreateObject {
    private static bool Prefix(CreateObject __instance) {
        if (__instance == null || __instance.Fsm == null || __instance.Fsm.GameObject == null) return true;

        if (Patch_FsmEnterState.IsRemoteExecuting) {
            __instance.Finish();
            return false;
        }

        var ea = SpawnerBossResolver.Resolve(__instance.Fsm.GameObject);
        if (ea == null) return true; // Non-boss/hero object — allow freely

        if (ea.controllerId != ushort.MaxValue && !ea.isController) {
            __instance.Finish();
            return false;
        }

        return true;
    }

    private static void Postfix(CreateObject __instance) {
        if (__instance == null || __instance.Fsm == null || __instance.Fsm.GameObject == null) return;

        var ea = SpawnerBossResolver.Resolve(__instance.Fsm.GameObject);
        if (ea == null) return;

        if (ea.isController && __instance.storeObject != null && !__instance.storeObject.IsNone) {
            GameObject? spawned = __instance.storeObject.Value;
            if (spawned != null) {
                ea.OnProjectileSpawned(spawned);
            }
        }
    }
}

[HarmonyPatch(typeof(SpawnObjectFromGlobalPool), "OnEnter")]
internal class Patch_SpawnObjectFromGlobalPool {
    private static bool Prefix(SpawnObjectFromGlobalPool __instance) {
        if (__instance == null || __instance.Fsm == null || __instance.Fsm.GameObject == null) return true;

        if (Patch_FsmEnterState.IsRemoteExecuting) {
            __instance.Finish();
            return false;
        }

        var ea = SpawnerBossResolver.Resolve(__instance.Fsm.GameObject);
        if (ea == null) return true; // Non-boss/hero object — allow freely

        if (ea.controllerId != ushort.MaxValue && !ea.isController) {
            __instance.Finish();
            return false;
        }

        return true;
    }

    private static void Postfix(SpawnObjectFromGlobalPool __instance) {
        if (__instance == null || __instance.Fsm == null || __instance.Fsm.GameObject == null) return;

        var ea = SpawnerBossResolver.Resolve(__instance.Fsm.GameObject);
        if (ea == null) return;

        if (ea.isController && __instance.storeObject != null && !__instance.storeObject.IsNone) {
            GameObject? spawned = __instance.storeObject.Value;
            if (spawned != null) {
                ea.OnProjectileSpawned(spawned);
            }
        }
    }
}

[HarmonyPatch(typeof(FlingObjectsFromGlobalPool), "OnEnter")]
internal class Patch_FlingObjectsFromGlobalPool {
    private static bool Prefix(FlingObjectsFromGlobalPool __instance) {
        if (__instance == null || __instance.Fsm == null || __instance.Fsm.GameObject == null) return true;

        if (Patch_FsmEnterState.IsRemoteExecuting) {
            __instance.Finish();
            return false;
        }

        var ea = SpawnerBossResolver.Resolve(__instance.Fsm.GameObject);
        if (ea == null) return true; // Non-boss/hero object — allow freely

        if (ea.controllerId != ushort.MaxValue && !ea.isController) {
            __instance.Finish();
            return false;
        }

        Patch_BossSpawner_Helper.ActiveBossSpawner = ea;
        return true;
    }

    private static void Postfix() {
        Patch_BossSpawner_Helper.ActiveBossSpawner = null;
    }
}

[HarmonyPatch(typeof(FlingObjectsFromGlobalPoolVel), "OnEnter")]
internal class Patch_FlingObjectsFromGlobalPoolVel {
    private static bool Prefix(FlingObjectsFromGlobalPoolVel __instance) {
        if (__instance == null || __instance.Fsm == null || __instance.Fsm.GameObject == null) return true;

        if (Patch_FsmEnterState.IsRemoteExecuting) {
            __instance.Finish();
            return false;
        }

        var ea = SpawnerBossResolver.Resolve(__instance.Fsm.GameObject);
        if (ea == null) return true; // Non-boss/hero object — allow freely

        if (ea.controllerId != ushort.MaxValue && !ea.isController) {
            __instance.Finish();
            return false;
        }

        Patch_BossSpawner_Helper.ActiveBossSpawner = ea;
        return true;
    }

    private static void Postfix() {
        Patch_BossSpawner_Helper.ActiveBossSpawner = null;
    }
}

[HarmonyPatch(typeof(FlingObjectsFromGlobalPoolTime), "OnUpdate")]
internal class Patch_FlingObjectsFromGlobalPoolTime {
    private static bool Prefix(FlingObjectsFromGlobalPoolTime __instance) {
        if (__instance == null || __instance.Fsm == null || __instance.Fsm.GameObject == null) return true;

        if (Patch_FsmEnterState.IsRemoteExecuting) {
            __instance.Finish();
            return false;
        }

        var ea = SpawnerBossResolver.Resolve(__instance.Fsm.GameObject);
        if (ea == null) return true; // Non-boss/hero object — allow freely

        if (ea.controllerId != ushort.MaxValue && !ea.isController) {
            __instance.Finish();
            return false;
        }

        Patch_BossSpawner_Helper.ActiveBossSpawner = ea;
        return true;
    }

    private static void Postfix() {
        Patch_BossSpawner_Helper.ActiveBossSpawner = null;
    }
}

[HarmonyPatch(typeof(SpawnObjectFromGlobalPoolOverTime), "OnEnter")]
internal class Patch_SpawnObjectFromGlobalPoolOverTime {
    private static bool Prefix(SpawnObjectFromGlobalPoolOverTime __instance) {
        if (__instance == null || __instance.Fsm == null || __instance.Fsm.GameObject == null) return true;

        if (Patch_FsmEnterState.IsRemoteExecuting) {
            __instance.Finish();
            return false;
        }

        var ea = SpawnerBossResolver.Resolve(__instance.Fsm.GameObject);
        if (ea == null) return true; // Non-boss/hero object — allow freely

        if (ea.controllerId != ushort.MaxValue && !ea.isController) {
            __instance.Finish();
            return false;
        }

        Patch_BossSpawner_Helper.ActiveBossSpawner = ea;
        return true;
    }

    private static void Postfix() {
        Patch_BossSpawner_Helper.ActiveBossSpawner = null;
    }
}

[HarmonyPatch(typeof(ObjectPoolExtensions))]
[HarmonyPatch("Spawn", new Type[] { typeof(GameObject), typeof(Vector3), typeof(Quaternion) })]
internal class Patch_ObjectPoolExtensions_Spawn1 {
    private static bool Prefix(GameObject prefab) {
        if (Patch_BossSpawner_Helper.IsNonControllerSpawn(prefab)) {
            return false;
        }
        return true;
    }

    private static void Postfix(GameObject __result) {
        Patch_BossSpawner_Helper.OnSpawned(__result);
    }
}

[HarmonyPatch(typeof(ObjectPoolExtensions))]
[HarmonyPatch("Spawn", new Type[] { typeof(GameObject), typeof(Vector3) })]
internal class Patch_ObjectPoolExtensions_Spawn2 {
    private static bool Prefix(GameObject prefab) {
        if (Patch_BossSpawner_Helper.IsNonControllerSpawn(prefab)) {
            return false;
        }
        return true;
    }

    private static void Postfix(GameObject __result) {
        Patch_BossSpawner_Helper.OnSpawned(__result);
    }
}

[HarmonyPatch(typeof(ObjectPoolExtensions))]
[HarmonyPatch("Spawn", new Type[] { typeof(GameObject) })]
internal class Patch_ObjectPoolExtensions_Spawn3 {
    private static bool Prefix(GameObject prefab) {
        if (Patch_BossSpawner_Helper.IsNonControllerSpawn(prefab)) {
            return false;
        }
        return true;
    }

    private static void Postfix(GameObject __result) {
        Patch_BossSpawner_Helper.OnSpawned(__result);
    }
}

[HarmonyPatch(typeof(ObjectPoolExtensions))]
[HarmonyPatch("Spawn", new Type[] { typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion) })]
internal class Patch_ObjectPoolExtensions_Spawn4 {
    private static bool Prefix(GameObject prefab) {
        if (Patch_BossSpawner_Helper.IsNonControllerSpawn(prefab)) {
            return false;
        }
        return true;
    }

    private static void Postfix(GameObject __result) {
        Patch_BossSpawner_Helper.OnSpawned(__result);
    }
}

[HarmonyPatch(typeof(ObjectPoolExtensions))]
[HarmonyPatch("Spawn", new Type[] { typeof(GameObject), typeof(Transform) })]
internal class Patch_ObjectPoolExtensions_Spawn5 {
    private static bool Prefix(GameObject prefab) {
        if (Patch_BossSpawner_Helper.IsNonControllerSpawn(prefab)) {
            return false;
        }
        return true;
    }

    private static void Postfix(GameObject __result) {
        Patch_BossSpawner_Helper.OnSpawned(__result);
    }
}

[HarmonyPatch(typeof(Fsm), "EnterState")]
internal class Patch_FsmEnterState {
    public static bool IsRemoteExecuting = false;

    private static bool Prefix() {
        return true;
    }

    private static void Postfix(Fsm __instance, FsmState state) {
        if (IsRemoteExecuting) return;
        if (__instance == null || state == null) return;
        if (__instance.GameObject == null || __instance.Owner == null) return;

        var ea = SpawnerBossResolver.Resolve(__instance.GameObject);
        if (ea == null || !ea.isController) return;
        if (ea.isBoss && (ea.spawnDelayTimer > 0f || ea.controllerId == ushort.MaxValue)) return;

        // Sync FSM state transitions for bosses, summons, hazards, stalactites, and projectiles
        string fsmKey = ea.GetRelativePath(__instance.Owner.transform, ea.transform) + ":" + __instance.Name;
        string stateName = state.Name;
        var pos = __instance.GameObject.transform.position;
        var scaleX = __instance.GameObject.transform.localScale.x;

        var packet = new EnemyFsmStatePacket {
            EnemyName = ea.enemyName,
            FsmName = fsmKey,
            StateName = stateName,
            Position = new SSMP.Math.Vector2(pos.x, pos.y),
            ScaleX = scaleX
        };
        ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyFsmState, packet);
    }
}
