using System;
using HarmonyLib;
using UnityEngine;
using GlobalEnums;
using EnemySyncing.Components;
using EnemySyncing.Networking;

namespace EnemySyncing.Patches;

[HarmonyPatch(typeof(HealthManager), "Awake")]
internal class Patch_HealthManager_Awake {
    private static void Postfix(HealthManager __instance) {
        if (__instance == null || __instance.gameObject == null || !__instance.gameObject.scene.IsValid()) return;
        if (__instance.gameObject.transform.position.x < -80f) return;

        if (__instance.gameObject.GetComponent<EnemyHitHandler>() == null) {
            __instance.gameObject.AddComponent<EnemyHitHandler>();
            var ea = __instance.gameObject.AddComponent<EnemyAvatar>();
            ea.enemyName = __instance.gameObject.name;

            bool isHazardOrSummon = ea.IsHazardOrSummonOrProjectile();
            if (!ea.isBoss && !isHazardOrSummon && ClientAddon.DeadEnemies.Contains(ea.enemyName)) {
                Debug.Log($"[EnemySync] Enemy '{ea.enemyName}' was previously killed in this scene. Hiding on Awake.");
                __instance.hp = 0;
                __instance.gameObject.SetActive(false);
            }
        }
    }
}

[HarmonyPatch(typeof(HealthManager), "TakeDamage")]
public class HealthPatches {
    public static bool IsApplyingRemoteDamage = false;

    private static bool Prefix(HealthManager __instance, HitInstance hitInstance) {
        if (__instance == null || __instance.gameObject == null) return true;

        if (PatchUtil.IsPlayerObject(hitInstance.Source) && hitInstance.Source != (HeroController.instance != null ? HeroController.instance.gameObject : null)) {
            // Ignore hits sourced directly from remote players to prevent duplicate hits
            return false;
        }

        if (__instance.gameObject.TryGetComponent<EnemyHitHandler>(out var hitHandler)) {
            if (!hitHandler.DoNotSend) {
                int playerCount = 1;
                if (ClientAddon.Instance != null) {
                    foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
                        playerCount++;
                    }
                }
                int scaledDamage = Mathf.FloorToInt((float)hitInstance.DamageDealt / playerCount);
                hitInstance.DamageDealt = Mathf.Max(1, scaledDamage);
            }

            hitHandler.ProcessHit(hitInstance);
        }

        if (__instance.gameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            if (ea.isBoss && ea.controllerId == ushort.MaxValue && !IsApplyingRemoteDamage) {
                ea.TriggerBossClaim();
            }
            if (!ea.isBoss && !ea.IsHazardOrSummonOrProjectile() && !IsApplyingRemoteDamage) {
                ushort localId = ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue;
                if (localId != ushort.MaxValue) {
                    if (ea.TargetPlayerId == ushort.MaxValue) {
                        Debug.Log($"[EnemySync] Local player hit unclaimed enemy '{ea.enemyName}'. Claiming PERMANENT combat target & controller for local player {localId}.");
                        ea.SetTargetAndController(localId, localId);
                    }
                }
            }

            if (!ea.isController) {
                // Prevent puppet enemies from dying to local hits on puppet screens
                // UNLESS the controller is dead, cocooned, or invalid!
                if (__instance.hp - hitInstance.DamageDealt <= 0) {
                    if (ea.IsControllerDeadOrInvalid()) {
                        ushort localId = ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue;
                        if (localId != ushort.MaxValue) {
                            Debug.Log($"[EnemySync] Puppet enemy '{ea.enemyName}' controller is dead/invalid. Local player {localId} taking authority for kill.");
                            ea.SetTargetAndController(localId, localId);
                        }
                    } else {
                        hitInstance.DamageDealt = Mathf.Max(0, __instance.hp - 1);
                    }
                }
            }
        }

        return true;
    }
}

[HarmonyPatch(typeof(HealthManager))]
[HarmonyPatch("Die")]
[HarmonyPatch(new Type[] {
    typeof(float?),
    typeof(AttackTypes),
    typeof(NailElements),
    typeof(GameObject),
    typeof(bool),
    typeof(float),
    typeof(bool),
    typeof(bool)
})]
public class Patch_HealthManager_Die {
    private static void Prefix(HealthManager __instance) {
        if (__instance == null || __instance.gameObject == null) return;

        if (__instance.gameObject.TryGetComponent<EnemyAvatar>(out var ea) && ea.isController) {
            var packet = new EnemyDiePacket {
                EnemyName = !string.IsNullOrEmpty(ea.enemyName) ? ea.enemyName : __instance.gameObject.name
            };
            ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyDie, packet);
        }
    }
}

[HarmonyPatch(typeof(PlayerData), "TakeHealth")]
internal class Patch_PlayerData_TakeHealth {
    private static bool Prefix(PlayerData __instance, int amount) {
        if (ClientAddon.Instance == null || ClientAddon.Instance.Api == null || !ClientAddon.Instance.Api.NetClient.IsConnected) return true;
        if (ClientAddon.IsSuiciding) return true;

        int playerCount = 1;
        foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
            playerCount++;
        }
        if (playerCount <= 1) return true;

        if (__instance.health - amount <= 0) {
            if (!ClientAddon.IsLocalPlayerCocooned) {
                ClientAddon.EnterCocoonState();
            }
            __instance.health = 1;
            return false;
        }
        return true;
    }
}

[HarmonyPatch(typeof(HeroController), "TakeDamage")]
internal class Patch_HeroController_TakeDamage {
    private static bool Prefix(HeroController __instance, GameObject go, CollisionSide damageSide, int damageAmount, HazardType hazardType) {
        if (ClientAddon.Instance == null || ClientAddon.Instance.Api == null || !ClientAddon.Instance.Api.NetClient.IsConnected) return true;

        if (ClientAddon.IsLocalPlayerCocooned) {
            if (ClientAddon.IsSuiciding) return true;

            bool isSceneHazard = hazardType != HazardType.NON_HAZARD || 
                                (go != null && (go.name.ToLower().Contains("hazard") || go.name.ToLower().Contains("spike") || go.name.ToLower().Contains("acid") || go.name.ToLower().Contains("pit") || go.name.ToLower().Contains("lava")));

            if (isSceneHazard) {
                return true;
            }

            return false;
        }

        if (__instance.playerData.health - damageAmount <= 0 && !ClientAddon.IsSuiciding) {
            int playerCount = 1;
            foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
                playerCount++;
            }
            if (playerCount > 1) {
                if (!ClientAddon.IsLocalPlayerCocooned) {
                    ClientAddon.EnterCocoonState();
                }
                return false;
            }
        }
        return true;
    }
}
