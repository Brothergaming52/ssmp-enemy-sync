using System;
using System.Collections.Generic;
using System.Linq;
using EnemySyncRevamped.Core.Client;
using EnemySyncRevamped.Protocol;
using SSMP.Networking.Packet;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>
/// One simulated player's game: the real <see cref="EnemySyncClient"/> and <see cref="CocoonCore"/>,
/// wired to a fake hero and fake rooms exactly like the mod wires them to the real game.
/// </summary>
public sealed class SimClient : IClientHost, ICocoonHost {
    private readonly SimWorld _world;

    public ushort Id { get; }
    public string Name { get; }
    public EnemySyncClient Sync { get; }
    public CocoonCore Cocoon { get; }
    public SimHero Hero { get; }
    public HeroBrain Brain { get; }
    public CocoonStatusTracker Statuses { get; } = new();
    public SimRoom? Room { get; private set; }
    public bool Connected { get; private set; }
    public bool Paused;
    public bool GiveUpHeld;

    /// <summary>Things that happened in this player's game (deaths, rewards, arena results...).</summary>
    public readonly List<string> Events = new();

    /// <summary>This player's save data (boss defeated flags etc.).</summary>
    public readonly HashSet<string> SaveFlags = new();

    public readonly List<string> Logs = new();

    /// <summary>Where this player respawns after dying.</summary>
    public RoomTemplate? BenchRoom;

    /// <summary>This game's own random numbers (spawn positions and counts differ between games).</summary>
    public readonly Random Random;

    /// <summary>The game's shared random generator (UnityEngine.Random), seeded by the mod around synced states.</summary>
    public readonly SimGameRandom GameRandomSource;

    public IGameRandom GameRandom => GameRandomSource;

    public SimClient(SimWorld world, ushort id, string name) {
        _world = world;
        Id = id;
        Name = name;
        Random = new Random(world.Random.Next());
        GameRandomSource = new SimGameRandom((uint)world.Random.Next());
        Sync = new EnemySyncClient(this, world.Random.Next());
        Hero = new SimHero(this);
        Cocoon = new CocoonCore(this, Hero);
        Brain = new HeroBrain(this);
    }

    public void Record(string evt) => Events.Add(evt);

    public int Count(string evt) => Events.Count(e => e == evt);

    #region Connection and rooms

    public void Connect(bool isHost) {
        Connected = true;
        Sync.OnConnected(isHost);
    }

    public void OnDisconnected() {
        Connected = false;
        Sync.OnDisconnected();
        Cocoon.ForceReset("disconnected", regainControl: true);
        Statuses.ClearStates();
        Statuses.ForgetSequences();
    }

    /// <summary>Same order as the game: the new scene loads (enemies registered), becomes active, the old one unloads.</summary>
    public void EnterRoom(RoomTemplate template, float x) {
        var old = Room;
        Room = new SimRoom(this, template);
        Sync.ReplayEarlyPackets();

        Statuses.ClearStates();
        Cocoon.ForceReset("room changed", regainControl: false);
        Hero.Teleport(x, 0);
        Sync.OnRoomChanged(template.Name);

        old?.Destroy();
    }

    public void Receive(PacketId id, IPacketData packet) {
        switch (id) {
            case PacketId.Welcome: Sync.OnWelcome((WelcomePacket)packet, Room?.Name ?? string.Empty); break;
            case PacketId.EntityOwner: Sync.OnOwner((EntityOwnerPacket)packet); break;
            case PacketId.EntityState: Sync.OnState((EntityStatePacket)packet); break;
            case PacketId.FsmState: Sync.OnFsmState((FsmStatePacket)packet); break;
            case PacketId.Damage: Sync.OnDamage((DamagePacket)packet); break;
            case PacketId.EntityDeath: Sync.OnDeath((EntityDeathPacket)packet); break;
            case PacketId.EntityHp: Sync.OnHp((EntityHpPacket)packet); break;
            case PacketId.SpawnNotice: Sync.OnSpawnNotice((SpawnNoticePacket)packet); break;
            case PacketId.CocoonState: Statuses.Apply((CocoonStatePacket)packet, Sync.LocalId); break;
            case PacketId.CocoonHit: Cocoon.OnStrike((CocoonHitPacket)packet); break;
            default: throw new InvalidOperationException($"Client does not expect {id}");
        }
    }

    #endregion

    #region Frame

    public void Update(float dt) {
        Hero.Update(dt);
        Brain.Update(dt);
        Room?.Update(dt);
        Sync.Update();
        Cocoon.Update(dt);
    }

    public void LateUpdate() {
        Room?.LateUpdate();
        Cocoon.LateUpdate();
    }

    #endregion

    #region Helpers for scenarios

    public SimEnemy Enemy(string key) => Room!.Enemies[key];

    public IEnumerable<SimClient> TeammatesInRoom =>
        _world.Clients.Where(c => c != this && c.Connected && c.Room != null && Room != null && c.Room.Name == Room.Name);

    #endregion

    #region IClientHost

    public double Now => _world.Now;
    public bool IsConnected => Connected;
    public int RemotePlayersInRoom => TeammatesInRoom.Count();
    public bool HeroCanFight => !Hero.Dead && !Cocoon.IsDown && !Paused;

    public bool TryGetHeroPosition(out float x, out float y) {
        x = Hero.X;
        y = Hero.Y;
        return true;
    }

    public bool TryGetPlayerPosition(ushort player, out float x, out float y) {
        var mate = TeammatesInRoom.FirstOrDefault(c => c.Id == player);
        x = mate?.Hero.X ?? 0;
        y = mate?.Hero.Y ?? 0;
        return mate != null;
    }

    public CocoonStatus GetPlayerStatus(ushort player) {
        if (player == Sync.LocalId) return Cocoon.IsDown ? CocoonStatus.Cocooned : Hero.Dead ? CocoonStatus.Dead : CocoonStatus.Standing;
        return Statuses.GetStatus(player);
    }

    public void Send<T>(PacketId id, T packet) where T : IPacketData, new() {
        if (Connected) _world.Net.Send(Id, SimNetwork.Server, id, packet, _world.Now);
    }

    public ISpawnedEnemy? CreateSpawn(uint prefabHash, float x, float y) => Room?.CreateForNetwork(prefabHash, x, y);

    public void OnOwnerFrame(EnemyCore root) {
    }

    public void OnStopOwning(EnemyCore root) {
    }

    public void Log(string message) => Logs.Add($"{_world.Now:F2} {message}");

    public void Verbose(string message) => Logs.Add($"{_world.Now:F2} {message}");

    #endregion

    #region ICocoonHost

    public bool Active => Sync.Active;
    public SyncSettings Settings => Sync.Settings;

    public int OtherStandingPlayers => TeammatesInRoom.Count(c => Statuses.GetStatus(c.Id) == CocoonStatus.Standing);

    public float GiveUpHoldSeconds => 1.5f;
    public bool GiveUpPressed => GiveUpHeld;

    public void SendStatus(CocoonStatus status, ushort hp, ushort maxHp, uint seq) {
        Send(PacketId.CocoonState, new CocoonStatePacket { Status = status, Hp = hp, MaxHp = maxHp, Seq = seq });
    }

    public void ReleaseAllOwnedEnemies() => Sync.ReleaseAllOwned();

    #endregion

    /// <summary>The hero died: like the game, respawn at the bench a moment later.</summary>
    internal void OnHeroDied() {
        Record("hero-died");
        _world.Schedule(2.0, () => {
            Hero.Respawn();
            if (BenchRoom != null) EnterRoom(BenchRoom, 0);
        });
    }

    public override string ToString() => Name;
}

/// <summary>Scripted player behaviour: walk to a target enemy and attack it, or revive a teammate.</summary>
public sealed class HeroBrain {
    private readonly SimClient _client;
    private float _attackCooldown;

    /// <summary>Enemy to fight (key in the room), or null.</summary>
    public string? Target;

    /// <summary>Teammate whose cocoon to strike, or null.</summary>
    public SimClient? Revive;

    /// <summary>Walk here when there is nothing to fight.</summary>
    public float? MoveTo;

    /// <summary>Fight the nearest visible enemy in this player's own game.</summary>
    public bool AutoTarget;

    public int Damage = 8;
    public float Speed = 7f;

    public HeroBrain(SimClient client) {
        _client = client;
    }

    public void Update(float dt) {
        var hero = _client.Hero;
        _attackCooldown -= dt;
        if (hero.Dead || !hero.AcceptingInput || _client.Room == null) return;

        if (Revive != null) {
            if (!_client.Statuses.TryGetCocoon(Revive.Id, out _, out _)) {
                Revive = null;
            } else {
                if (WalkTowards(Revive.Hero.X, 1.2f, dt) && _attackCooldown <= 0) {
                    _attackCooldown = 0.4f;
                    _client.Send(PacketId.CocoonHit, new CocoonHitPacket { TargetPlayerId = Revive.Id, Damage = (ushort)Damage });
                }
                return;
            }
        }

        if (AutoTarget) {
            var nearest = _client.Room.All
                .Where(e => e.Active && !e.Dead && e.Visible && e.State != "Sleep")
                .OrderBy(e => Math.Abs(e.X - hero.X))
                .FirstOrDefault();
            if (nearest != null) {
                if (WalkTowards(nearest.X, 1.5f, dt) && _attackCooldown <= 0) {
                    _attackCooldown = 0.4f;
                    nearest.GameTakeDamage(Damage, 1f, heroHit: true);
                }
                return;
            }
        }

        if (Target != null && _client.Room.Enemies.TryGetValue(Target, out var enemy) && enemy.Active && !enemy.Dead && enemy.Visible) {
            if (WalkTowards(enemy.X, 1.5f, dt) && _attackCooldown <= 0) {
                _attackCooldown = 0.4f;
                enemy.GameTakeDamage(Damage, 1f, heroHit: true);
            }
            return;
        }

        if (MoveTo.HasValue) WalkTowards(MoveTo.Value, 0.2f, dt);
    }

    /// <summary>Returns true once within reach.</summary>
    private bool WalkTowards(float x, float reach, float dt) {
        var hero = _client.Hero;
        float dx = x - hero.X;
        if (Math.Abs(dx) <= reach) return true;
        hero.Teleport(hero.X + Math.Sign(dx) * Math.Min(Math.Abs(dx), Speed * dt), hero.Y);
        return Math.Abs(x - hero.X) <= reach;
    }
}
