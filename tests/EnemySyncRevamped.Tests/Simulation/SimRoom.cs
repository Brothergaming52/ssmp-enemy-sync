using System;
using System.Collections.Generic;
using System.Linq;
using EnemySyncRevamped.Core;
using EnemySyncRevamped.Core.Client;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>A room as designed: its enemies and, optionally, an arena with waves.</summary>
public sealed class RoomTemplate {
    public string Name = "";
    public List<EnemySpec> Enemies = new();

    /// <summary>Arena waves (enemy keys). Wave enemies start inactive.</summary>
    public List<List<string>> Waves = new();

    /// <summary>The arena starts when the hero walks past this X.</summary>
    public float ArenaTriggerX = float.MaxValue;

    public bool IsWaveEnemy(string key) => Waves.Any(w => w.Contains(key));
}

/// <summary>One client's loaded copy of a room.</summary>
public sealed class SimRoom {
    public readonly SimClient Client;
    public readonly RoomTemplate Template;
    public readonly Dictionary<string, SimEnemy> Enemies = new();
    public readonly List<SimEnemy> Minions = new();
    public readonly SimArena? Arena;
    private readonly IdAllocator _ids = new();
    private int _localSpawnCount;

    public string Name => Template.Name;

    /// <summary>"Scene load": every placed enemy is registered with the sync, like EnemyRegistry does.</summary>
    public SimRoom(SimClient client, RoomTemplate template) {
        Client = client;
        Template = template;
        foreach (var spec in template.Enemies) {
            bool active = !template.IsWaveEnemy(spec.Key);
            var enemy = new SimEnemy(client, this, spec, active: false);
            string key = Name + ":" + spec.Key;
            enemy.Core = client.Sync.CreateEnemy(_ids.Allocate(key), key, enemy, null, spec.Hp >= 200);
            enemy.Fsm.Slot = new FsmSlot(enemy.Fsm, 1);
            enemy.Core.SetFsms(new[] { enemy.Fsm.Slot });
            Enemies[spec.Key] = enemy;
            if (active) enemy.SetActive(true);
        }
        if (template.Waves.Count > 0) Arena = new SimArena(this);
    }

    public IEnumerable<SimEnemy> All => Enemies.Values.Concat(Minions);

    public void Update(float dt) {
        Arena?.Update(dt);
        foreach (var enemy in All.ToList()) enemy.Update(dt);
        foreach (var rock in Rocks.ToList()) rock.Update(dt);
        Rocks.RemoveAll(r => r.Landed);
    }

    public void LateUpdate() {
        foreach (var enemy in All.ToList()) enemy.LateUpdate();
    }

    public void OnEnemyEnabled(SimEnemy enemy) {
    }

    /// <summary>
    /// A boss summons a minion. Like the mod's RuntimeSpawns: the new enemy is attributed to the
    /// FSM that was running (the boss) and handed to the SpawnTracker for an ID.
    /// </summary>
    public void SpawnMinion(SimEnemy summoner) {
        _localSpawnCount++;
        var spec = new EnemySpec { Key = $"minion#{_localSpawnCount}", Kind = EnemyKind.Minion, X = summoner.X + 2, Hp = 16 };
        var minion = new SimEnemy(Client, this, spec, active: false) { IsRuntime = true };
        Minions.Add(minion);
        minion.ActivateUnregistered();
        var spawner = summoner.Core?.Root;
        Client.Sync.Spawns.OnSpawned(spawner?.Id ?? 0, spawner, "Minion", new SpawnedMinion(this, minion));
    }

    /// <summary>Falling rocks: plain hazards, not enemies. Each game makes its own.</summary>
    public readonly List<SimRock> Rocks = new();

    /// <summary>
    /// A ceiling slam (an FSM state's actions). Like the game's random spawn actions, positions
    /// and the number of minions are rolled by this client's own game.
    /// </summary>
    public void SlamDrops(SimEnemy boss) {
        // The game's shared generator (UnityEngine.Random), like PlayMaker's random actions.
        var random = Client.GameRandomSource;
        if (boss.Hp > boss.Spec.Hp * boss.Spec.MinionsBelow) {
            var places = new List<float>();
            for (int i = 0; i < 3; i++) {
                float x = 15f + (float)random.NextDouble() * 30f;
                places.Add(x);
                Rocks.Add(new SimRock(this, x));
            }
            Client.Record("rocks:" + string.Join(",", places.Select(x => x.ToString("F2"))));
            return;
        }
        int count = random.Next(1, 4);
        Client.Record("minion-roll:" + count);
        for (int i = 0; i < count; i++) SpawnDropMinion(boss, 15f + (float)random.NextDouble() * 30f);
    }

    /// <summary>
    /// Takes the next unused minion of the boss's pre-made set and drops it (the game's
    /// "get next pre-spawned object"). With the whole set in use, nothing spawns.
    /// </summary>
    private void SpawnDropMinion(SimEnemy boss, float x) {
        var minion = Minions.FirstOrDefault(m => m.Pooled && !m.Active);
        if (minion == null) {
            if (Minions.Count(m => m.Pooled) >= boss.Spec.PoolSize) {
                Client.Record("spawn-failed");
                return;
            }
            _localSpawnCount++;
            var spec = new EnemySpec { Key = $"mossgrub#{_localSpawnCount}", Kind = EnemyKind.Minion, X = x, Hp = 16, DropsIn = true };
            minion = new SimEnemy(Client, this, spec, active: false) { IsRuntime = true, Pooled = true };
            Minions.Add(minion);
        } else if (minion.Core != null) {
            var core = minion.Core;
            if (core.IsRuntimeSpawn && core.IsRoot && core.WasDeadWhenDisabled) {
                // Like RuntimeSpawns: a pooled enemy that died is a new enemy when reused.
                Client.Sync.Unregister(core);
                minion.Core = null;
            } else {
                // Still registered and not dead: the game simply enables it again under its old ID.
                minion.Reuse(x, 0);
                minion.SetActive(true);
                return;
            }
        }
        minion.Reuse(x, 0);
        minion.ActivateUnregistered();
        Client.Record("minion-dropped");
        var spawner = boss.Core?.Root;
        Client.Sync.Spawns.OnSpawned(spawner?.Id ?? 0, spawner, "Mossgrub", new SpawnedMinion(this, minion));
    }

    /// <summary>
    /// Like the mod's Unity side: makes an enemy of a kind the owner spawned and this game did
    /// not, from an unused pre-made one if there is one, else a new one.
    /// </summary>
    public ISpawnedEnemy? CreateForNetwork(uint prefabHash, float x, float y) {
        bool drops = prefabHash == Fnv1a.Hash("Mossgrub");
        if (!drops && prefabHash != Fnv1a.Hash("Minion")) return null;

        var minion = drops ? Minions.FirstOrDefault(m => m.Pooled && !m.Active && (m.Core == null || m.Core.WasDeadWhenDisabled)) : null;
        if (minion?.Core != null) {
            Client.Sync.Unregister(minion.Core);
            minion.Core = null;
        }
        if (minion == null) {
            _localSpawnCount++;
            var spec = new EnemySpec {
                Key = (drops ? "mossgrub#" : "minion#") + _localSpawnCount, Kind = EnemyKind.Minion, X = x, Hp = 16, DropsIn = drops
            };
            minion = new SimEnemy(Client, this, spec, active: false) { IsRuntime = true };
            Minions.Add(minion);
        }
        minion.Reuse(x, y);
        minion.ActivateUnregistered();
        Client.Record("minion-created");
        return new SpawnedMinion(this, minion);
    }

    public void Destroy() {
        foreach (var enemy in All) {
            if (enemy.Core != null) Client.Sync.Unregister(enemy.Core);
        }
    }

    private sealed class SpawnedMinion : ISpawnedEnemy {
        private readonly SimRoom _room;
        private readonly SimEnemy _minion;

        public SpawnedMinion(SimRoom room, SimEnemy minion) {
            _room = room;
            _minion = minion;
        }

        public bool IsValid => _minion.Active && !_minion.Dead && _minion.Core == null && _room.Client.Room == _room;

        public EnemyCore? Register(uint id, string key) {
            if (!IsValid) return null;
            _minion.Core = _room.Client.Sync.CreateEnemy(id, key, _minion, null, false);
            _minion.Fsm.Slot = new FsmSlot(_minion.Fsm, 1);
            _minion.Core.SetFsms(new[] { _minion.Fsm.Slot });
            return _minion.Core;
        }

        public void Discard() {
            if (_minion.Core != null) {
                _room.Client.Sync.Unregister(_minion.Core);
                _minion.Core = null;
            }
            _room.Client.Record("minion-discarded");
            _minion.SetActive(false);
        }
    }
}

/// <summary>A rock falling from the ceiling; hurts this client's hero if it lands on them. Always visible.</summary>
public sealed class SimRock {
    private readonly SimRoom _room;
    public readonly float X;
    public float Y = 8f;
    private float _vy;
    public bool Landed;

    public SimRock(SimRoom room, float x) {
        _room = room;
        X = x;
    }

    public void Update(float dt) {
        _vy -= 30f * dt;
        Y += _vy * dt;
        if (Y > 0f) return;
        Landed = true;
        var hero = _room.Client.Hero;
        if (!hero.Dead && Math.Abs(hero.X - X) < 1f) {
            _room.Client.Record("rock-hit");
            hero.TakeDamage(1);
        }
    }
}

/// <summary>A fake BattleScene: waves start when the previous wave's enemies are all dead.</summary>
public sealed class SimArena {
    private readonly SimRoom _room;
    private int _wave = -1;
    private int _remaining;
    private double _nextWaveAt = -1;

    public bool Started { get; private set; }
    public bool Completed { get; private set; }
    public int Wave => _wave;

    public SimArena(SimRoom room) {
        _room = room;
    }

    public void Update(float dt) {
        if (Completed) return;
        var now = _room.Client.Now;
        if (!Started && _room.Client.Hero.X >= _room.Template.ArenaTriggerX && !_room.Client.Hero.Dead) {
            Started = true;
            _room.Client.Record("arena-started");
            _nextWaveAt = now + 0.5;
        }
        if (Started && _nextWaveAt > 0 && now >= _nextWaveAt) {
            _nextWaveAt = -1;
            StartWave(_wave + 1);
        }
    }

    private void StartWave(int index) {
        if (index >= _room.Template.Waves.Count) {
            Completed = true;
            _room.Client.Record("arena-complete");
            return;
        }
        _wave = index;
        var keys = _room.Template.Waves[index];
        _remaining = keys.Count;
        _room.Client.Record("wave:" + index);
        foreach (var key in keys) {
            var enemy = _room.Enemies[key];
            if (enemy.Dead) _remaining--;
            else enemy.SetActive(true);
        }
        if (_remaining <= 0) _nextWaveAt = _room.Client.Now + 1.0;
    }

    public void OnEnemyDied(SimEnemy enemy) {
        if (_wave < 0 || !_room.Template.Waves[_wave].Contains(enemy.Spec.Key)) return;
        _remaining--;
        if (_remaining <= 0) _nextWaveAt = _room.Client.Now + 1.0;
    }
}
