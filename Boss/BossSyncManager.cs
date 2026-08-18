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

    public static string NormalizePath(string path) {
        if (string.IsNullOrEmpty(path)) return "";
        string p = path.Trim();
        if (p.StartsWith("scene:")) p = p.Substring(6);
        string[] parts = p.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        var filteredParts = new System.Collections.Generic.List<string>();
        foreach (var part in parts) {
            string lower = part.ToLower();
            if (lower.Contains("scenemanager") || lower == "_scenemanager" || lower == "scene manager") continue;
            filteredParts.Add(part);
        }
        return string.Join("/", filteredParts);
    }
}

internal static class SpawnerBossResolver {
    public static bool IsGarbageFsm(GameObject go) {
        if (go == null) return true;

        Transform t = go.transform;
        while (t != null) {
            string name = t.name;
            string lower = name.ToLower();
            if (lower.Contains("camera") || lower.Contains("hud") || lower.Contains("title") || lower.Contains("ui") || lower.Contains("menu") || lower.Contains("canvas") || lower.Contains("screen") || lower.Contains("fader") || lower.Contains("fade") || lower.Contains("overlay") || lower.Contains("transition")) return true;
            if (lower.Contains("audio") || lower.Contains("music") || lower.Contains("sound") || lower.Contains("voice") || lower.Contains("jingle")) return true;
            if (lower.Contains("globalpool") || lower.Contains("impact") || lower.Contains("effect") || lower.Contains("particle") || lower.Contains("roar wave emitter")) return true;
            if (lower.Contains("hero") || lower.Contains("player") || lower.Contains("knight")) return true;
            if (lower.Contains("restbench") || lower.Contains("bench") || lower.Contains("door") || lower.Contains("transition") || lower.Contains("save")) return true;
            if (lower.Contains("re-encounter") || lower.Contains("scenemanager") || lower.Contains("scene manager")) return true;
            t = t.parent;
        }

        return false;
    }

    public static EnemyAvatar? Resolve(GameObject? fsmOwner) {
        if (fsmOwner == null) return null;

        // Direct hierarchy check — works for FSMs on boss children or any object with its own EnemyAvatar
        var ea = fsmOwner.GetComponentInParent<EnemyAvatar>();
        if (ea != null) return ea;

        // Skip if this FSM belongs to the hero or a remote player
        if (fsmOwner.GetComponentInParent<HeroController>() != null) return null;
        if (PatchUtil.IsPlayerObject(fsmOwner)) return null;

        // Filter out system FSMs (UI, faders, cameras, audio, particles)
        if (IsGarbageFsm(fsmOwner)) return null;

        // Active Boss override check: map to activeBoss ONLY if fsmOwner is actually in boss hierarchy
        var activeBoss = BossSyncManager.GetActiveBoss();
        if (activeBoss != null && activeBoss.gameObject != null) {
            if (fsmOwner.transform.IsChildOf(activeBoss.gameObject.transform)) {
                return activeBoss;
            }
        }

        return null;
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

        // Only block spawns when actively inside a boss spawner action
        EnemyAvatar? bossContext = ActiveBossSpawner;
        if (bossContext == null) return false;
        if (!IsPuppetBossActiveAndClaimed(bossContext)) return false;

        // During remote FSM execution (puppet replaying controller states), block pool spawns from boss
        if (Patch_FsmEnterState.IsRemoteExecuting) return true;

        // Puppet boss is active and claimed — block boss gameplay spawns (minions, hazards)
        // Allow pure visual/audio effects, silk chunks, and hit particles through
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
                                   prefabNameLower.Contains("silk") ||
                                   prefabNameLower.Contains("chunk") ||
                                   prefabNameLower.Contains("soul") ||
                                   prefabNameLower.Contains("mp") ||
                                   prefabNameLower.Contains("orb") ||
                                   prefabNameLower.Contains("hit") ||
                                   prefabNameLower.Contains("blood") ||
                                   prefabNameLower.Contains("damage") ||
                                   prefabNameLower.Contains("shatter");

        if (isPureVisualEffect) return false;
        return true;
    }

    public static void OnSpawned(GameObject spawned) {
        if (spawned == null) return;

        // 0. Never re-intercept objects that are already synced, registered, or have an avatar
        if (spawned.name.Contains("_fs_") || spawned.GetComponent<EnemyAvatar>() != null) {
            return;
        }

        string nameLower = spawned.name.ToLower();

        // 1. Exclude non-visual triggers, alert ranges, detector colliders, and state helpers
        if (nameLower.Contains("alert") || nameLower.Contains("range") || nameLower.Contains("trigger") ||
            nameLower.Contains("detector") || nameLower.Contains("bounds") || nameLower.Contains("helper") ||
            nameLower.Contains("check") || nameLower.Contains("state") || nameLower.Contains("controller")) {
            return;
        }

        // 2. Exclude debris, break effects, currency, particles, and pure visual effects
        if (nameLower.Contains("break") || nameLower.Contains("debris") || nameLower.Contains("currency") ||
            nameLower.Contains("dust") || nameLower.Contains("particle") || nameLower.Contains("spatter") ||
            nameLower.Contains("impact") || nameLower.Contains("smoke") || nameLower.Contains("puff") ||
            nameLower.Contains("spark") || nameLower.Contains("shatter")) {
            return;
        }

        // 3. Skip background or ambient decorative objects (dragonfly, ambient flies, decor, particles)
        if (EnemyAvatar.IsBackgroundOrAmbientObject(spawned)) return;

        // 4. If not a damage hazard or telegraph indicator, skip unless inside an active boss spawner context
        if (!EnemyAvatar.IsHazardOrDamageOrTelegraph(spawned) && ActiveBossSpawner == null) {
            return;
        }

        EnemyAvatar? spawnerAvatar = ActiveBossSpawner;
        if (spawnerAvatar == null) {
            spawnerAvatar = BossSyncManager.GetActiveBoss();
        }

        if (spawnerAvatar != null && spawnerAvatar.isController) {
            UnityEngine.Debug.Log($"[EnemySync] Intercepted spawned hazard/projectile object '{spawned.name}' under spawner '{spawnerAvatar.enemyName}'. Broadcasting SpawnProjectilePacket.");
            spawnerAvatar.OnProjectileSpawned(spawned);
        } else if (ActiveBossSpawner != null && ClientAddon.Instance != null && ClientAddon.Instance.IsSceneOwner) {
            ushort localId = ClientAddon.Instance.LocalPlayerId;
            if (localId != ushort.MaxValue) {
                var ea = spawned.AddComponent<EnemyAvatar>();
                ea.enemyName = spawned.name;
                ea.isController = true;
                ea.controllerId = localId;
                ea.TargetPlayerId = localId;
                ea.OnProjectileSpawned(spawned);
            }
        }
    }
}


