using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using EnemySyncing.Components;
using EnemySyncing.Boss;

namespace EnemySyncing.Patches;

internal static class PatchUtil {
    public static bool IsRemotePlayerObject(GameObject go) {
        if (go == null) return false;
        if (HeroController.instance != null) {
            var heroGo = HeroController.instance.gameObject;
            if (go == heroGo || go.transform.IsChildOf(heroGo.transform)) return false;
        }

        if (ClientAddon.Instance != null) {
            foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
                if (p.Id != ClientAddon.Instance.LocalPlayerId) {
                    GameObject? pObj = p.PlayerObject;
                    if (pObj == null) {
                        try {
                            var prop = p.GetType().GetProperty("PlayerContainer");
                            if (prop != null) pObj = prop.GetValue(p) as GameObject;
                        } catch { }
                    }
                    if (pObj != null && (go == pObj || go.transform.IsChildOf(pObj.transform))) {
                        return true;
                    }
                }
            }
        }

        string name = go.name.ToLower();
        if (name.Contains("player prefab") || name.Contains("player container") || name.Contains("player_clone") || name.Contains("remoteplayer")) {
            return true;
        }
        return false;
    }

    public static bool IsPlayerObject(GameObject go) {
        if (go == null) return false;
        if (HeroController.instance != null && go == HeroController.instance.gameObject) return true;
        return IsRemotePlayerObject(go);
    }

    public static void RedirectFsmGameObject(FsmGameObject fsmVar, EnemyAvatar ea) {
        if (fsmVar == null || ea == null) return;

        if (ea.TargetPlayer != null) {
            fsmVar.Value = ea.TargetPlayer;
            return;
        }

        if (ea.TargetPlayerId != ushort.MaxValue && ClientAddon.Instance != null && ea.TargetPlayerId != ClientAddon.Instance.LocalPlayerId) {
            var remotePlayer = ClientAddon.Instance.GetPlayer(ea.TargetPlayerId);
            if (remotePlayer != null) {
                GameObject? pObj = remotePlayer.PlayerObject;
                if (pObj == null) {
                    try {
                        var prop = remotePlayer.GetType().GetProperty("PlayerContainer");
                        if (prop != null) pObj = prop.GetValue(remotePlayer) as GameObject;
                    } catch { }
                }
                if (pObj != null) {
                    ea.TargetPlayer = pObj;
                    fsmVar.Value = pObj;
                    return;
                }
            }
        }

        if (!ea.isBoss && !ea.IsHazardOrSummonOrProjectile()) {
            if (ea.TargetPlayerId != ushort.MaxValue && !ea.isController) {
                return;
            }

            ushort localId = ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue;
            if (localId != ushort.MaxValue && !Patch_FsmEnterState.IsRemoteExecuting && ea.TargetPlayerId == ushort.MaxValue) {
                if (HeroController.instance != null && !ea.IsPlayerDeadOrCocooned(HeroController.instance.gameObject)) {
                    float dist = Vector2.Distance(ea.transform.position, HeroController.instance.transform.position);
                    if (dist <= 20.0f) {
                        Debug.Log($"[EnemySync] Enemy '{ea.enemyName}' natively aggroed local player {localId} via FSM action ({dist:F1}u away). Setting combat target & control!");
                        ea.SetTargetAndController(localId, localId);
                        if (ea.TargetPlayer != null) {
                            fsmVar.Value = ea.TargetPlayer;
                        }
                    }
                }
            }
        }
    }
}

public static class TargetPatches {
    public static void RedirectAllFsmTargetVariables(GameObject go, GameObject target) {
        if (go == null || target == null) return;
        foreach (var fsm in go.GetComponents<PlayMakerFSM>()) {
            if (fsm == null || fsm.Fsm == null) continue;
            foreach (var v in fsm.FsmVariables.GameObjectVariables) {
                if (v == null) continue;
                string n = v.Name.ToLower();
                bool isExplicitPlayerVar = n.Contains("hero") || n.Contains("player") || n == "targetplayer" || n == "herotarget" || n == "playertarget";
                bool isCurrentPlayerObj = v.Value != null && PatchUtil.IsPlayerObject(v.Value);

                if (isExplicitPlayerVar || isCurrentPlayerObj) {
                    v.Value = target;
                }
            }
        }
    }
}

[HarmonyPatch(typeof(ChaseObject), "DoBuzz")]
internal class Patch_ChaseObject {
    private static void Prefix(ChaseObject __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            PatchUtil.RedirectFsmGameObject(__instance.target, ea);
        }
    }
}

[HarmonyPatch(typeof(ChaseObjectGround), "DoChase")]
internal class Patch_ChaseObjectGround {
    private static void Prefix(ChaseObjectGround __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            PatchUtil.RedirectFsmGameObject(__instance.target, ea);
        }
    }
}

[HarmonyPatch(typeof(ChaseObjectV2), "DoChase")]
internal class Patch_ChaseObjectV2 {
    private static void Prefix(ChaseObjectV2 __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            PatchUtil.RedirectFsmGameObject(__instance.target, ea);
        }
    }
}

[HarmonyPatch(typeof(ChaseObjectV3), "DoChase")]
internal class Patch_ChaseObjectV3 {
    private static void Prefix(ChaseObjectV3 __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            PatchUtil.RedirectFsmGameObject(__instance.target, ea);
        }
    }
}

[HarmonyPatch(typeof(ChaseObjectVertical), "DoChase")]
internal class Patch_ChaseObjectVertical {
    private static void Prefix(ChaseObjectVertical __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            PatchUtil.RedirectFsmGameObject(__instance.target, ea);
        }
    }
}

[HarmonyPatch(typeof(FaceObject), "DoFace")]
internal class Patch_FaceObject {
    private static void Prefix(FaceObject __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            PatchUtil.RedirectFsmGameObject(__instance.objectB, ea);
        }
    }
}

[HarmonyPatch(typeof(FaceObjectV2), "DoFace")]
internal class Patch_FaceObjectV2 {
    private static void Prefix(FaceObjectV2 __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            PatchUtil.RedirectFsmGameObject(__instance.objectB, ea);
        }
    }
}

[HarmonyPatch(typeof(FaceObjectV3), "DoFace")]
internal class Patch_FaceObjectV3 {
    private static void Prefix(FaceObjectV3 __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            PatchUtil.RedirectFsmGameObject(__instance.ObjectB, ea);
        }
    }
}

[HarmonyPatch(typeof(FaceObjectV4), "DoFace")]
internal class Patch_FaceObjectV4 {
    private static void Prefix(FaceObjectV4 __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            PatchUtil.RedirectFsmGameObject(__instance.ObjectB, ea);
        }
    }
}

[HarmonyPatch(typeof(CheckTargetDirection), "DoCheckDirection")]
internal class Patch_CheckTargetDirection {
    private static void Prefix(CheckTargetDirection __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            PatchUtil.RedirectFsmGameObject(__instance.target, ea);
        }
    }
}

[HarmonyPatch(typeof(GetDistance), "DoGetDistance")]
internal class Patch_GetDistance {
    private static bool Prefix(GetDistance __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            if (ea.TargetPlayer != null) {
                if (__instance.gameObject != null && __instance.gameObject.OwnerOption == OwnerDefaultOption.SpecifyGameObject && __instance.gameObject.GameObject.Value != null && PatchUtil.IsPlayerObject(__instance.gameObject.GameObject.Value)) {
                    Vector3 targetPos = ea.TargetPlayer.transform.position;
                    Vector3 selfPos = __instance.Fsm.GameObject.transform.position;
                    float dist = Vector3.Distance(selfPos, targetPos);
                    if (__instance.storeResult != null) {
                        __instance.storeResult.Value = dist;
                    }
                    return false;
                }
            }
        }
        return true;
    }
}

[HarmonyPatch(typeof(GetXDistance), "DoGetDistance")]
internal class Patch_GetXDistance {
    private static bool Prefix(GetXDistance __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            if (ea.TargetPlayer != null) {
                if (__instance.gameObject != null && __instance.gameObject.OwnerOption == OwnerDefaultOption.SpecifyGameObject && __instance.gameObject.GameObject.Value != null && PatchUtil.IsPlayerObject(__instance.gameObject.GameObject.Value)) {
                    float targetX = ea.TargetPlayer.transform.position.x;
                    float selfX = __instance.Fsm.GameObject.transform.position.x;
                    float dist = Mathf.Abs(targetX - selfX);
                    if (__instance.storeResult != null) {
                        __instance.storeResult.Value = dist;
                    }
                    return false;
                }
            }
        }
        return true;
    }
}

[HarmonyPatch(typeof(GetYDistance), "DoGetDistance")]
internal class Patch_GetYDistance {
    private static bool Prefix(GetYDistance __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            if (ea.TargetPlayer != null) {
                if (__instance.gameObject != null && __instance.gameObject.OwnerOption == OwnerDefaultOption.SpecifyGameObject && __instance.gameObject.GameObject.Value != null && PatchUtil.IsPlayerObject(__instance.gameObject.GameObject.Value)) {
                    float targetY = ea.TargetPlayer.transform.position.y;
                    float selfY = __instance.Fsm.GameObject.transform.position.y;
                    float dist = Mathf.Abs(targetY - selfY);
                    if (__instance.storeResult != null) {
                        __instance.storeResult.Value = dist;
                    }
                    return false;
                }
            }
        }
        return true;
    }
}

[HarmonyPatch(typeof(GetPosition), "DoGetPosition")]
internal class Patch_GetPosition {
    private static bool Prefix(GetPosition __instance) {
        if (__instance.Fsm.GameObject != null && __instance.Fsm.GameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            if (ea.TargetPlayer != null) {
                if (__instance.gameObject != null && __instance.gameObject.OwnerOption == OwnerDefaultOption.SpecifyGameObject && __instance.gameObject.GameObject.Value != null && PatchUtil.IsPlayerObject(__instance.gameObject.GameObject.Value)) {
                    Vector3 vector = (__instance.space == Space.World) ? ea.TargetPlayer.transform.position : ea.TargetPlayer.transform.localPosition;
                    if (__instance.vector != null) __instance.vector.Value = vector;
                    if (__instance.x != null) __instance.x.Value = vector.x;
                    if (__instance.y != null) __instance.y.Value = vector.y;
                    if (__instance.z != null) __instance.z.Value = vector.z;
                    return false;
                }
            }
        }
        return true;
    }
}

