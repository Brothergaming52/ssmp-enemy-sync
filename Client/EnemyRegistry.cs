using System;
using System.Collections.Generic;
using EnemySyncRevamped.Core;
using EnemySyncRevamped.Core.Client;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EnemySyncRevamped.Client;

/// <summary>
/// Gives every enemy placed in a scene the same ID on every client, at the moment the scene loads
/// (before the game moves anything around). Enemies created during play are registered by
/// <see cref="RuntimeSpawns"/> through <see cref="RegisterHierarchy"/>.
/// </summary>
internal static class EnemyRegistry {
    private static readonly Dictionary<HealthManager, SyncedEnemy> ByHealthManager = new();
    private static readonly Dictionary<PlayMakerFSM, (EnemyCore Root, FsmSlot Slot)> ByFsm = new();

    public static void Init() {
        SceneManager.sceneLoaded += OnSceneLoaded;
        SceneManager.sceneUnloaded += OnSceneUnloaded;
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
        try {
            RegisterScene(scene);
        } catch (Exception e) {
            Log.ErrorOnce("register-" + scene.name, e);
        }
    }

    /// <summary>
    /// Unity destroys a scene's objects before this event. Only destroyed entries are removed
    /// (not "everything with that scene name"), because the same room can be loaded again before
    /// the old copy finishes unloading, e.g. when respawning in the room you died in.
    /// </summary>
    private static void OnSceneUnloaded(Scene scene) {
        List<HealthManager>? dead = null;
        foreach (var pair in ByHealthManager) {
            if (pair.Key == null || pair.Value == null) (dead ??= new List<HealthManager>()).Add(pair.Key!);
        }
        if (dead != null) {
            foreach (var hm in dead) {
                if (ByHealthManager.TryGetValue(hm, out var enemy) && enemy?.Core is { } core) EnemySync.Client.Unregister(core);
                ByHealthManager.Remove(hm);
            }
        }
        List<PlayMakerFSM>? deadFsms = null;
        foreach (var pair in ByFsm) {
            if (pair.Key == null) (deadFsms ??= new List<PlayMakerFSM>()).Add(pair.Key!);
        }
        if (deadFsms != null) foreach (var fsm in deadFsms) ByFsm.Remove(fsm);
    }

    public static void RegisterScene(Scene scene) {
        if (!scene.IsValid() || !scene.isLoaded) return;

        var allocator = new IdAllocator();
        var sceneRoots = scene.GetRootGameObjects();
        var newRoots = new List<SyncedEnemy>();

        foreach (var root in sceneRoots) {
            if (root == null) continue;
            // Pre-order: parents come before their children, so groups form correctly.
            foreach (var hm in root.GetComponentsInChildren<HealthManager>(true)) {
                if (hm == null || ByHealthManager.ContainsKey(hm)) continue;
                string key = BuildKey(scene.name, hm.transform, sceneRoots, null);
                var enemy = AddEnemy(hm, allocator.Allocate(key), key, scene.name, FindGroupRoot(hm));
                if (enemy.IsRoot) newRoots.Add(enemy);
            }
        }

        foreach (var root in newRoots) RegisterFsms(root);

        if (newRoots.Count > 0) {
            Log.Verbose($"Registered enemies in scene '{scene.name}'");
            EnemySync.Client.ReplayEarlyPackets();
        }
    }

    /// <summary>Registers an enemy created during play (and enemies nested in it) under a given ID.</summary>
    public static EnemyCore? RegisterHierarchy(HealthManager rootHm, uint id, string key) {
        if (rootHm == null || ByHealthManager.ContainsKey(rootHm)) return null;
        var root = AddEnemy(rootHm, id, key, rootHm.gameObject.scene.name, null);

        var allocator = new IdAllocator();
        foreach (var hm in rootHm.GetComponentsInChildren<HealthManager>(true)) {
            if (hm == null || hm == rootHm || ByHealthManager.ContainsKey(hm)) continue;
            // From the ID, not the key: every client gives the spawn the same ID, but the key text
            // can differ (a copy made from an announcement only knows the prefab by its hash).
            string childKey = id.ToString("x8") + "/" + BuildKey(string.Empty, hm.transform, null, rootHm.transform);
            AddEnemy(hm, allocator.Allocate(childKey), childKey, root.SceneName, FindGroupRoot(hm) ?? root);
        }
        RegisterFsms(root);
        return root.Core;
    }

    private static SyncedEnemy AddEnemy(HealthManager hm, uint id, string key, string sceneName, SyncedEnemy? groupRoot) {
        var enemy = hm.gameObject.GetComponent<SyncedEnemy>();
        if (enemy == null || enemy.Hm != hm) enemy = hm.gameObject.AddComponent<SyncedEnemy>();
        enemy.Init(id, key, sceneName, hm, groupRoot);
        ByHealthManager[hm] = enemy;
        return enemy;
    }

    private static SyncedEnemy? FindGroupRoot(HealthManager hm) {
        var parent = hm.transform.parent;
        var parentHm = parent != null ? parent.GetComponentInParent<HealthManager>(true) : null;
        if (parentHm != null && ByHealthManager.TryGetValue(parentHm, out var parentEnemy) && parentEnemy != null) {
            return parentEnemy.Core.Root.Tag as SyncedEnemy;
        }
        return null;
    }

    private static void RegisterFsms(SyncedEnemy root) {
        var allocator = new IdAllocator();
        var slots = new List<FsmSlot>();
        var components = new List<PlayMakerFSM>();
        foreach (var fsm in root.GetComponentsInChildren<PlayMakerFSM>(true)) {
            if (fsm == null) continue;
            string key = BuildKey(string.Empty, fsm.transform, null, root.transform) + ":" + fsm.FsmName;
            var slot = new FsmSlot(new PlayMakerFsmHandle(fsm), allocator.Allocate(key));
            slots.Add(slot);
            components.Add(fsm);
            ByFsm[fsm] = (root.Core, slot);
        }
        root.Core.SetFsms(slots.ToArray());
        root.FsmComponents = components.ToArray();
    }

    /// <summary>
    /// Hierarchy path with an index for same-named siblings, from the scene root
    /// (or from <paramref name="stopAt"/>, exclusive of it).
    /// </summary>
    public static string BuildKey(string prefix, Transform target, GameObject[]? sceneRoots, Transform? stopAt) {
        var segments = new List<string>();
        for (var t = target; t != null && t != stopAt; t = t.parent) {
            segments.Add(EntityKeys.Segment(t.name, SameNameIndex(t, sceneRoots)));
        }
        segments.Reverse();
        return EntityKeys.Key(prefix, segments);
    }

    private static int SameNameIndex(Transform t, GameObject[]? sceneRoots) {
        int index = 0;
        string name = t.name;
        var parent = t.parent;
        if (parent == null) {
            if (sceneRoots == null) return 0;
            foreach (var root in sceneRoots) {
                if (root == null) continue;
                if (root.transform == t) break;
                if (root.name == name) index++;
            }
            return index;
        }
        int sibling = t.GetSiblingIndex();
        for (int i = 0; i < sibling; i++) {
            if (parent.GetChild(i).name == name) index++;
        }
        return index;
    }

    public static SyncedEnemy? Get(HealthManager? hm) {
        if (hm == null) return null;
        return ByHealthManager.TryGetValue(hm, out var enemy) && enemy != null && enemy.Core != null ? enemy : null;
    }

    public static bool IsRegistered(HealthManager hm) => Get(hm) != null;

    public static bool TryGetFsm(PlayMakerFSM? fsm, out EnemyCore root, out FsmSlot slot) {
        root = null!;
        slot = null!;
        if (fsm == null || !ByFsm.TryGetValue(fsm, out var link)) return false;
        root = link.Root;
        slot = link.Slot;
        return true;
    }

    /// <summary>Removes an enemy (destroyed, or a pooled enemy about to be reused as a new spawn).</summary>
    public static void Unregister(SyncedEnemy enemy) {
        if (enemy.Hm != null && ByHealthManager.TryGetValue(enemy.Hm, out var current) && current == enemy) {
            ByHealthManager.Remove(enemy.Hm);
        }
        var core = enemy.Core;
        if (core == null) return;
        if (core.IsRoot) {
            foreach (var fsm in enemy.FsmComponents) {
                if (fsm != null && ByFsm.TryGetValue(fsm, out var link) && ReferenceEquals(link.Root, core)) ByFsm.Remove(fsm);
            }
        }
        EnemySync.Client.Unregister(core);
    }

    /// <summary>
    /// Room changed: enemies spawned during play belonged to the old room. Pooled ones survive the
    /// room change, so they are unregistered now and get a fresh ID if the pool reuses them.
    /// </summary>
    public static void UnregisterAllRuntime() {
        var roots = new List<EnemyCore>(EnemySync.Client.Roots);
        foreach (var root in roots) {
            if (!root.IsRuntimeSpawn || !(root.Tag is SyncedEnemy enemy) || enemy == null) continue;
            UnregisterRuntimeGroup(enemy);
        }
    }

    /// <summary>Unregisters a runtime-spawned group so its pooled object can be registered again later.</summary>
    public static void UnregisterRuntimeGroup(SyncedEnemy root) {
        if (root.Core == null || !root.Core.IsRoot) return;
        foreach (var member in root.Core.Members.ToArray()) {
            if (member.Tag is SyncedEnemy part && part != root) {
                Unregister(part);
                part.Core = null!;
            }
        }
        Unregister(root);
        root.Core = null!;
    }
}
