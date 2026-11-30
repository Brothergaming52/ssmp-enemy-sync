using System;
using System.Collections.Generic;
using EnemySyncRevamped.Core;
using EnemySyncRevamped.Protocol;
using SSMP.Networking.Packet;

namespace EnemySyncRevamped.Server;

/// <summary>Sends one packet to one player. Implemented with SSMP's collection sender.</summary>
public interface IServerOutbox {
    void Send<T>(PacketId id, T packet, ushort recipient) where T : IPacketData, new();
}

/// <summary>
/// The single source of truth for enemy sync, running inside the server (the host's game
/// when hosting). It decides who simulates ("owns") each enemy group, remembers which
/// enemies died and the latest state of everything, and relays packets only from the
/// current owner. Clients never decide ownership between themselves, so two players can
/// never both control the same enemy, and late or duplicated packets cannot undo a death.
///
/// All public methods are thread-safe (SSMP calls server handlers from its network thread).
/// </summary>
public sealed class EnemySyncServer {
    public const ushort NoOwner = ProtocolInfo.NoPlayer;

    /// <summary>Ownership is taken away if the owner sends nothing about the enemy for this long.</summary>
    public float OwnerSilenceTimeout = 4f;

    /// <summary>
    /// A stimulus claim (the claimer's game tried to wake the enemy) wins if the owner has not
    /// made the enemy do anything since taking it, for at least this long. This hands a sleeping
    /// boss to whoever actually triggers it, without stealing enemies that are mid-fight.
    /// </summary>
    public float DormantStealSeconds = 1.5f;

    public float StealOwnerDistance = 30f;
    public float StealClaimerDistance = 15f;
    public float StealMargin = 8f;

    /// <summary>When picking a new owner, the host is preferred unless another player is this much closer.</summary>
    public float HostPreferenceDistance = 10f;

    /// <summary>A released enemy goes to a standing teammate at most this far from it.</summary>
    public float SuccessorDistance = 30f;

    /// <summary>A player who released an enemy is not handed it back for this long.</summary>
    public float RecentReleaseSeconds = 5f;

    private readonly object _lock = new();
    private readonly IServerOutbox _outbox;
    private readonly Func<double> _clock;
    private readonly Func<ushort, (float X, float Y)?> _positions;
    private readonly Func<SyncSettings> _settings;
    private readonly Action<string>? _log;

    private readonly Dictionary<ushort, PlayerRecord> _players = new();
    private readonly Dictionary<string, SceneRecord> _scenes = new(StringComparer.Ordinal);
    private long _enterCounter;
    private uint _cocoonSeq;

    public EnemySyncServer(
        IServerOutbox outbox,
        Func<double> clock,
        Func<ushort, (float X, float Y)?> positions,
        Func<SyncSettings> settings,
        Action<string>? log = null
    ) {
        _outbox = outbox;
        _clock = clock;
        _positions = positions;
        _settings = settings;
        _log = log;
    }

    #region Records

    private sealed class PlayerRecord {
        public ushort Id;
        public bool Welcomed;
        public bool IsServerHost;
        public string? Scene;
        public long EnterOrder;
        public CocoonStatus Status;
        public uint CocoonSeq;

        /// <summary>Number of the newest status the player sent (their own count).</summary>
        public uint ClientCocoonSeq;
        public CocoonStatePacket? LastCocoon;
    }

    private sealed class SceneRecord {
        public readonly string Name;
        public readonly List<ushort> Members = new();
        public readonly Dictionary<uint, GroupRecord> Groups = new();
        public readonly Dictionary<uint, EntityRecord> Entities = new();

        /// <summary>Enemies spawned during play that are still alive, by spawn ID.</summary>
        public readonly Dictionary<uint, SpawnNoticePacket> Spawns = new();

        /// <summary>Highest spawn number used per (spawner, kind), dead spawns included.</summary>
        public readonly Dictionary<(uint Spawner, uint Prefab), uint> SpawnFloors = new();

        public SceneRecord(string name) {
            Name = name;
        }
    }

    private sealed class GroupRecord {
        public uint Id;
        public ushort Owner = NoOwner;
        public uint Epoch;
        public double LastOwnerPacket;
        public double LastFsmChange;
        public bool OwnerHasActed;
        public bool HasPos;
        public float X;
        public float Y;
        public readonly Dictionary<uint, FsmStatePacket> FsmStates = new();

        /// <summary>Players who gave this enemy up recently, and when (not handed it back for a while).</summary>
        public readonly Dictionary<ushort, double> RecentReleases = new();
    }

    private sealed class EntityRecord {
        public uint Id;
        public uint GroupId;
        public byte Life;
        public int DeadLife = -1;
        public EntityDeathPacket? Death;
        public EntityHpPacket? Hp;
        public EntityStatePacket? State;

        public bool IsDead => DeadLife >= Life;
    }

    #endregion

    #region Connection and rooms

    public void HandleHello(ushort playerId, HelloPacket packet) {
        lock (_lock) {
            // A Hello always starts a fresh connection: drop anything left from an earlier one
            // that used the same player ID.
            if (_players.TryGetValue(playerId, out var stale)) {
                LeaveScene(stale);
                _players.Remove(playerId);
            }
            var player = GetOrCreatePlayer(playerId);
            player.Welcomed = true;
            player.IsServerHost = packet.IsServerHost;
            _outbox.Send(PacketId.Welcome, new WelcomePacket {
                PlayerId = playerId,
                ProtocolVersion = ProtocolInfo.Version,
                Settings = _settings().Clone()
            }, playerId);
        }
    }

    /// <summary>The server stopped: forget every player and room.</summary>
    public void Reset() {
        lock (_lock) {
            _players.Clear();
            _scenes.Clear();
        }
    }

    public void HandlePlayerDisconnect(ushort playerId) {
        lock (_lock) {
            if (!_players.TryGetValue(playerId, out var player)) return;
            LeaveScene(player);
            _players.Remove(playerId);
        }
    }

    public void HandleSceneEnter(ushort playerId, SceneEnterPacket packet) {
        lock (_lock) {
            var player = GetOrCreatePlayer(playerId);
            string scene = packet.Scene ?? string.Empty;

            if (scene.Length > 0 && player.Scene == scene && _scenes.TryGetValue(scene, out var current)) {
                // Re-announcement (e.g. after a reconnect of the addon state): resend the room state.
                SendSnapshot(player, current);
                return;
            }

            LeaveScene(player);
            if (scene.Length == 0) return;

            if (!_scenes.TryGetValue(scene, out var record)) {
                record = new SceneRecord(scene);
                _scenes[scene] = record;
            }

            player.Scene = scene;
            player.EnterOrder = ++_enterCounter;
            player.Status = CocoonStatus.Standing;
            record.Members.Add(playerId);
            SendSnapshot(player, record);
        }
    }

    /// <summary>Removes the player from their room and hands their enemies to someone still there.</summary>
    private void LeaveScene(PlayerRecord player) {
        string? sceneName = player.Scene;
        if (sceneName == null) return;
        player.Scene = null;

        if (player.Status != CocoonStatus.Standing) {
            // Tell everyone (not only the old room) so no client keeps a stale cocoon on screen.
            player.Status = CocoonStatus.Standing;
            var clear = NextCocoonPacket(player, CocoonStatus.Standing, 0, 0);
            foreach (var other in _players.Values) {
                if (other.Id != player.Id && other.Welcomed) _outbox.Send(PacketId.CocoonState, clear, other.Id);
            }
        }

        if (!_scenes.TryGetValue(sceneName, out var scene)) return;
        scene.Members.Remove(player.Id);

        if (scene.Members.Count == 0) {
            // Nobody left: forget the room so the next visit starts from the game's own state.
            _scenes.Remove(sceneName);
            return;
        }

        foreach (var group in scene.Groups.Values) {
            if (group.Owner == player.Id) {
                SetOwner(scene, group, PickNewOwner(scene, group));
            }
        }
    }

    private ushort PickNewOwner(SceneRecord scene, GroupRecord group) {
        ushort best = NoOwner;
        double bestScore = double.MaxValue;
        foreach (ushort id in scene.Members) {
            if (!_players.TryGetValue(id, out var player)) continue;
            double score = 0;
            if (player.Status != CocoonStatus.Standing) score += 1_000_000;

            var pos = _positions(id);
            if (group.HasPos && pos.HasValue) {
                score += Distance(pos.Value.X, pos.Value.Y, group.X, group.Y);
            } else {
                score += 1_000;
            }

            if (!player.IsServerHost) score += HostPreferenceDistance;
            score += player.EnterOrder * 1e-9;

            if (score < bestScore) {
                bestScore = score;
                best = id;
            }
        }
        return best;
    }

    #endregion

    #region Ownership

    public void HandleClaim(ushort playerId, ClaimPacket packet) {
        lock (_lock) {
            if (!TryGetRoom(playerId, out var player, out var scene)) return;
            var group = GetOrCreateGroup(scene, packet.GroupId);
            if (!group.HasPos) {
                group.X = packet.X;
                group.Y = packet.Y;
                group.HasPos = true;
            }

            if (group.Owner == playerId || player.Status != CocoonStatus.Standing) {
                SendOwner(group, playerId);
                return;
            }

            if (CanTakeOver(scene, group, player, packet.Reason)) {
                SetOwner(scene, group, playerId);
            } else {
                SendOwner(group, playerId);
            }
        }
    }

    public void HandleRelease(ushort playerId, ReleasePacket packet) {
        lock (_lock) {
            if (!TryGetRoom(playerId, out _, out var scene)) return;
            if (!scene.Groups.TryGetValue(packet.GroupId, out var group)) return;
            if (group.Owner != playerId || group.Epoch != packet.Epoch) return;
            group.RecentReleases[playerId] = _clock();
            // Straight to a teammate near it: with nobody owning it, every game would run it on its own.
            SetOwner(scene, group, packet.HandOver ? PickSuccessor(scene, group) : NoOwner);
        }
    }

    /// <summary>
    /// The standing player nearest to the enemy, if one is close enough. Players who gave it up in
    /// the last few seconds are skipped: two paused players would otherwise pass it back and forth.
    /// </summary>
    private ushort PickSuccessor(SceneRecord scene, GroupRecord group) {
        if (!group.HasPos) return NoOwner;
        double now = _clock();
        ushort best = NoOwner;
        double bestDistance = SuccessorDistance;
        foreach (ushort id in scene.Members) {
            if (!_players.TryGetValue(id, out var player) || player.Status != CocoonStatus.Standing) continue;
            if (group.RecentReleases.TryGetValue(id, out double releasedAt) && now - releasedAt < RecentReleaseSeconds) continue;
            var pos = _positions(id);
            if (!pos.HasValue) continue;
            double distance = Distance(pos.Value.X, pos.Value.Y, group.X, group.Y);
            if (distance >= bestDistance) continue; // ties: whoever entered the room first
            best = id;
            bestDistance = distance;
        }
        return best;
    }

    private bool CanTakeOver(SceneRecord scene, GroupRecord group, PlayerRecord claimer, ClaimReason reason) {
        if (!OwnerIsValid(scene, group)) return true;
        var owner = _players[group.Owner];
        if (owner.Status != CocoonStatus.Standing) return true;

        double now = _clock();
        if (now - group.LastOwnerPacket > OwnerSilenceTimeout) return true;
        if (reason == ClaimReason.Stimulus && !group.OwnerHasActed && now - group.LastFsmChange > DormantStealSeconds) return true;

        if (group.HasPos) {
            var ownerPos = _positions(owner.Id);
            var claimerPos = _positions(claimer.Id);
            if (ownerPos.HasValue && claimerPos.HasValue) {
                double ownerDist = Distance(ownerPos.Value.X, ownerPos.Value.Y, group.X, group.Y);
                double claimerDist = Distance(claimerPos.Value.X, claimerPos.Value.Y, group.X, group.Y);
                if (ownerDist > StealOwnerDistance && claimerDist < StealClaimerDistance && claimerDist + StealMargin < ownerDist) {
                    return true;
                }
            }
        }
        return false;
    }

    private bool OwnerIsValid(SceneRecord scene, GroupRecord group) {
        return group.Owner != NoOwner && scene.Members.Contains(group.Owner) && _players.ContainsKey(group.Owner);
    }

    private void SetOwner(SceneRecord scene, GroupRecord group, ushort owner) {
        double now = _clock();
        group.Owner = owner;
        group.Epoch++;
        group.LastOwnerPacket = now;
        group.LastFsmChange = now;
        group.OwnerHasActed = false;
        var packet = new EntityOwnerPacket { GroupId = group.Id, OwnerId = owner, Epoch = group.Epoch };
        foreach (ushort member in scene.Members) {
            _outbox.Send(PacketId.EntityOwner, packet, member);
        }
    }

    private void SendOwner(GroupRecord group, ushort recipient) {
        _outbox.Send(PacketId.EntityOwner, new EntityOwnerPacket {
            GroupId = group.Id, OwnerId = group.Owner, Epoch = group.Epoch
        }, recipient);
    }

    #endregion

    #region Enemy state relay

    public void HandleEntityState(ushort playerId, EntityStatePacket packet) {
        lock (_lock) {
            if (!TryGetOwnedGroup(playerId, packet.GroupId, packet.Epoch, out var scene, out var group)) return;
            group.LastOwnerPacket = _clock();
            if (packet.EntityId == packet.GroupId) {
                group.X = packet.X;
                group.Y = packet.Y;
                group.HasPos = true;
            }

            var entity = GetOrCreateEntity(scene, packet.EntityId, packet.GroupId);
            if (packet.Life > entity.Life) entity.Life = packet.Life;
            entity.State = packet;
            Relay(scene, playerId, PacketId.EntityState, packet);
        }
    }

    public void HandleFsmState(ushort playerId, FsmStatePacket packet) {
        lock (_lock) {
            if (!TryGetOwnedGroup(playerId, packet.GroupId, packet.Epoch, out var scene, out var group)) return;
            double now = _clock();
            group.LastOwnerPacket = now;
            if (!packet.IsRefresh) {
                group.LastFsmChange = now;
                group.OwnerHasActed = true;
            }

            if (!group.FsmStates.TryGetValue(packet.FsmId, out var previous) ||
                Versions.IsNewer(packet.Epoch, packet.Seq, previous.Epoch, previous.Seq)) {
                group.FsmStates[packet.FsmId] = packet;
            }
            Relay(scene, playerId, PacketId.FsmState, packet);
        }
    }

    /// <summary>
    /// Only the current owner of the spawning group may announce its spawns. The living ones are
    /// kept, so a player entering the room later gets them too. A removal (despawned without
    /// dying) may also come from whoever owns the spawned enemy itself.
    /// </summary>
    public void HandleSpawnNotice(ushort playerId, SpawnNoticePacket packet) {
        lock (_lock) {
            if (!TryGetRoom(playerId, out _, out var scene)) return;
            bool ownsSpawner = scene.Groups.TryGetValue(packet.GroupId, out var spawner)
                               && spawner.Owner == playerId && spawner.Epoch == packet.Epoch;

            if (packet.IsRemoved) {
                bool ownsSpawn = scene.Groups.TryGetValue(packet.SpawnId, out var spawned) && spawned.Owner == playerId;
                if (!ownsSpawner && !ownsSpawn) return;
                scene.Spawns.Remove(packet.SpawnId);
                Relay(scene, playerId, PacketId.SpawnNotice, packet);
                return;
            }

            if (!ownsSpawner) return;
            spawner!.LastOwnerPacket = _clock();
            var kind = (packet.GroupId, packet.PrefabHash);
            if (!scene.SpawnFloors.TryGetValue(kind, out uint floor) || packet.Ordinal > floor) scene.SpawnFloors[kind] = packet.Ordinal;
            if (scene.Entities.TryGetValue(packet.SpawnId, out var entity) && entity.IsDead) return;
            var record = packet.Copy();
            record.Flags = 0;
            scene.Spawns[packet.SpawnId] = record;
            Relay(scene, playerId, PacketId.SpawnNotice, packet);
        }
    }

    public void HandleHp(ushort playerId, EntityHpPacket packet) {
        lock (_lock) {
            if (!TryGetOwnedGroup(playerId, packet.GroupId, packet.Epoch, out var scene, out var group)) return;
            group.LastOwnerPacket = _clock();
            var entity = GetOrCreateEntity(scene, packet.EntityId, packet.GroupId);
            if (packet.Life > entity.Life) entity.Life = packet.Life;
            if (entity.Hp == null || Versions.IsNewer(packet.Epoch, packet.HpSeq, entity.Hp.Epoch, entity.Hp.HpSeq)) {
                entity.Hp = packet;
            }
            Relay(scene, playerId, PacketId.EntityHp, packet);
        }
    }

    public void HandleDamage(ushort playerId, DamagePacket packet) {
        lock (_lock) {
            if (!TryGetRoom(playerId, out var player, out var scene)) return;
            var group = GetOrCreateGroup(scene, packet.GroupId);
            var entity = GetOrCreateEntity(scene, packet.EntityId, packet.GroupId);
            if (entity.IsDead) return;

            packet.AttackerId = playerId;

            if (!OwnerIsValid(scene, group)) {
                // Hitting an enemy nobody simulates makes the attacker its owner.
                // The attacker already applied the hit locally, so nothing is forwarded.
                if (player.Status == CocoonStatus.Standing) SetOwner(scene, group, playerId);
                return;
            }

            if (group.Owner == playerId) return;
            _outbox.Send(PacketId.Damage, packet, group.Owner);
        }
    }

    public void HandleDeath(ushort playerId, EntityDeathPacket packet) {
        lock (_lock) {
            if (!TryGetRoom(playerId, out _, out var scene)) return;
            var group = GetOrCreateGroup(scene, packet.GroupId);
            var entity = GetOrCreateEntity(scene, packet.EntityId, packet.GroupId);

            if (packet.Life < entity.Life || entity.DeadLife >= packet.Life) return;

            // Only owners report deaths, and the reporter's game has already run it. If ownership
            // moved while the report was on its way, it still counts: dropping it would leave the
            // enemy dead for that player and alive for everyone else.
            if (!OwnerIsValid(scene, group)) SetOwner(scene, group, playerId);

            entity.DeadLife = packet.Life;
            if (packet.Life > entity.Life) entity.Life = packet.Life;
            entity.Death = packet;
            scene.Spawns.Remove(packet.EntityId);
            Relay(scene, playerId, PacketId.EntityDeath, packet);
        }
    }

    #endregion

    #region Cocoon

    public void HandleCocoonState(ushort playerId, CocoonStatePacket packet) {
        lock (_lock) {
            var player = GetOrCreatePlayer(playerId);
            // Statuses are numbered by the player: a late, older one must not overwrite a newer one.
            if (packet.Seq != 0) {
                if (packet.Seq <= player.ClientCocoonSeq) return;
                player.ClientCocoonSeq = packet.Seq;
            }
            player.Status = packet.Status;
            var outgoing = NextCocoonPacket(player, packet.Status, packet.Hp, packet.MaxHp);
            if (player.Scene == null || !_scenes.TryGetValue(player.Scene, out var scene)) return;
            Relay(scene, playerId, PacketId.CocoonState, outgoing);
        }
    }

    public void HandleCocoonHit(ushort playerId, CocoonHitPacket packet) {
        lock (_lock) {
            if (!TryGetRoom(playerId, out _, out var scene)) return;
            if (!scene.Members.Contains(packet.TargetPlayerId)) return;
            if (!_players.TryGetValue(packet.TargetPlayerId, out var target) || target.Status != CocoonStatus.Cocooned) return;
            packet.AttackerId = playerId;
            _outbox.Send(PacketId.CocoonHit, packet, packet.TargetPlayerId);
        }
    }

    private CocoonStatePacket NextCocoonPacket(PlayerRecord player, CocoonStatus status, ushort hp, ushort maxHp) {
        // One counter for the whole server, so numbers keep increasing even when a player
        // reconnects with the same ID (clients compare against the last number they saw).
        player.CocoonSeq = ++_cocoonSeq;
        var packet = new CocoonStatePacket {
            PlayerId = player.Id, Status = status, Hp = hp, MaxHp = maxHp, Seq = player.CocoonSeq
        };
        player.LastCocoon = packet;
        return packet;
    }

    #endregion

    #region Snapshot

    /// <summary>Everything a player entering a room needs to match the others already there.</summary>
    private void SendSnapshot(PlayerRecord player, SceneRecord scene) {
        // Spawns first: the newcomer's game did not make them, so it creates them (at their latest position).
        foreach (var spawn in scene.Spawns.Values) {
            var copy = spawn.Copy();
            copy.Flags = SpawnNoticePacket.FlagSnapshot;
            if (scene.Entities.TryGetValue(spawn.SpawnId, out var entity) && entity.State != null) {
                copy.X = entity.State.X;
                copy.Y = entity.State.Y;
            }
            _outbox.Send(PacketId.SpawnNotice, copy, player.Id);
        }
        foreach (var floor in scene.SpawnFloors) {
            _outbox.Send(PacketId.SpawnNotice, new SpawnNoticePacket {
                GroupId = floor.Key.Spawner, PrefabHash = floor.Key.Prefab, Ordinal = floor.Value, Flags = SpawnNoticePacket.FlagFloor
            }, player.Id);
        }

        foreach (var group in scene.Groups.Values) {
            SendOwner(group, player.Id);
            foreach (var fsm in group.FsmStates.Values) {
                if (fsm.Epoch != group.Epoch) continue;
                // Sent as "current state": the newcomer has not seen the transitions before it.
                _outbox.Send(PacketId.FsmState, new FsmStatePacket {
                    GroupId = fsm.GroupId, Epoch = fsm.Epoch, FsmId = fsm.FsmId, Seq = fsm.Seq,
                    IsRefresh = true, StateName = fsm.StateName, Seed = fsm.Seed
                }, player.Id);
            }
        }

        foreach (var entity in scene.Entities.Values) {
            if (entity.IsDead && entity.Death != null) _outbox.Send(PacketId.EntityDeath, entity.Death, player.Id);
            if (entity.Hp != null) _outbox.Send(PacketId.EntityHp, entity.Hp, player.Id);
            if (entity.State != null) _outbox.Send(PacketId.EntityState, entity.State, player.Id);
        }

        foreach (ushort member in scene.Members) {
            if (member == player.Id || !_players.TryGetValue(member, out var other)) continue;
            if (other.Status != CocoonStatus.Standing && other.LastCocoon != null) {
                _outbox.Send(PacketId.CocoonState, other.LastCocoon, player.Id);
            }
        }
    }

    #endregion

    #region Helpers

    private PlayerRecord GetOrCreatePlayer(ushort id) {
        if (!_players.TryGetValue(id, out var player)) {
            player = new PlayerRecord { Id = id };
            _players[id] = player;
        }
        return player;
    }

    private bool TryGetRoom(ushort playerId, out PlayerRecord player, out SceneRecord scene) {
        player = null!;
        scene = null!;
        if (!_players.TryGetValue(playerId, out var foundPlayer) || foundPlayer.Scene == null) return false;
        if (!_scenes.TryGetValue(foundPlayer.Scene, out var foundScene)) return false;
        player = foundPlayer;
        scene = foundScene;
        return true;
    }

    private bool TryGetOwnedGroup(ushort playerId, uint groupId, uint epoch, out SceneRecord scene, out GroupRecord group) {
        group = null!;
        if (!TryGetRoom(playerId, out _, out scene)) return false;
        if (!scene.Groups.TryGetValue(groupId, out var found)) return false;
        if (found.Owner != playerId || found.Epoch != epoch) return false;
        group = found;
        return true;
    }

    private static GroupRecord GetOrCreateGroup(SceneRecord scene, uint groupId) {
        if (!scene.Groups.TryGetValue(groupId, out var group)) {
            group = new GroupRecord { Id = groupId };
            scene.Groups[groupId] = group;
        }
        return group;
    }

    private static EntityRecord GetOrCreateEntity(SceneRecord scene, uint entityId, uint groupId) {
        if (!scene.Entities.TryGetValue(entityId, out var entity)) {
            entity = new EntityRecord { Id = entityId, GroupId = groupId };
            scene.Entities[entityId] = entity;
        }
        return entity;
    }

    private void Relay<T>(SceneRecord scene, ushort sender, PacketId id, T packet) where T : IPacketData, new() {
        foreach (ushort member in scene.Members) {
            if (member != sender) _outbox.Send(id, packet, member);
        }
    }

    private static double Distance(float ax, float ay, float bx, float by) {
        double dx = ax - bx;
        double dy = ay - by;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    #endregion

    #region Queries (diagnostics and tests)

    public ushort GetOwner(string scene, uint groupId) {
        lock (_lock) {
            return _scenes.TryGetValue(scene, out var s) && s.Groups.TryGetValue(groupId, out var g) ? g.Owner : NoOwner;
        }
    }

    public uint GetEpoch(string scene, uint groupId) {
        lock (_lock) {
            return _scenes.TryGetValue(scene, out var s) && s.Groups.TryGetValue(groupId, out var g) ? g.Epoch : 0;
        }
    }

    public bool IsDead(string scene, uint entityId) {
        lock (_lock) {
            return _scenes.TryGetValue(scene, out var s) && s.Entities.TryGetValue(entityId, out var e) && e.IsDead;
        }
    }

    public bool HasScene(string scene) {
        lock (_lock) {
            return _scenes.ContainsKey(scene);
        }
    }

    public IReadOnlyList<ushort> GetMembers(string scene) {
        lock (_lock) {
            return _scenes.TryGetValue(scene, out var s) ? s.Members.ToArray() : Array.Empty<ushort>();
        }
    }

    #endregion
}
