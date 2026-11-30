using System.Collections.Generic;
using EnemySyncRevamped.Core;
using EnemySyncRevamped.Core.Client;
using HutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EnemySyncRevamped.Client;

/// <summary>
/// Notices enemies the game creates during play and hands them to <see cref="SpawnTracker"/>.
///
/// Which FSM was running when the enemy appeared tells us who spawned it: while an FSM enters or
/// updates a state, it is pushed on a small stack (see the FSM patches). An enemy that becomes
/// active while that is happening was spawned by that FSM.
/// </summary>
internal static class RuntimeSpawns {
    private static readonly List<Fsm> ExecutingFsms = new();

    /// <summary>FSMs whose states are being entered or updated right now, innermost last.</summary>
    public static IReadOnlyList<Fsm> ExecutingStack => ExecutingFsms;
    private static readonly List<(HealthManager Hm, Fsm? Spawner)> Queue = new();
    private static readonly Dictionary<PlayMakerFSM, uint> SceneSpawnerKeys = new();

    public static void PushFsm(Fsm fsm) => ExecutingFsms.Add(fsm);

    public static void PopFsm() {
        if (ExecutingFsms.Count > 0) ExecutingFsms.RemoveAt(ExecutingFsms.Count - 1);
    }

    /// <summary>HealthManager.OnEnable: a new enemy may have been spawned (or a pooled one reused).</summary>
    public static void OnHealthManagerEnabled(HealthManager hm) {
        if (!EnemySync.Active || hm == null) return;
        var existing = EnemyRegistry.Get(hm);
        if (existing != null) {
            // A pooled spawn that died is being reused: it is a new enemy now.
            if (existing.Core.IsRuntimeSpawn && existing.Core.IsRoot && existing.Core.WasDeadWhenDisabled) {
                EnemyRegistry.UnregisterRuntimeGroup(existing);
            } else {
                return;
            }
        }
        var spawner = ExecutingFsms.Count > 0 ? ExecutingFsms[ExecutingFsms.Count - 1] : null;
        Queue.Add((hm, spawner));
    }

    /// <summary>End of frame: decide which enabled enemies really are new spawns.</summary>
    public static void ProcessQueue() {
        if (Queue.Count == 0) return;
        var items = Queue.ToArray();
        Queue.Clear();
        if (!EnemySync.Active) return;

        foreach (var (hm, spawner) in items) {
            // Scene enemies are registered when their scene finishes loading (which can be after
            // OnEnable): wait for that instead of mistaking them for spawns.
            if (hm == null || !hm.gameObject.activeInHierarchy || EnemyRegistry.IsRegistered(hm)) continue;
            if (!hm.gameObject.scene.isLoaded) {
                Queue.Add((hm, spawner));
                continue;
            }

            // Register the outermost new enemy; nested ones join its group.
            var rootHm = hm;
            for (var t = hm.transform.parent; t != null; t = t.parent) {
                var parentHm = t.GetComponent<HealthManager>();
                if (parentHm == null) continue;
                if (EnemyRegistry.IsRegistered(parentHm)) break;
                rootHm = parentHm;
            }
            if (EnemyRegistry.IsRegistered(rootHm)) continue;

            uint spawnerKey = 0;
            EnemyCore? spawnerRoot = null;
            if (spawner != null && spawner.Owner is PlayMakerFSM owner && owner != null) {
                if (EnemyRegistry.TryGetFsm(owner, out var root, out _)) {
                    spawnerRoot = root;
                    spawnerKey = root.Id;
                } else {
                    spawnerKey = SceneSpawnerKey(owner);
                }
            }

            string prefab = SpawnTracker.NormalizePrefabName(rootHm.gameObject.name);
            EnemySync.Client.Spawns.OnSpawned(spawnerKey, spawnerRoot, prefab, new Spawned(rootHm));
        }
    }

    /// <summary>A stable key for a spawner that is a scene object but not an enemy (arena spawners).</summary>
    private static uint SceneSpawnerKey(PlayMakerFSM fsm) {
        if (SceneSpawnerKeys.TryGetValue(fsm, out uint key)) return key;
        var roots = fsm.gameObject.scene.IsValid() ? fsm.gameObject.scene.GetRootGameObjects() : null;
        key = Fnv1a.Hash(EnemyRegistry.BuildKey(fsm.gameObject.scene.name, fsm.transform, roots, null) + ":" + fsm.FsmName);
        if (SceneSpawnerKeys.Count > 2048) SceneSpawnerKeys.Clear();
        SceneSpawnerKeys[fsm] = key;
        return key;
    }

    public static void Reset() {
        Queue.Clear();
        SceneSpawnerKeys.Clear();
    }

    /// <summary>
    /// Makes an enemy the owner spawned and this game did not (see <see cref="SpawnTracker"/>):
    /// an unused pre-made one of the same kind if one is loaded (bosses prepare sets of minions),
    /// else a new copy of the game's prefab. Returns null if neither exists here.
    /// </summary>
    public static ISpawnedEnemy? CreateForNetwork(uint prefabHash, float x, float y) {
        // Best first: an unused pre-made one in this room (used as is), then the prefab, then an
        // inactive copy elsewhere, then any copy (those three are cloned, never taken from a pool).
        HealthManager? unused = null;
        HealthManager? template = null;
        int templateRank = int.MaxValue;
        var room = SceneManager.GetActiveScene();
        foreach (var hm in Resources.FindObjectsOfTypeAll<HealthManager>()) {
            if (hm == null) continue;
            var go = hm.gameObject;
            if (Fnv1a.Hash(SpawnTracker.NormalizePrefabName(go.name)) != prefabHash) continue;

            if (go.scene.IsValid() && go.scene == room && unused == null && !go.activeSelf
                && !EnemyRegistry.IsRegistered(hm) && !hm.GetIsDead()
                && (go.transform.parent == null || go.transform.parent.gameObject.activeInHierarchy)) {
                unused = hm;
                continue;
            }
            int rank = !go.scene.IsValid() ? 0 : !go.activeSelf ? 1 : 2;
            if (rank < templateRank) {
                template = hm;
                templateRank = rank;
            }
        }

        GameObject obj;
        if (unused != null) {
            obj = unused.gameObject;
            obj.transform.position = new Vector3(x, y, obj.transform.position.z);
            obj.SetActive(true);
        } else if (template != null) {
            var source = template.gameObject;
            obj = Object.Instantiate(source, new Vector3(x, y, source.transform.position.z), source.transform.rotation);
            // Belongs to the room: removed with it like the game's own spawns.
            if (room.IsValid() && obj.transform.parent == null && obj.scene != room) SceneManager.MoveGameObjectToScene(obj, room);
            if (!obj.activeSelf) obj.SetActive(true);
        } else {
            Log.Verbose($"No enemy of kind {prefabHash} loaded; cannot create the owner's spawn yet");
            return null;
        }

        var created = obj.GetComponent<HealthManager>();
        return created != null && obj.activeInHierarchy ? new Spawned(created) : null;
    }

    private sealed class Spawned : ISpawnedEnemy {
        private readonly HealthManager _hm;

        public Spawned(HealthManager hm) {
            _hm = hm;
        }

        public bool IsValid => _hm != null && _hm.gameObject.activeInHierarchy && !EnemyRegistry.IsRegistered(_hm);

        public EnemyCore? Register(uint id, string key) {
            return IsValid ? EnemyRegistry.RegisterHierarchy(_hm, id, key) : null;
        }

        public void Discard() {
            if (_hm == null) return;
            var enemy = EnemyRegistry.Get(_hm);
            if (enemy != null && enemy.Core.IsRoot) EnemyRegistry.UnregisterRuntimeGroup(enemy);
            _hm.gameObject.SetActive(false);
        }
    }
}
