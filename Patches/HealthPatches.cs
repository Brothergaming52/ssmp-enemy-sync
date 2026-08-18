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
            
            string pathName = __instance.gameObject.name.Contains("_fs_") || __instance.gameObject.name.StartsWith("scene:")
                ? __instance.gameObject.name
                : Boss.BossSyncManager.GetFullScenePath(__instance.transform);
            ea.enemyName = pathName;

            bool isHazardOrSummon = ea.IsHazardOrSummonOrProjectile();
            bool isBattleEnemy = false;
            Transform? currentTr = __instance.transform;
            while (currentTr != null) {
                string tName = currentTr.name.ToLower();
                if (tName.Contains("battle") || tName.Contains("wave") || tName.Contains("colosseum") || tName.Contains("arena") || currentTr.GetComponent("BattleScene") != null) {
                    isBattleEnemy = true;
                    break;
                }
                currentTr = currentTr.parent;
            }

            if (!ea.isBoss && !isHazardOrSummon && !isBattleEnemy && !ea.enemyName.Contains("_fs_") && !ea.enemyName.StartsWith("scene:") && ClientAddon.DeadEnemies.Contains(ea.enemyName)) {
                Debug.Log($"[EnemySync] Enemy '{ea.enemyName}' was previously killed in this scene. Hiding on Awake.");
                __instance.hp = 0;
                __instance.gameObject.SetActive(false);
            }
        }
    }
}

[HarmonyPatch(typeof(Recoil))]
[HarmonyPatch("RecoilByDirection")]
internal class Patch_Recoil_RecoilByDirection {
    private static bool Prefix(Recoil __instance) {
        if (__instance == null || __instance.gameObject == null) return true;
        var ea = __instance.GetComponent<EnemyAvatar>() ?? __instance.GetComponentInParent<EnemyAvatar>();
        if (ea != null && ea.controllerId != ushort.MaxValue && !ea.isController) {
            return false; // Block physical knockback recoil on puppet entities
        }
        return true;
    }
}

[HarmonyPatch]
public static class Patch_AddSilk {
    [HarmonyTargetMethods]
    private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods() {
        var methods = new System.Collections.Generic.List<System.Reflection.MethodBase>();
        var type = typeof(HeroController);
        foreach (var m in type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static)) {
            if (m.Name.Equals("AddSilk", StringComparison.OrdinalIgnoreCase) ||
                m.Name.Equals("GainSilk", StringComparison.OrdinalIgnoreCase) ||
                m.Name.Equals("AddMPCharge", StringComparison.OrdinalIgnoreCase) ||
                m.Name.Equals("AddSoul", StringComparison.OrdinalIgnoreCase)) {
                methods.Add(m);
            }
        }
        return methods;
    }

    private static bool Prefix() {
        if (HealthPatches.IsApplyingRemoteDamage) {
            return false; // Prevent controller from receiving silk when receiving remote damage packets!
        }
        return true;
    }
}

[HarmonyPatch]
internal class Patch_TinkEffect_Hit {
    private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods() {
        var list = new System.Collections.Generic.List<System.Reflection.MethodBase>();
        try {
            var t = Type.GetType("TinkEffect, Assembly-CSharp");
            if (t != null) {
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)) {
                    if (m.Name == "Hit") list.Add(m);
                }
            }
        } catch { }
        return list;
    }

    private static Exception? Finalizer(Exception? __exception) {
        return null; // Suppress TinkEffect NullReferenceException cleanly
    }
}

[HarmonyPatch]
internal class Patch_NailSlashTerrainThunk_HandleCollision {
    private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods() {
        var list = new System.Collections.Generic.List<System.Reflection.MethodBase>();
        try {
            var t = Type.GetType("NailSlashTerrainThunk, Assembly-CSharp");
            if (t != null) {
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)) {
                    if (m.Name == "HandleCollision") list.Add(m);
                }
            }
        } catch { }
        return list;
    }

    private static Exception? Finalizer(Exception? __exception) {
        return null; // Suppress NailSlashTerrainThunk NullReferenceException cleanly
    }
}

[HarmonyPatch]
internal class Patch_AudioPlayerOneShot {
    private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods() {
        var list = new System.Collections.Generic.List<System.Reflection.MethodBase>();
        try {
            var t = Type.GetType("HutongGames.PlayMaker.Actions.AudioPlayerOneShot, PlayMaker") ??
                    Type.GetType("HutongGames.PlayMaker.Actions.AudioPlayerOneShot, Assembly-CSharp");
            if (t != null) {
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)) {
                    if (m.Name == "DoPlayRandomClip" || m.Name == "OnEnter") list.Add(m);
                }
            }
        } catch { }
        return list;
    }

    private static Exception? Finalizer(Exception? __exception) {
        return null; // Suppress NRE when playing audio on puppet FSM state changes
    }
}

[HarmonyPatch]
internal class Patch_AudioPlayerOneShotSingle {
    private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods() {
        var list = new System.Collections.Generic.List<System.Reflection.MethodBase>();
        try {
            var t = Type.GetType("HutongGames.PlayMaker.Actions.AudioPlayerOneShotSingle, PlayMaker") ??
                    Type.GetType("HutongGames.PlayMaker.Actions.AudioPlayerOneShotSingle, Assembly-CSharp");
            if (t != null) {
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)) {
                    if (m.Name == "DoPlayRandomClip" || m.Name == "OnEnter") list.Add(m);
                }
            }
        } catch { }
        return list;
    }

    private static Exception? Finalizer(Exception? __exception) {
        return null; // Suppress NRE when playing audio on puppet FSM state changes
    }
}

[HarmonyPatch]
internal class Patch_BloodSpawner {
    private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods() {
        var list = new System.Collections.Generic.List<System.Reflection.MethodBase>();
        try {
            var t = Type.GetType("BloodSpawner, Assembly-CSharp");
            if (t != null) {
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance)) {
                    if (m.Name == "SpawnBlood") list.Add(m);
                }
            }
        } catch { }
        return list;
    }

    private static Exception? Finalizer(Exception? __exception) {
        return null; // Suppress BloodSpawner NRE cleanly
    }
}

[HarmonyPatch(typeof(HealthManager), "TakeDamage")]
public class HealthPatches {
    public static bool IsApplyingRemoteDamage = false;

    /// <summary>
    /// Determines whether a hit source belongs to the local player's knight.
    /// Returns false for remote player objects, enemy self-references, and null sources.
    /// </summary>
    public static bool IsLocalHitSource(GameObject? source) {
        if (source == null) return true; // Null source = assume local (spells, environmental, etc.)

        // Check if the source IS the local knight or a child of it (nail slashes, spells)
        if (HeroController.instance != null) {
            var heroGo = HeroController.instance.gameObject;
            if (source == heroGo) return true;

            // Walk up the hierarchy to check if it's a child of the knight (e.g. Attacks/Slash)
            Transform current = source.transform;
            while (current != null) {
                if (current.gameObject == heroGo) return true;
                if (current.name == "Knight") return true;
                if (current.CompareTag("Player")) return true;
                current = current.parent;
            }
        }

        // If source is a remote player object, it's NOT local
        if (PatchUtil.IsPlayerObject(source)) return false;

        // If source has an EnemyAvatar, it's an enemy hitting itself or another enemy — treat as local
        // (e.g. explosion damage, self-destruct)
        if (source.GetComponent<EnemyAvatar>() != null) return true;

        // Default: treat unknown sources as local (environmental hazards, spells without explicit source, etc.)
        return true;
    }

    private static bool Prefix(HealthManager __instance, ref HitInstance hitInstance) {
        if (__instance == null || __instance.gameObject == null) return true;

        // --- Guard 1: Block hits from remote player objects entirely ---
        // Remote damage is handled via network packets, not the local collision system.
        if (hitInstance.Source != null && PatchUtil.IsPlayerObject(hitInstance.Source) &&
            hitInstance.Source != (HeroController.instance != null ? HeroController.instance.gameObject : null)) {
            return false;
        }

        // --- Guard 2: If this is a remote damage application (from HandleEnemyTakeDamage) ---
        // The controller already received the correct damage value via packet.
        // Just let TakeDamage proceed without re-broadcasting or re-scaling.
        if (IsApplyingRemoteDamage) {
            return true;
        }

        // --- Guard 3: Validate hit source is local before any processing ---
        if (!IsLocalHitSource(hitInstance.Source)) {
            return false;
        }

        // --- Broadcast damage to controller / other players ---
        if (__instance.gameObject.TryGetComponent<EnemyHitHandler>(out var hitHandler)) {
            if (__instance.gameObject.TryGetComponent<EnemyAvatar>(out var eaCheck) && eaCheck.isController) {
                // Scale damage on controller for player count balance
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
            // Boss claiming: hitting an unclaimed boss natively claims controller authority and starts sync
            if (ea.isBoss && ea.controllerId == ushort.MaxValue) {
                ushort localId = ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue;
                if (localId != ushort.MaxValue) {
                    ea.hasStartedMovingNatively = true;
                    ea.SetTargetAndController(localId, localId);
                    ea.TriggerBossClaim();
                }
            }

            // Normal enemy claiming: first hit on unclaimed enemy claims target & controller
            if (!ea.isBoss && !ea.IsHazardOrSummonOrProjectile()) {
                ushort localId = ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue;
                if (localId != ushort.MaxValue) {
                    if (ea.controllerId == ushort.MaxValue || ea.IsControllerDeadOrInvalid()) {
                        Debug.Log($"[EnemySync] Local player hit unclaimed enemy '{ea.enemyName}'. Claiming combat target & controller for local player {localId}.");
                        ea.SetTargetAndController(localId, localId);
                    } else if (ea.isController) {
                        if (ea.TargetPlayerId != localId) {
                            ea.SetTargetAndController(localId, localId);
                        }
                    }
                }
            }
        }


        // Let Silksong's native TakeDamage execute natively on all local hits (normal enemies, bosses, puppets).
        // This lets Silksong natively spawn silk chunks, play audio/hit visuals, animate the SilkSpool, and award silk.
        return true;
    }

    private static void Postfix(HealthManager __instance) {
        if (__instance == null || __instance.gameObject == null) return;
        if (__instance.gameObject.TryGetComponent<EnemyAvatar>(out var ea)) {
            if (!ea.isController && !ea.IsControllerDeadOrInvalid()) {
                // Prevent puppet entity from dying locally before controller confirms death via EnemyDiePacket
                if (__instance.hp <= 0) {
                    __instance.hp = 1;
                }
            }
        }
    }

    private static Exception? Finalizer(Exception? __exception) {
        return null; // Suppress exceptions during TakeDamage execution on puppet entities
    }

    public static bool IsHeroInvincible(HeroController hc) {
        if (hc == null) return false;
        try {
            if (hc.cState != null) {
                if (hc.cState.invulnerable || hc.cState.hazardDeath || hc.cState.hazardRespawning ||
                    hc.cState.recoiling || hc.cState.transitioning || hc.cState.recoilFrozen || hc.cState.parrying) {
                    return true;
                }
            }
        } catch { }

        try {
            var canTakeDmgMethod = hc.GetType().GetMethod("CanTakeDamage", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (canTakeDmgMethod != null) {
                bool canTake = (bool)canTakeDmgMethod.Invoke(hc, null);
                if (!canTake) return true;
            }
        } catch { }

        try {
            if (hc.playerData != null) {
                var isInv = hc.playerData.GetType().GetField("isInvincible", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) ??
                            hc.playerData.GetType().GetField("invincible", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (isInv != null && isInv.GetValue(hc.playerData) is bool invVal && invVal) {
                    return true;
                }
            }
        } catch { }

        return false;
    }

    public static int GetBlueHealth(PlayerData pd) {
        if (pd == null) return 0;
        try {
            var fi = pd.GetType().GetField("healthBlue", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) ??
                     pd.GetType().GetField("blueHealth", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (fi != null) return (int)fi.GetValue(pd);

            var pi = pd.GetType().GetProperty("healthBlue", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) ??
                     pd.GetType().GetProperty("blueHealth", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (pi != null) return (int)pi.GetValue(pd);

            var getIntMethod = pd.GetType().GetMethod("GetInt", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (getIntMethod != null) {
                try {
                    int val1 = (int)getIntMethod.Invoke(pd, new object[] { "healthBlue" });
                    if (val1 > 0) return val1;
                } catch { }
                try {
                    int val2 = (int)getIntMethod.Invoke(pd, new object[] { "blueHealth" });
                    if (val2 > 0) return val2;
                } catch { }
            }
        } catch { }
        return 0;
    }

    public static void ClearBlueHealth(PlayerData pd) {
        if (pd == null) return;
        try {
            var fi = pd.GetType().GetField("healthBlue", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) ??
                     pd.GetType().GetField("blueHealth", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (fi != null) {
                fi.SetValue(pd, 0);
                return;
            }

            var pi = pd.GetType().GetProperty("healthBlue", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) ??
                     pd.GetType().GetProperty("blueHealth", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (pi != null && pi.CanWrite) {
                pi.SetValue(pd, 0);
                return;
            }

            var setIntMethod = pd.GetType().GetMethod("SetInt", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (setIntMethod != null) {
                try { setIntMethod.Invoke(pd, new object[] { "healthBlue", 0 }); } catch { }
                try { setIntMethod.Invoke(pd, new object[] { "blueHealth", 0 }); } catch { }
            }
        } catch { }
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
    private static bool Prefix(HealthManager __instance, float? attackDirection, AttackTypes attackType) {
        if (__instance == null || __instance.gameObject == null) return true;
        if (ClientAddon.IsApplyingRemoteDeath) return true;

        if (ClientAddon.Instance != null && ClientAddon.Instance.Api != null && ClientAddon.Instance.Api.NetClient.IsConnected) {
            string eName = __instance.gameObject.TryGetComponent<EnemyAvatar>(out var ea) && !string.IsNullOrEmpty(ea.enemyName)
                ? ea.enemyName
                : __instance.gameObject.name;

            if (!ClientAddon.Instance.IsLocalSceneOwner) {
                Debug.Log($"[EnemySync] Non-owner client requesting enemy death verification for '{eName}' from Scene Owner");
                var verifyReq = new VerifyEnemyDieRequestPacket {
                    EnemyName = eName,
                    AttackDirection = attackDirection ?? 0f,
                    AttackType = (int)attackType,
                    RequesterPlayerId = ClientAddon.Instance.LocalPlayerId
                };
                ClientAddon.Instance.SendPacket(EnemySyncPacketId.VerifyEnemyDieRequest, verifyReq);
                return false;
            } else {
                var packet = new EnemyDiePacket {
                    EnemyName = eName,
                    AttackDirection = attackDirection ?? 0f,
                    AttackType = (int)attackType
                };

                var rb = __instance.GetComponent<Rigidbody2D>() ?? __instance.GetComponentInChildren<Rigidbody2D>();
                if (rb != null) {
                    packet.HasCorpseSnapshot = true;
                    packet.CorpsePosition = new SSMP.Math.Vector2(rb.position.x, rb.position.y);
                    packet.CorpseRotation = rb.rotation;
                    packet.CorpseVelocity = new SSMP.Math.Vector2(rb.linearVelocity.x, rb.linearVelocity.y);
                }

                ClientAddon.Instance.SendPacket(EnemySyncPacketId.EnemyDie, packet);
            }
        }
        return true;
    }
}

[HarmonyPatch(typeof(PlayerData), "TakeHealth")]
internal class Patch_PlayerData_TakeHealth {
    private static bool Prefix(PlayerData __instance, int amount) {
        if (ClientAddon.Instance == null || ClientAddon.Instance.Api == null || !ClientAddon.Instance.Api.NetClient.IsConnected) return true;
        if (ClientAddon.IsSuiciding) return true;

        if (HeroController.instance != null && HealthPatches.IsHeroInvincible(HeroController.instance)) {
            return false;
        }

        int playerCount = 1;
        foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
            playerCount++;
        }
        if (playerCount <= 1) return true;

        int blueHp = HealthPatches.GetBlueHealth(__instance);
        int totalHp = __instance.health + blueHp;

        if (totalHp - amount <= 0) {
            __instance.health = 1;
            if (blueHp > 0) {
                HealthPatches.ClearBlueHealth(__instance);
            }
            if (!ClientAddon.IsLocalPlayerCocooned) {
                ClientAddon.EnterCocoonState();
            }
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

        if (HealthPatches.IsHeroInvincible(__instance)) {
            return true;
        }

        int blueHp = HealthPatches.GetBlueHealth(__instance.playerData);
        int totalHp = __instance.playerData.health + blueHp;

        if (totalHp - damageAmount <= 0 && !ClientAddon.IsSuiciding) {
            int playerCount = 1;
            foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
                playerCount++;
            }
            if (playerCount > 1) {
                __instance.playerData.health = 1;
                if (blueHp > 0) {
                    HealthPatches.ClearBlueHealth(__instance.playerData);
                }
                if (!ClientAddon.IsLocalPlayerCocooned) {
                    ClientAddon.EnterCocoonState();
                }
                return false;
            }
        }
        return true;
    }
}
