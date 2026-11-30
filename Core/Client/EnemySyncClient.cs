using System;
using System.Collections.Generic;
using EnemySyncRevamped.Protocol;
using SSMP.Networking.Packet;

namespace EnemySyncRevamped.Core.Client;

/// <summary>What the game should do with a hit on an enemy.</summary>
public readonly struct HitPlan {
    /// <summary>Let the game's own damage code run.</summary>
    public readonly bool RunNative;

    /// <summary>Send the hit to the enemy's owner.</summary>
    public readonly bool Forward;

    /// <summary>A hit by the local hero: apply co-op damage scaling.</summary>
    public readonly bool Scale;

    public HitPlan(bool runNative, bool forward, bool scale) {
        RunNative = runNative;
        Forward = forward;
        Scale = scale;
    }

    public static readonly HitPlan Native = new(true, false, false);
    public static readonly HitPlan Block = new(false, false, false);
}

/// <summary>
/// Client-side coordinator of enemy sync: connection state, room announcements, incoming
/// packets, the decisions made at the game's hook points (hits, deaths, FSM transitions) and
/// the periodic decisions to claim or release enemies. Free of any game/Unity code.
/// </summary>
public sealed class EnemySyncClient {
    private const double TickInterval = 0.2;
    private const double EarlyPacketLifetime = 10;

    public IClientHost Host { get; }

    public bool Welcomed { get; private set; }
    public ushort LocalId { get; private set; } = ProtocolInfo.NoPlayer;
    public SyncSettings Settings { get; private set; } = new();
    public string CurrentRoom { get; private set; } = string.Empty;
    public readonly OwnershipPolicy Policy = new();

    /// <summary>Connected, identified by the server and syncing. When false, everything runs like single player.</summary>
    public bool Active => Welcomed && LocalId != ProtocolInfo.NoPlayer && Host.IsConnected;

    public double Now => Host.Now;

    /// <summary>A teammate is in this room, so position updates are worth sending at full rate.</summary>
    public bool HasAudience => Host.RemotePlayersInRoom > 0;

    /// <summary>Increases whenever a teammate arrives in the room, so owners send their state right away.</summary>
    public int AudienceVersion { get; private set; }

    private readonly Dictionary<uint, EnemyCore> _byId = new();
    private readonly List<EnemyCore> _roots = new();
    private readonly List<(double Time, PacketId Id, IPacketData Packet)> _early = new();
    private double _nextTick;
    private int _lastAudience;
    private int _remoteDamageDepth;
    private int _remoteDeathDepth;
    private readonly List<EnemyCore> _remoteDeathRoots = new();
    private int _takeDamageDepth;

    public bool ApplyingRemoteDamage => _remoteDamageDepth > 0;
    public bool ApplyingRemoteDeath => _remoteDeathDepth > 0;

    public SpawnTracker Spawns { get; }

    /// <summary>Same random choices for enemies on every game (see <see cref="Client.RandomSync"/>).</summary>
    public RandomSync Random { get; }

    private readonly System.Random _seeds;

    /// <param name="seedSource">Seed for picking state seeds (tests pass one to be reproducible).</param>
    public EnemySyncClient(IClientHost host, int? seedSource = null) {
        Host = host;
        Spawns = new SpawnTracker(this);
        Random = new RandomSync(host.GameRandom);
        _seeds = new System.Random(seedSource ?? Environment.TickCount);
    }

    #region Registry

    public IReadOnlyList<EnemyCore> Roots => _roots;

    public EnemyCore CreateEnemy(uint id, string key, IEnemyBody body, EnemyCore? root, bool isLarge) {
        var enemy = new EnemyCore(this, id, key, body, root, isLarge);
        _byId[id] = enemy;
        if (enemy.IsRoot) _roots.Add(enemy);
        return enemy;
    }

    public void Unregister(EnemyCore enemy) {
        if (_byId.TryGetValue(enemy.Id, out var current) && ReferenceEquals(current, enemy)) _byId.Remove(enemy.Id);
        _roots.Remove(enemy);
        enemy.Root.Members.Remove(enemy);
        if (enemy.IsRuntimeSpawn && enemy.IsRoot) Spawns.OnUnregistered(enemy);
    }

    public EnemyCore? Get(uint id) => _byId.TryGetValue(id, out var enemy) ? enemy : null;

    #endregion

    #region Connection and rooms

    public void OnConnected(bool isServerHost) {
        Welcomed = false;
        LocalId = ProtocolInfo.NoPlayer;
        Host.Send(PacketId.Hello, new HelloPacket { IsServerHost = isServerHost });
    }

    public void OnWelcome(WelcomePacket packet, string activeRoom) {
        if (packet.ProtocolVersion != ProtocolInfo.Version) {
            Host.Log($"Server uses enemy sync protocol {packet.ProtocolVersion}, this client uses {ProtocolInfo.Version}. Enemy sync disabled.");
            return;
        }
        LocalId = packet.PlayerId;
        Settings = packet.Settings;
        Welcomed = true;
        Host.Log($"Enemy sync active as player {packet.PlayerId}");
        AnnounceRoom(activeRoom);
    }

    /// <summary>The connection is gone: everything goes back to running locally.</summary>
    public void OnDisconnected() {
        Welcomed = false;
        foreach (var root in _roots.ToArray()) {
            foreach (var member in root.Members.ToArray()) member.OnDisconnected();
        }
        _early.Clear();
        LocalId = ProtocolInfo.NoPlayer;
        Spawns.Reset();
    }

    public void OnRoomChanged(string room) {
        if (Welcomed) AnnounceRoom(room);
        else CurrentRoom = room ?? string.Empty;
    }

    private void AnnounceRoom(string room) {
        CurrentRoom = room ?? string.Empty;
        foreach (var root in _roots) {
            foreach (var member in root.Members) member.ResetForNewVisit();
        }
        _early.Clear();
        Spawns.Reset();
        Host.Send(PacketId.SceneEnter, new SceneEnterPacket { Scene = CurrentRoom });
        Host.Verbose($"Entered room '{CurrentRoom}'");
    }

    #endregion

    #region Incoming packets

    public void OnOwner(EntityOwnerPacket packet) {
        var enemy = Get(packet.GroupId);
        if (enemy == null) {
            Buffer(PacketId.EntityOwner, packet);
            return;
        }
        enemy.Root.ApplyOwner(packet.OwnerId, packet.Epoch);
    }

    public void OnState(EntityStatePacket packet) {
        // Frequent and unreliable: never buffered, the next one will do.
        Get(packet.EntityId)?.OnRemoteState(packet);
    }

    public void OnFsmState(FsmStatePacket packet) {
        var root = Get(packet.GroupId);
        if (root == null) {
            Buffer(PacketId.FsmState, packet);
            return;
        }
        root.OnRemoteFsmState(packet);
    }

    public void OnHp(EntityHpPacket packet) {
        var enemy = Get(packet.EntityId);
        if (enemy == null) {
            Buffer(PacketId.EntityHp, packet);
            return;
        }
        enemy.OnRemoteHp(packet);
    }

    public void OnDeath(EntityDeathPacket packet) {
        var enemy = Get(packet.EntityId);
        if (enemy == null) {
            Buffer(PacketId.EntityDeath, packet);
            return;
        }
        enemy.OnRemoteDeath(packet);
    }

    /// <summary>Owner side: a teammate hit an enemy we simulate.</summary>
    public void OnDamage(DamagePacket packet) {
        Get(packet.EntityId)?.ApplyRemoteDamage(packet, ScaleFactor());
    }

    public void OnSpawnNotice(SpawnNoticePacket packet) {
        Spawns.OnNotice(packet);
    }

    #endregion

    #region Hook points (called from the game patches)

    public void EnterTakeDamage() => _takeDamageDepth++;

    public void ExitTakeDamage() => _takeDamageDepth--;

    /// <summary>
    /// Decides what happens with a hit on an enemy (between <see cref="EnterTakeDamage"/> and
    /// <see cref="ExitTakeDamage"/>).
    ///  - Owner: the game applies it; the new HP is streamed.
    ///  - Puppet / unowned: applied locally (instant feedback) and also sent to the owner.
    ///  - Teammates' avatars never damage enemies locally; their own game sends their hits.
    /// </summary>
    public HitPlan PlanHit(EnemyCore? enemy, bool fromRemoteAvatar, bool heroHit) {
        if (!Active || ApplyingRemoteDamage) return HitPlan.Native;
        if (fromRemoteAvatar) return HitPlan.Block;

        // Nested call: the game forwarding damage between parts of the same enemy.
        if (_takeDamageDepth > 1) return HitPlan.Native;
        if (enemy == null || enemy.IsDeadNet) return HitPlan.Native;

        var role = enemy.Root.EffectiveRole;
        if (!heroHit) {
            // Environment and other enemies only affect the copy that is actually simulated.
            return role == GroupRole.Puppet ? HitPlan.Block : HitPlan.Native;
        }
        return new HitPlan(true, role != GroupRole.Owner, true);
    }

    public void AfterHit(EnemyCore? enemy, bool heroHit) {
        if (!Active || enemy == null) return;
        enemy.OnAfterLocalDamage(heroHit);
    }

    /// <summary>Only the owner decides when an enemy dies; everyone else runs the death when told.</summary>
    public bool AllowDie(EnemyCore? enemy, float? direction, byte attackType, byte element) {
        if (!Active) return true;
        if (enemy == null || enemy.IsDeadNet) return true;
        // The death being applied for its owner, and its own parts. Other enemies that die as a
        // consequence (e.g. summons killed by their boss's death) follow the normal rules, so an
        // owned summon still reports its death.
        if (_remoteDeathRoots.Contains(enemy.Root)) return true;

        switch (enemy.Root.EffectiveRole) {
            case GroupRole.Owner:
                enemy.ReportLocalDeath(direction, attackType, element);
                return true;
            case GroupRole.Puppet:
                enemy.NoteBlockedDeath(direction, attackType);
                return false;
            default:
                // Nobody owns it yet: become the owner first, then the death runs and is shared.
                enemy.NoteBlockedDeath(direction, attackType);
                RequestClaim(enemy.Root, ClaimReason.Death);
                return false;
        }
    }

    /// <summary>
    /// Knockback (recoil) may only move an enemy where it is simulated: on a remote copy it would
    /// fight the owner's position, and the owner's own knockback reaches it through the position stream.
    /// </summary>
    public bool AllowKnockback(EnemyCore? enemy) {
        return !Active || enemy == null || enemy.IsDeadNet || enemy.Root.EffectiveRole != GroupRole.Puppet;
    }

    /// <summary>
    /// An enemy's code wants to grab, lock, push, drain or directly hit the local hero. Its moves
    /// are aimed at one player, its victim: the owner's player, or the teammate it targets (boss
    /// target rotation). Every client replays the same moves, so the effect applies only on the
    /// victim's game: a copy does not take the local hero for a move aimed at the owner, and the
    /// owner's hero is not taken when the boss is after a teammate. Releases are never refused,
    /// so no one gets stuck.
    /// </summary>
    public bool BlocksHeroEffects(EnemyCore enemy) {
        if (!Active || enemy.IsDeadNet) return false;
        var root = enemy.Root;
        ushort victim;
        switch (root.Role) {
            case GroupRole.Owner:
                victim = root.TargetId == ProtocolInfo.NoPlayer ? LocalId : root.TargetId;
                break;
            case GroupRole.Puppet:
                victim = root.RemoteTargetId == ProtocolInfo.NoPlayer ? root.OwnerId : root.RemoteTargetId;
                break;
            default:
                return false;
        }
        return victim != LocalId;
    }

    /// <summary>An FSM of a registered group wants to change state by itself. True = refuse.</summary>
    public bool ShouldBlockTransition(EnemyCore root, FsmSlot slot, string? eventName) {
        if (!Active || !root.BlocksNativeTransitions) return false;
        root.NoteBlockedTransition(slot, eventName);
        return true;
    }

    /// <summary>
    /// An FSM of a registered group is entering a state, before its actions run. Owners stream it.
    /// Returns the random seed the state's actions must run with (0: the game's own numbers):
    /// a new one when this client owns the enemy, the owner's one when this is a mirrored state.
    /// </summary>
    public uint OnFsmEnteringState(EnemyCore root, FsmSlot slot, string stateName) {
        // A new state: an exit refused in the previous one no longer applies.
        slot.RefusedEvent = null;
        slot.RefusedInState = null;
        uint armed = slot.ArmedState == stateName ? slot.ArmedSeed : 0;
        slot.ArmedState = null;
        if (!Active) return 0;

        if (root.EffectiveRole == GroupRole.Owner && !root.IsDeadNet) {
            uint seed = Settings.RandomSync ? NewSeed() : 0;
            root.OnOwnerFsmEntered(slot, stateName, seed);
            return seed;
        }
        return Settings.RandomSync ? armed : 0;
    }

    private uint NewSeed() {
        uint seed;
        do {
            seed = (uint)_seeds.Next() ^ ((uint)_seeds.Next() << 16);
        } while (seed == 0);
        return seed;
    }

    #endregion

    #region Outgoing

    public float ScaleFactor() {
        return DamageScaling.Factor(1 + Host.RemotePlayersInRoom, Settings.ExtraEnemyHealthPerPlayer);
    }

    public void SendHit(EnemyCore enemy, DamagePacket hit) {
        hit.EntityId = enemy.Id;
        hit.GroupId = enemy.Root.Id;
        hit.Raw = false;
        Host.Send(PacketId.Damage, hit);
    }

    public void SendRawDamage(EnemyCore enemy, int amount) {
        if (amount <= 0) return;
        Host.Send(PacketId.Damage, new DamagePacket {
            EntityId = enemy.Id, GroupId = enemy.Root.Id, Raw = true, Amount = amount, Multiplier = 1f
        });
    }

    public void RequestClaim(EnemyCore root, ClaimReason reason) {
        if (!Active || !root.IsRoot) return;
        double now = Now;
        if (now < root.NextClaimAllowed) return;
        root.NextClaimAllowed = now + (reason == ClaimReason.Stimulus ? 1.5 : 1.0);
        var pose = root.Body.Pose;
        Host.Send(PacketId.Claim, new ClaimPacket { GroupId = root.Id, Reason = reason, X = pose.X, Y = pose.Y });
        Host.Verbose($"Claiming '{root.Key}' ({reason})");
    }

    /// <param name="handOver">Let the server give it to a teammate near it (false: the enemy is inactive, nobody needs it).</param>
    public void ReleaseGroup(EnemyCore root, bool handOver = true) {
        if (!root.IsRoot || root.Role != GroupRole.Owner) return;
        Host.Send(PacketId.Release, new ReleasePacket { GroupId = root.Id, Epoch = root.Epoch, HandOver = handOver });
        root.BecomeUnowned();
        Host.Verbose($"Released '{root.Key}'");
    }

    /// <summary>The local player can no longer fight (downed): teammates take over its living enemies.</summary>
    public void ReleaseAllOwned() {
        foreach (var root in _roots.ToArray()) {
            if (root.Role == GroupRole.Owner && !root.IsDeadNet) ReleaseGroup(root);
        }
    }

    #endregion

    #region Periodic decisions

    public void Update() {
        if (!Active) return;
        double now = Now;
        if (_early.Count > 0) _early.RemoveAll(e => now - e.Time > EarlyPacketLifetime);
        Spawns.Update(now);

        int audience = Host.RemotePlayersInRoom;
        if (audience > _lastAudience) AudienceVersion++;
        _lastAudience = audience;

        if (now < _nextTick) return;
        _nextTick = now + TickInterval;

        bool canFight = Host.HeroCanFight;
        bool hasHero = Host.TryGetHeroPosition(out float heroX, out float heroY);

        foreach (var root in _roots.ToArray()) {
            if (root.IsDeadNet) continue;
            // One broken enemy (e.g. destroyed by the game) must not stop the others' decisions.
            try {
                bool active = root.Body.IsActive;
                var pose = root.Body.Pose;
                var input = new OwnershipInput {
                    HeroCanFight = canFight,
                    EnemyActive = active,
                    DistanceToHero = hasHero ? EnemyCore.Distance(heroX, heroY, pose.X, pose.Y) : float.MaxValue,
                    OwnerAway = root.Role == GroupRole.Puppet && OwnerSeemsAway(root, now),
                    OwnerSilent = root.Role == GroupRole.Puppet && now - root.LastRemoteStateAt > OwnerSilentAfter,
                    Now = now
                };

                switch (Policy.Decide(root.Role, input, ref root.Timers)) {
                    case OwnershipAction.Claim:
                        RequestClaim(root, ClaimReason.Proximity);
                        break;
                    case OwnershipAction.Release:
                        ReleaseGroup(root, handOver: true);
                        break;
                    case OwnershipAction.ReleaseInactive:
                        ReleaseGroup(root, handOver: false);
                        break;
                }
            } catch (Exception e) {
                Host.Verbose($"Ownership check failed for '{root.Key}': {e.Message}");
            }
        }
    }

    /// <summary>No state from the owner for this long: it is not running the enemy (owners send at least once a second).</summary>
    public const double OwnerSilentAfter = 3;

    private bool OwnerSeemsAway(EnemyCore root, double now) {
        if (root.OwnerId == ProtocolInfo.NoPlayer) return false;
        if (Host.GetPlayerStatus(root.OwnerId) != CocoonStatus.Standing) return true;
        if (!Host.TryGetPlayerPosition(root.OwnerId, out float ox, out float oy)) return true;
        var pose = root.Body.Pose;
        return EnemyCore.Distance(ox, oy, pose.X, pose.Y) > 30f;
    }

    #endregion

    #region Early packets

    private void Buffer(PacketId id, IPacketData packet, double? time = null) {
        if (_early.Count >= 512) _early.RemoveAt(0);
        _early.Add((time ?? Now, id, packet));
    }

    /// <summary>Applies packets about enemies that were not registered yet when they arrived.</summary>
    public void ReplayEarlyPackets() {
        if (_early.Count == 0) return;
        var pending = _early.ToArray();
        _early.Clear();
        foreach (var (time, id, packet) in pending) {
            int before = _early.Count;
            switch (id) {
                case PacketId.EntityOwner: OnOwner((EntityOwnerPacket)packet); break;
                case PacketId.FsmState: OnFsmState((FsmStatePacket)packet); break;
                case PacketId.EntityHp: OnHp((EntityHpPacket)packet); break;
                case PacketId.EntityDeath: OnDeath((EntityDeathPacket)packet); break;
            }
            // Still unknown: keep the original arrival time so it expires normally.
            if (_early.Count > before) _early[_early.Count - 1] = (time, id, packet);
        }
    }

    #endregion

    #region Scopes

    public readonly struct Scope : IDisposable {
        private readonly EnemySyncClient _client;
        private readonly bool _death;

        public Scope(EnemySyncClient client, bool death) {
            _client = client;
            _death = death;
        }

        public void Dispose() {
            if (_death) {
                _client._remoteDeathDepth--;
                if (_client._remoteDeathRoots.Count > 0) _client._remoteDeathRoots.RemoveAt(_client._remoteDeathRoots.Count - 1);
            }
            else _client._remoteDamageDepth--;
        }
    }

    public Scope RemoteDamageScope() {
        _remoteDamageDepth++;
        return new Scope(this, false);
    }

    public Scope RemoteDeathScope(EnemyCore target) {
        _remoteDeathDepth++;
        _remoteDeathRoots.Add(target.Root);
        return new Scope(this, true);
    }

    #endregion
}
