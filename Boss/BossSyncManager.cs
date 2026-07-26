using System;
using System.Collections.Generic;
using UnityEngine;
using EnemySyncing.Components;
using EnemySyncing.Patches;

namespace EnemySyncing.Boss;

public static class BossSyncManager {
    public static EnemyAvatar? GetActiveBoss() {
        foreach (var ea in EnemyAvatar.ActiveAvatars.Values) {
            if (ea != null && ea.isBoss && ea.gameObject != null && ea.gameObject.activeInHierarchy) {
                return ea;
            }
        }
        return null;
    }

    public static bool HasBossInScene() {
        return GetActiveBoss() != null;
    }

    private static readonly Dictionary<string, GameObject> ScenePathCache = new Dictionary<string, GameObject>();
    private static readonly HashSet<string> FailedScenePathSearches = new HashSet<string>();

    public static void ClearScenePathCache() {
        ScenePathCache.Clear();
        FailedScenePathSearches.Clear();
    }

    public static GameObject? FindGameObjectByScenePath(string path) {
        if (string.IsNullOrEmpty(path)) return null;
        if (FailedScenePathSearches.Contains(path)) return null;

        if (ScenePathCache.TryGetValue(path, out var cached) && cached != null) {
            return cached;
        }

        var go = GameObject.Find(path);
        if (go != null) {
            ScenePathCache[path] = go;
            return go;
        }

        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (scene.IsValid()) {
            string[] parts = path.Split('/');
            if (parts.Length > 0) {
                foreach (var root in scene.GetRootGameObjects()) {
                    if (root != null && root.name == parts[0]) {
                        if (parts.Length == 1) {
                            ScenePathCache[path] = root;
                            return root;
                        }
                        string subPath = string.Join("/", parts, 1, parts.Length - 1);
                        var child = root.transform.Find(subPath);
                        if (child != null) {
                            ScenePathCache[path] = child.gameObject;
                            return child.gameObject;
                        }
                    }
                }
            }
        }

        FailedScenePathSearches.Add(path);
        return null;
    }

    public static string GetFullScenePath(Transform t) {
        string path = t.name;
        Transform current = t.parent;
        while (current != null) {
            path = current.name + "/" + path;
            current = current.parent;
        }
        return path;
    }
}

internal static class SpawnerBossResolver {
    public static bool IsGarbageFsm(GameObject go) {
        if (go == null) return true;

        Transform t = go.transform;
        while (t != null) {
            string name = t.name;
            if (name.Contains("Camera") || name.Contains("Hud") || name.Contains("Title") || name.Contains("UI") || name.Contains("Menu")) return true;
            if (name.Contains("Audio") || name.Contains("Music") || name.Contains("Sound") || name.Contains("Dripper") || name.Contains("Voice") || name.Contains("Jingle")) return true;
            if (name.Contains("GlobalPool") || name.Contains("Clone") || name.Contains("Impact") || name.Contains("Effect") || name.Contains("Particle") || name.Contains("Roar Wave Emitter")) return true;
            if (name.Contains("Hero") || name.Contains("Player") || name.Contains("Knight")) return true;
            if (name.Contains("RestBench") || name.Contains("Bench") || name.Contains("Door") || name.Contains("Transition") || name.Contains("Save")) return true;
            if (name.Contains("Re-Encounter") || name.Contains("Scene Manager")) return true;
            t = t.parent;
        }

        return false;
    }

    public static EnemyAvatar? Resolve(GameObject? fsmOwner) {
        if (fsmOwner == null) return null;

        // 1. Direct hierarchy check — works for FSMs on boss children or any object with its own EnemyAvatar
        var ea = fsmOwner.GetComponentInParent<EnemyAvatar>();
        if (ea != null) return ea;

        // 2. Skip if this FSM belongs to the hero or a remote player
        if (fsmOwner.GetComponentInParent<HeroController>() != null) return null;
        if (PatchUtil.IsPlayerObject(fsmOwner)) return null;

        // 3. Filter out system FSMs
        if (IsGarbageFsm(fsmOwner)) return null;

        // 4. Fallback — active boss / hazard spawner during an active boss fight
        return ClientAddon.Instance?.GetActiveBoss();
    }
}

internal static class Patch_BossSpawner_Helper {
    public static EnemyAvatar? ActiveBossSpawner = null;

    public static bool IsPuppetBossActiveAndClaimed(EnemyAvatar? ea) {
        if (ea == null) return false;
        if (!ea.isBoss) return false;
        if (ea.spawnDelayTimer > 0f) return false;
        if (ea.controllerId == ushort.MaxValue) return false;
        if (ea.isController) return false;
        return true;
    }

    public static bool IsNonControllerSpawn(GameObject? prefab) {
        if (prefab == null) return false;

        // During remote FSM execution (puppet replaying controller states), always block pool spawns
        if (Patch_FsmEnterState.IsRemoteExecuting) return true;

        // Check if we're in an active puppet boss context
        EnemyAvatar? bossContext = ActiveBossSpawner;
        if (bossContext == null) {
            bossContext = BossSyncManager.GetActiveBoss();
        }
        if (bossContext == null) return false;
        if (!IsPuppetBossActiveAndClaimed(bossContext)) return false;

        // Puppet boss is active and claimed — block all spawns that could be 
        // enemies, hazards, or anything with gameplay impact.
        // Only allow pure visual/audio effects through.
        string prefabNameLower = prefab.name.ToLower();
        bool isPureVisualEffect = prefabNameLower.Contains("particle") || 
                                   prefabNameLower.Contains("effect") ||
                                   prefabNameLower.Contains("impact") || 
                                   prefabNameLower.Contains("flash") ||
                                   prefabNameLower.Contains("dust") || 
                                   prefabNameLower.Contains("smoke") ||
                                   prefabNameLower.Contains("puff") || 
                                   prefabNameLower.Contains("spark") ||
                                   prefabNameLower.Contains("spatter") || 
                                   prefabNameLower.Contains("slash") ||
                                   prefabNameLower.Contains("shatter");

        // Pure visual effects are safe to spawn natively on puppet
        if (isPureVisualEffect) return false;

        // Everything else gets blocked — the controller will send 
        // SpawnProjectilePackets for anything gameplay-relevant
        return true;
    }

    public static void OnSpawned(GameObject spawned) {
        if (spawned == null) return;
        if (ActiveBossSpawner != null && ActiveBossSpawner.isController) {
            UnityEngine.Debug.Log($"[EnemySync] Intercepted ObjectPool spawned object '{spawned.name}' under boss spawner '{ActiveBossSpawner.enemyName}'. Sending SpawnProjectilePacket.");
            ActiveBossSpawner.OnProjectileSpawned(spawned);
        }
    }
}
