using System;
using System.Collections.Generic;
using EnemySyncRevamped.Protocol;

namespace EnemySyncRevamped.Core.Client;

/// <summary>One PlayMaker FSM inside an enemy group, with its outgoing stream state.</summary>
public sealed class FsmSlot {
    public readonly IFsmHandle Handle;
    public readonly uint Id;
    /// <summary>
    /// Only a safety net against FSMs that switch state every frame: real enemies stay far below
    /// it, so every state they enter reaches the copies.
    /// </summary>
    public readonly TokenBucket Bucket = new(60f, 40f);
    public uint SeqOut;
    public bool Dirty;

    /// <summary>
    /// An event the transition gate refused while following an owner, and the state it was refused
    /// in. PlayMaker raises a state's exits (FINISHED, waits, animation ends) only once, so it is
    /// sent again when this copy stops following, if the FSM is still in that state.
    /// </summary>
    public string? RefusedEvent;
    public string? RefusedInState;

    /// <summary>The state this client last entered as owner, and the random seed it used.</summary>
    public string? LastEntryState;
    public uint LastEntrySeed;

    /// <summary>A mirrored state about to be entered, and the owner's seed for it.</summary>
    public string? ArmedState;
    public uint ArmedSeed;

    /// <summary>The random sequence of the current state (see <see cref="RandomSync"/>), and its entry count.</summary>
    public object? StateRandom;
    public int RandomEntry;

    public FsmSlot(IFsmHandle handle, uint id) {
        Handle = handle;
        Id = id;
    }
}

/// <summary>
/// Network state and rules for one enemy (one HealthManager in the game).
///
/// Enemies are grouped: an enemy nested inside another belongs to the outer one's group
/// (multi-part bosses). Ownership and FSM mirroring are per group and live on the group root;
/// HP, death and position are per enemy.
///
/// Roles (per group):
///  - Unowned: nobody streams it; every client runs it like single player.
///  - Owner: this client runs its AI and streams position, HP, FSM states and death.
///  - Puppet: another client owns it. After a short grace period on spawn, the local copy
///    cannot change FSM state by itself; it enters the owner's states instead, so attacks,
///    sounds and spawns still happen locally and can hit the local player.
/// Deaths are always applied by running the game's own death code on every client.
/// </summary>
public sealed class EnemyCore {
    public const float StateInterval = 1f / 15f;
    public const float HeartbeatInterval = 1f;
    public const float SpawnGrace = 0.6f;
    public const float RefreshInterval = 10f;
    public const float StimulusClaimRange = 30f;
    public const float RawDamageAttributionWindow = 10f;

    private readonly EnemySyncClient _client;

    public uint Id { get; }
    public string Key { get; }
    public IEnemyBody Body { get; }
    public EnemyCore Root { get; }
    public bool IsRoot => ReferenceEquals(Root, this);
    public bool IsLarge { get; }
    public readonly List<EnemyCore> Members = new();

    /// <summary>Created at runtime (summons, spawners) rather than placed in the scene.</summary>
    public bool IsRuntimeSpawn { get; set; }

    /// <summary>Free slot for the game adapter (e.g. the Unity component).</summary>
    public object? Tag { get; set; }

    #region Group state (root only)

    public GroupRole Role { get; private set; } = GroupRole.Unowned;
    public ushort OwnerId { get; private set; } = ProtocolInfo.NoPlayer;
    public uint Epoch { get; private set; }
    public OwnershipTimers Timers = OwnershipTimers.Create();
    public double NextClaimAllowed;
    public double LastRemoteStateAt;
    public FsmSlot[] Fsms { get; private set; } = Array.Empty<FsmSlot>();

    public ushort TargetId = ProtocolInfo.NoPlayer;
    public ushort RemoteTargetId = ProtocolInfo.NoPlayer;
    public double NextRetargetAt;

    private readonly Dictionary<uint, FsmSlot> _fsmById = new();
    private readonly FsmMirrorBuffer _mirror = new();
    private readonly List<MirroredState> _scratch = new();
    private double _graceUntil;
    private double _nextRefreshAt;
    private bool _sendSnapshotNextUpdate;
    private bool _blockedLastFrame;

    public bool InGrace => _client.Now < _graceUntil;

    public GroupRole EffectiveRole => _client.Active ? Role : GroupRole.Unowned;

    /// <summary>This group's FSMs must ignore their own transitions and wait for the owner.</summary>
    public bool BlocksNativeTransitions => _client.Active && Role == GroupRole.Puppet && !IsDeadNet && !InGrace;

    #endregion

    #region Enemy state

    public byte Life { get; private set; }
    public int DeadLife { get; private set; } = -1;

    /// <summary>This life has ended according to the network: the game now runs it natively everywhere.</summary>
    public bool IsDeadNet => DeadLife >= Life;

    public bool LocalDeathPending { get; private set; }
    public int LastObservedHp { get; private set; }
    public double LastLocalHeroHitAt = -100;
    public readonly ScaledDamageAccumulator RawDamage = new();

    /// <summary>Was dead when it got disabled (lets pooled enemies be recognised as a new spawn).</summary>
    public bool WasDeadWhenDisabled { get; private set; }

    private float? _pendingDeathDirection;
    private byte _pendingDeathAttack = 1; // AttackTypes.Generic
    private EntityDeathPacket? _pendingRemoteDeath;
    private int _remoteDeathDelay;
    private bool _executeLocalDeath;
    private double _aliveAgainSince = -1;

    private bool _puppetPhysics;
    private uint _hpSeqOut;
    private int _lastHpSent = int.MinValue;
    private uint _hpEpochIn;
    private uint _hpSeqIn;

    private double _nextStateAt;
    private double _lastStateSentAt = -100;
    private int _audienceVersion;
    private EnemyPose _lastSent;
    private int _lastSentHpInState = int.MinValue;
    private ushort _lastSentTarget = ProtocolInfo.NoPlayer;

    /// <summary>Latest pose from the owner, for the game adapter to interpolate towards.</summary>
    public EnemyPose RemotePose;
    public double RemotePoseTime;
    public bool HasRemotePose { get; private set; }

    /// <summary>The adapter should jump to the remote pose instead of smoothing.</summary>
    public bool SnapNext;

    /// <summary>The adapter should drive this enemy's transform from <see cref="RemotePose"/>.</summary>
    public bool FollowsRemotePose => HasRemotePose && _client.Active && !IsDeadNet
                                     && Root.EffectiveRole == GroupRole.Puppet && !Root.InGrace;

    #endregion

    internal EnemyCore(EnemySyncClient client, uint id, string key, IEnemyBody body, EnemyCore? root, bool isLarge) {
        _client = client;
        Id = id;
        Key = key;
        Body = body;
        IsLarge = isLarge;
        Root = root ?? this;
        Root.Members.Add(this);
        LastObservedHp = body.Hp;
        if (IsRoot && body.IsActive) _graceUntil = client.Now + SpawnGrace;
    }

    public void SetFsms(FsmSlot[] slots) {
        Fsms = slots;
        _fsmById.Clear();
        foreach (var slot in slots) _fsmById[slot.Id] = slot;
    }

    /// <summary>Forget all network state (new room visit, reconnect). Local deaths stay true.</summary>
    public void ResetForNewVisit() {
        if (IsRoot) {
            if (Role == GroupRole.Owner) _client.Host.OnStopOwning(this);
            Role = GroupRole.Unowned;
            OwnerId = ProtocolInfo.NoPlayer;
            Epoch = 0;
            Timers = OwnershipTimers.Create();
            NextClaimAllowed = 0;
            _mirror.Reset();
            TargetId = ProtocolInfo.NoPlayer;
            RemoteTargetId = ProtocolInfo.NoPlayer;
        }
        HasRemotePose = false;
        _hpEpochIn = 0;
        _hpSeqIn = 0;
        _lastHpSent = int.MinValue;
        _lastStateSentAt = -100;
        LastObservedHp = Body.Hp;
        SyncPhysics();
    }

    /// <summary>The enemy's object became active.</summary>
    public void OnEnabled() {
        // Its FSMs restart at their start state: the short grace lets that start-up run, as on the
        // owner (whose own restart is streamed right after).
        if (IsRoot) _graceUntil = _client.Now + SpawnGrace;
        if (_pendingRemoteDeath != null) _remoteDeathDelay = 2;
        SnapNext = true;
        LastObservedHp = Body.Hp;
        // WasDeadWhenDisabled is deliberately kept: the spawn detection may run after this
        // (component order), and a reused pooled enemy gets a new EnemyCore anyway.
    }

    /// <summary>
    /// A copy created for an owner's spawn: no intro of its own, it follows the owner's position
    /// and states from the start.
    /// </summary>
    public void FollowOwnerNow() {
        if (!IsRoot) return;
        _graceUntil = 0;
        foreach (var member in Members) member.SnapNext = true;
    }

    /// <summary>The enemy's object became inactive.</summary>
    public void OnDisabled() {
        WasDeadWhenDisabled = Body.IsDead || IsDeadNet;
    }

    #region Ownership

    public void ApplyOwner(ushort owner, uint epoch) {
        if (!IsRoot) return;
        if (epoch < Epoch) return;
        if (epoch == Epoch && owner == OwnerId) return;
        Epoch = epoch;
        OwnerId = owner;
        var role = owner == ProtocolInfo.NoPlayer ? GroupRole.Unowned
            : owner == _client.LocalId ? GroupRole.Owner
            : GroupRole.Puppet;
        SetRole(role);
    }

    /// <summary>
    /// A packet with a newer epoch than we know means ownership changed and the owner packet is
    /// still on its way. The server never echoes our own packets, so someone else owns it.
    /// </summary>
    public bool ObserveRemoteEpoch(uint epoch) {
        if (epoch < Epoch) return false;
        if (epoch > Epoch) {
            Epoch = epoch;
            OwnerId = ProtocolInfo.NoPlayer;
            SetRole(GroupRole.Puppet);
        }
        return true;
    }

    /// <summary>Locally give up ownership (the server is told separately).</summary>
    internal void BecomeUnowned() {
        OwnerId = ProtocolInfo.NoPlayer;
        SetRole(GroupRole.Unowned);
    }

    public void SetRole(GroupRole role) {
        if (!IsRoot) return;
        if (Role == role) {
            if (role == GroupRole.Puppet) {
                _mirror.AdvanceEpoch(Epoch);
            } else if (role == GroupRole.Owner) {
                // Owned again under a new epoch (e.g. reclaimed): copies expect streams from 1 again.
                foreach (var slot in Fsms) {
                    slot.SeqOut = 0;
                    slot.Dirty = false;
                }
                _sendSnapshotNextUpdate = true;
                foreach (var member in Members) member.OnBecameOwner();
            }
            return;
        }

        var old = Role;
        Role = role;
        _client.Host.Verbose($"'{Key}' is now {role} (owner {OwnerId}, epoch {Epoch})");

        if (old == GroupRole.Owner) _client.Host.OnStopOwning(this);

        switch (role) {
            case GroupRole.Puppet:
                _mirror.AdvanceEpoch(Epoch);
                LastRemoteStateAt = _client.Now;
                foreach (var member in Members) {
                    // A pose from an earlier owner is old: wait for the new owner's instead of jumping to it.
                    member.HasRemotePose = false;
                    member.SnapNext = true;
                }
                _client.Spawns.OnGroupPuppeted(this);
                break;
            case GroupRole.Owner:
                Timers = OwnershipTimers.Create();
                // Each ownership starts its streams at 1, so copies can tell when one arrives late.
                foreach (var slot in Fsms) {
                    slot.SeqOut = 0;
                    slot.Dirty = false;
                }
                _sendSnapshotNextUpdate = true;
                foreach (var member in Members) member.OnBecameOwner();
                _client.Spawns.OnGroupOwned(this);
                break;
            case GroupRole.Unowned:
                Timers = OwnershipTimers.Create();
                break;
        }
        SyncGroupPhysics();
    }

    /// <summary>Re-evaluates the physics mode of every enemy in the group (after a role change).</summary>
    private void SyncGroupPhysics() {
        foreach (var member in Members) member.SyncPhysics();
    }

    /// <summary>
    /// Physics is switched off only while this copy is actually being moved to the owner's pose.
    /// At any other moment (spawn grace, before the first pose arrives, after death, when not
    /// syncing) it has normal gravity and collisions. A body with physics off that still runs
    /// its own moves keeps whatever velocity a jump, roll or knockback gives it: it would fly
    /// through walls and up out of the room.
    /// </summary>
    public void SyncPhysics() {
        bool puppet = FollowsRemotePose;
        if (puppet == _puppetPhysics) return;
        _puppetPhysics = puppet;
        if (puppet) SnapNext = true;
        Body.SetPuppetPhysics(puppet);
    }

    private void OnBecameOwner() {
        _lastHpSent = int.MinValue;
        _lastStateSentAt = -100;
        _hpEpochIn = 0;
        _hpSeqIn = 0;
        if (LocalDeathPending) _executeLocalDeath = true;
    }

    /// <summary>The transition gate ignored one of this puppet's own transitions.</summary>
    internal void NoteBlockedTransition(FsmSlot slot, string? eventName) {
        if (string.IsNullOrEmpty(eventName)) return;
        slot.RefusedEvent = eventName;
        slot.RefusedInState = slot.Handle.ActiveState;
        if (eventName == "FINISHED") return;

        // Something local (a trigger, the local hero) wants this enemy to react. If its owner has
        // not woken it (e.g. a sleeping boss), ask to take over; the refused event is then sent
        // again (see ResumeNativeFsms).
        if (!_client.Host.HeroCanFight || !_client.Host.TryGetHeroPosition(out float hx, out float hy)) return;
        var pose = Body.Pose;
        if (Distance(hx, hy, pose.X, pose.Y) > StimulusClaimRange) return;
        _client.RequestClaim(this, ClaimReason.Stimulus);
    }

    #endregion

    #region Update loop

    /// <summary>Called every frame while the enemy is active.</summary>
    public void Update() {
        SyncPhysics();
        if (IsRoot) {
            // However it happens (new owner, nobody owns it, its death, a disconnect), when this
            // copy stops following an owner its FSMs must carry on by themselves.
            bool blocked = BlocksNativeTransitions;
            if (_blockedLastFrame && !blocked) ResumeNativeFsms();
            _blockedLastFrame = blocked;
        }
        if (!_client.Active) return;
        double now = _client.Now;

        if (_pendingRemoteDeath != null) {
            if (_remoteDeathDelay > 0) _remoteDeathDelay--;
            else {
                var death = _pendingRemoteDeath;
                _pendingRemoteDeath = null;
                ApplyRemoteDeathNow(death);
            }
        }

        // Before the group update: HP changes caused by playing the owner's states are resynced
        // there and must not be mistaken for local damage.
        switch (Root.EffectiveRole) {
            case GroupRole.Owner:
                UpdateAsOwner(now);
                break;
            case GroupRole.Puppet:
            case GroupRole.Unowned:
                DetectUnexplainedDamage(now);
                break;
        }

        if (IsRoot) UpdateGroup(now);
        SyncPhysics();
    }

    private void UpdateGroup(double now) {
        switch (EffectiveRole) {
            case GroupRole.Owner:
                if (IsDeadNet) {
                    // The death sequence runs natively: point it back at the local hero.
                    if (TargetId != ProtocolInfo.NoPlayer) _client.Host.OnStopOwning(this);
                    break;
                }
                if (_sendSnapshotNextUpdate || now >= _nextRefreshAt) {
                    _sendSnapshotNextUpdate = false;
                    SendFsmSnapshot();
                    _nextRefreshAt = now + RefreshInterval;
                }
                FlushDirtyFsms(now);
                _client.Host.OnOwnerFrame(this);
                break;
            case GroupRole.Puppet:
                if (!IsDeadNet && !InGrace) ApplyMirroredStates();
                break;
        }
    }

    private void UpdateAsOwner(double now) {
        if (_executeLocalDeath) {
            _executeLocalDeath = false;
            // HP is not checked: scripted deaths (kill zones, instant-death attacks) call Die above 0 HP.
            if (LocalDeathPending && !IsDeadNet && !Body.IsDead) {
                ExecuteLocalDeath();
                return;
            }
            LocalDeathPending = false;
        }

        if (IsDeadNet) {
            DetectRevive(now);
            return;
        }

        SendHpIfChanged();
        SendStateIfNeeded(now);
    }

    #endregion

    #region Owner: sending

    private void SendStateIfNeeded(double now) {
        if (now < _nextStateAt) return;
        _nextStateAt = now + StateInterval;

        // A teammate just arrived: send right away instead of waiting for a change.
        if (_audienceVersion != _client.AudienceVersion) {
            _audienceVersion = _client.AudienceVersion;
            _lastStateSentAt = -100;
        }

        // Alone in the room: only a heartbeat, so the server knows we still simulate it.
        if (!_client.HasAudience && now - _lastStateSentAt < HeartbeatInterval) return;

        var pose = Body.Pose;
        int hp = Body.Hp;
        ushort target = Root.TargetId;

        float dx = pose.X - _lastSent.X;
        float dy = pose.Y - _lastSent.Y;
        bool changed = dx * dx + dy * dy > 0.0004f
                       || Math.Abs(pose.ScaleX - _lastSent.ScaleX) > 0.0001f
                       || Math.Abs(AngleDelta(pose.Rotation, _lastSent.Rotation)) > 1f
                       || pose.ClipHash != _lastSent.ClipHash
                       || pose.Visible != _lastSent.Visible
                       || pose.Solid != _lastSent.Solid
                       || hp != _lastSentHpInState
                       || target != _lastSentTarget;
        if (!changed && now - _lastStateSentAt < HeartbeatInterval) return;

        _lastSent = pose;
        _lastSentHpInState = hp;
        _lastSentTarget = target;
        _lastStateSentAt = now;

        _client.Host.Send(PacketId.EntityState, new EntityStatePacket {
            EntityId = Id, GroupId = Root.Id, Epoch = Root.Epoch, Life = Life,
            X = pose.X, Y = pose.Y, ScaleX = pose.ScaleX, Rotation = pose.Rotation,
            VelX = pose.VelX, VelY = pose.VelY,
            Hp = hp, HpSeq = _hpSeqOut, ClipHash = pose.ClipHash, TargetId = target,
            Flags = (byte)((pose.Visible ? EntityStatePacket.FlagVisible : 0) | (pose.Solid ? EntityStatePacket.FlagSolid : 0))
        });
    }

    public void SendHpIfChanged() {
        if (Root.EffectiveRole != GroupRole.Owner || IsDeadNet) return;
        int hp = Body.Hp;
        if (hp == _lastHpSent) return;
        _lastHpSent = hp;
        _hpSeqOut++;
        _client.Host.Send(PacketId.EntityHp, new EntityHpPacket {
            EntityId = Id, GroupId = Root.Id, Epoch = Root.Epoch, Life = Life, Hp = hp, HpSeq = _hpSeqOut
        });
    }

    /// <summary>Owner side: an FSM of this group entered a state.</summary>
    internal void OnOwnerFsmEntered(FsmSlot slot, string stateName, uint seed) {
        slot.LastEntryState = stateName;
        slot.LastEntrySeed = seed;
        if (slot.Bucket.TryTake(_client.Now)) {
            slot.Dirty = false;
            SendFsmState(slot, stateName, refresh: false, seed);
        } else {
            // Too many transitions this second: send the latest state when allowed again.
            slot.Dirty = true;
        }
    }

    private void FlushDirtyFsms(double now) {
        foreach (var slot in Fsms) {
            if (!slot.Dirty || !slot.Handle.IsReady || !slot.Bucket.TryTake(now)) continue;
            slot.Dirty = false;
            string state = slot.Handle.ActiveState;
            SendFsmState(slot, state, refresh: false, SeedOf(slot, state));
        }
    }

    private void SendFsmSnapshot() {
        foreach (var slot in Fsms) {
            if (!slot.Handle.IsReady) continue;
            string state = slot.Handle.ActiveState;
            if (!string.IsNullOrEmpty(state)) SendFsmState(slot, state, refresh: true, SeedOf(slot, state));
        }
    }

    private static uint SeedOf(FsmSlot slot, string state) => slot.LastEntryState == state ? slot.LastEntrySeed : 0;

    private void SendFsmState(FsmSlot slot, string stateName, bool refresh, uint seed) {
        if (string.IsNullOrEmpty(stateName)) return;
        slot.SeqOut++;
        _client.Host.Send(PacketId.FsmState, new FsmStatePacket {
            GroupId = Id, Epoch = Epoch, FsmId = slot.Id, Seq = slot.SeqOut, IsRefresh = refresh, StateName = stateName, Seed = seed
        });
    }

    /// <summary>Enters an owner's state on this copy, with the owner's random seed for it.</summary>
    private static void EnterMirrored(FsmSlot slot, string state, uint seed) {
        slot.ArmedState = state;
        slot.ArmedSeed = seed;
        try {
            slot.Handle.EnterMirroredState(state);
        } finally {
            slot.ArmedState = null;
        }
    }

    /// <summary>
    /// This copy stopped following an owner (it became the owner, nobody owns it, it died, or the
    /// connection dropped). A new owner first catches up with the last states the previous owner
    /// sent. Then every FSM whose exit was refused while following gets that exit again if it is
    /// still in the same state, or FINISHED if its state finished: otherwise it would wait
    /// forever, because PlayMaker raises those events only once.
    /// </summary>
    private void ResumeNativeFsms() {
        bool catchUp = _client.Active && Role == GroupRole.Owner && !IsDeadNet;
        foreach (var slot in Fsms) {
            var handle = slot.Handle;
            if (!handle.IsReady) continue;
            try {
                if (catchUp) {
                    _scratch.Clear();
                    if (_mirror.TryDrain(slot.Id, true, 1, _scratch, _client.Now)) {
                        var latest = _scratch[0];
                        if (handle.ActiveState != latest.StateName && handle.HasState(latest.StateName)) {
                            EnterMirrored(slot, latest.StateName, latest.Seed);
                        }
                    }
                }

                // Read after the catch-up: entering a state clears the record.
                string? refused = slot.RefusedEvent;
                string? refusedIn = slot.RefusedInState;
                slot.RefusedEvent = null;
                slot.RefusedInState = null;
                if (refused != null && handle.ActiveState == refusedIn) {
                    _client.Host.Verbose($"'{Key}' FSM '{handle.Name}' resumes with '{refused}' in '{refusedIn}'");
                    handle.SendEvent(refused);
                } else if (handle.StateFinished) {
                    _client.Host.Verbose($"'{Key}' FSM '{handle.Name}' resumes: '{handle.ActiveState}' had finished");
                    handle.SendEvent("FINISHED");
                }
            } catch (Exception e) {
                _client.Host.Log($"Could not resume FSM '{handle.Name}' of '{Key}': {e.Message}");
            }
        }
    }

    #endregion

    #region Puppet: receiving

    public void OnRemoteState(EntityStatePacket packet) {
        if (!Root.ObserveRemoteEpoch(packet.Epoch)) return;
        if (Root.Role != GroupRole.Puppet) return;
        if (packet.Life > Life) Life = packet.Life;

        RemotePose = new EnemyPose {
            X = packet.X, Y = packet.Y, ScaleX = packet.ScaleX, Rotation = packet.Rotation,
            VelX = packet.VelX, VelY = packet.VelY, ClipHash = packet.ClipHash,
            Visible = (packet.Flags & EntityStatePacket.FlagVisible) != 0,
            Solid = (packet.Flags & EntityStatePacket.FlagSolid) != 0
        };
        RemotePoseTime = _client.Now;
        if (!HasRemotePose) SnapNext = true;
        HasRemotePose = true;
        Root.LastRemoteStateAt = RemotePoseTime;
        if (IsRoot) RemoteTargetId = packet.TargetId;

        ApplyRemoteHp(packet.Epoch, packet.HpSeq, packet.Hp, packet.Life);
    }

    public void OnRemoteHp(EntityHpPacket packet) {
        if (!Root.ObserveRemoteEpoch(packet.Epoch)) return;
        if (packet.Life > Life && Root.Role == GroupRole.Puppet) Life = packet.Life;
        ApplyRemoteHp(packet.Epoch, packet.HpSeq, packet.Hp, packet.Life);
    }

    private void ApplyRemoteHp(uint epoch, uint seq, int hp, byte life) {
        if (Root.Role == GroupRole.Owner || life < Life || IsDeadNet) return;
        if (!Versions.IsNewer(epoch, seq, _hpEpochIn, _hpSeqIn)) return;
        _hpEpochIn = epoch;
        _hpSeqIn = seq;
        Body.Hp = hp;
        LastObservedHp = hp;
        if (hp > 0) LocalDeathPending = false;
    }

    public void OnRemoteFsmState(FsmStatePacket packet) {
        if (!IsRoot || !ObserveRemoteEpoch(packet.Epoch)) return;
        _mirror.Offer(packet.Epoch, packet.FsmId, packet.Seq, packet.StateName, packet.IsRefresh, packet.Seed, _client.Now);
        LastRemoteStateAt = _client.Now;
    }

    /// <summary>
    /// Plays the owner's transitions in order (a short backlog is replayed rather than skipped,
    /// so states that e.g. reveal an enemy at the end of its spawn intro still run here).
    /// Far behind, the buffer jumps straight to the newest state instead.
    /// </summary>
    private void ApplyMirroredStates() {
        if (!_mirror.HasPending) return;
        bool applied = false;
        foreach (var slot in Fsms) {
            if (!slot.Handle.IsReady) continue;
            _scratch.Clear();
            if (!_mirror.TryDrain(slot.Id, false, 8, _scratch, _client.Now)) continue;
            foreach (var state in _scratch) {
                var handle = slot.Handle;
                if (state.SkipIfCurrent && handle.ActiveState == state.StateName) continue;
                if (!handle.HasState(state.StateName)) {
                    _client.Host.Verbose($"'{Key}' FSM '{handle.Name}' has no state '{state.StateName}'");
                    continue;
                }
                EnterMirrored(slot, state.StateName, state.Seed);
                applied = true;
            }
        }

        // A mirrored state may change HP itself (e.g. a phase change); the owner did the same,
        // so this must not be forwarded as damage.
        if (!applied) return;
        foreach (var member in Members) member.LastObservedHp = member.Body.Hp;
    }

    #endregion

    #region Damage and death

    /// <summary>Called after the game's damage code ran on this enemy.</summary>
    internal void OnAfterLocalDamage(bool heroHit) {
        if (heroHit) LastLocalHeroHitAt = _client.Now;
        if (Root.EffectiveRole == GroupRole.Owner) SendHpIfChanged();
        else LastObservedHp = Body.Hp;
    }

    /// <summary>
    /// HP dropped on a copy we do not own without going through the damage code (damage over
    /// time from the local hero's tools, for example): forward it so the owner applies it too.
    /// </summary>
    private void DetectUnexplainedDamage(double now) {
        if (IsDeadNet) return;
        int hp = Body.Hp;
        if (hp >= LastObservedHp) {
            LastObservedHp = hp;
            return;
        }
        int delta = LastObservedHp - hp;
        LastObservedHp = hp;
        if (now - LastLocalHeroHitAt > RawDamageAttributionWindow) return;
        _client.SendRawDamage(this, delta);
    }

    /// <summary>Owner side: the game is killing this enemy. Tell everyone once per life.</summary>
    internal void ReportLocalDeath(float? direction, byte attackType, byte element) {
        if (IsDeadNet) return;
        DeadLife = Life;
        LocalDeathPending = false;
        _client.Host.Send(PacketId.EntityDeath, new EntityDeathPacket {
            EntityId = Id, GroupId = Root.Id, Life = Life,
            HasDirection = direction.HasValue, Direction = direction ?? 0f,
            AttackType = attackType, NailElement = element
        });
        _client.Host.Verbose($"'{Key}' died (life {Life}), reported to the room");
    }

    /// <summary>The game tried to kill a copy we do not own: wait for the owner (or ownership).</summary>
    internal void NoteBlockedDeath(float? direction, byte attackType) {
        LocalDeathPending = true;
        _pendingDeathDirection = direction;
        _pendingDeathAttack = attackType;
    }

    /// <summary>Owner side: run the pending death as soon as this enemy is active.</summary>
    internal void QueueLocalDeath() {
        _executeLocalDeath = true;
    }

    private void ExecuteLocalDeath() {
        LocalDeathPending = false;
        if (!Body.IsActive) return;
        try {
            Body.Die(_pendingDeathDirection, _pendingDeathAttack, 0);
        } catch (Exception e) {
            _client.Host.Log($"Could not kill '{Key}': {e.Message}");
        }
    }

    public void OnRemoteDeath(EntityDeathPacket packet) {
        if (packet.Life < Life || DeadLife >= packet.Life) return;
        DeadLife = packet.Life;
        if (packet.Life > Life) Life = packet.Life;
        LocalDeathPending = false;

        if (Body.IsActive) {
            ApplyRemoteDeathNow(packet);
        } else {
            // Not spawned locally yet (e.g. a later arena wave on this client): die as soon as it
            // appears, so the local arena still counts it and moves on.
            _pendingRemoteDeath = packet;
            _remoteDeathDelay = 2;
        }
    }

    private void ApplyRemoteDeathNow(EntityDeathPacket packet) {
        // A death of an earlier life (the enemy came back since): nothing to do.
        if (packet.Life < Life) return;
        if (!Body.IsActive) {
            _pendingRemoteDeath = packet;
            return;
        }
        // Die where the owner's copy is, but only from a recent pose (not one from an older owner).
        if (HasRemotePose && _client.Now - RemotePoseTime < 1.0) Body.SnapTo(RemotePose.X, RemotePose.Y);
        SyncPhysics();
        if (Body.IsDead) return;
        if (Body.Hp > 0) Body.Hp = 0;

        float? direction = packet.HasDirection ? packet.Direction : null;
        using (_client.RemoteDeathScope(this)) {
            try {
                Body.Die(direction, packet.AttackType, packet.NailElement);
                _client.Host.Verbose($"'{Key}' killed by the owner, death applied locally");
            } catch (Exception e) {
                _client.Host.Log($"Could not apply death of '{Key}': {e.Message}");
            }
        }
    }

    /// <summary>Owner side: a teammate hit an enemy we simulate. Apply it with the game's own code.</summary>
    internal void ApplyRemoteDamage(DamagePacket packet, float factor) {
        if (Root.EffectiveRole != GroupRole.Owner || IsDeadNet) return;

        if (packet.Raw || !Body.IsActive) {
            int amount = packet.Raw
                ? RawDamage.Apply(packet.Amount, factor)
                : Math.Max(1, (int)Math.Round(packet.Amount * packet.Multiplier * factor));
            if (amount <= 0) return;
            Body.Hp -= amount;
            if (Body.Hp <= 0 && !Body.IsDead) {
                if (Body.IsActive) {
                    try {
                        Body.Die(null, 1, 0);
                    } catch (Exception e) {
                        _client.Host.Log($"Could not kill '{Key}': {e.Message}");
                    }
                } else {
                    NoteBlockedDeath(null, 1);
                    QueueLocalDeath();
                }
            }
            SendHpIfChanged();
            return;
        }

        int hpBefore = Body.Hp;
        using (_client.RemoteDamageScope()) {
            try {
                Body.TakeHit(packet, packet.Multiplier * factor, packet.AttackerId);
            } catch (Exception e) {
                _client.Host.Log($"Teammate hit on '{Key}' failed: {e.Message}");
            }
        }
        // The hit did nothing here (blocked, invincible): the attacker already took the HP off its
        // own copy, so resend the real HP even though it did not change.
        if (Body.Hp == hpBefore) _lastHpSent = int.MinValue;
        SendHpIfChanged();
    }

    /// <summary>Owner side: an enemy that died came back (fake deaths, revives). Start a new life.</summary>
    private void DetectRevive(double now) {
        bool alive = Body.Hp > 0 && !Body.IsDead && Body.IsActive;
        if (!alive) {
            _aliveAgainSince = -1;
            return;
        }
        if (_aliveAgainSince < 0) {
            _aliveAgainSince = now;
            return;
        }
        if (now - _aliveAgainSince < 0.5 || Life == byte.MaxValue) return;
        _aliveAgainSince = -1;
        Life++;
        _lastHpSent = int.MinValue;
        _lastStateSentAt = -100;
        if (IsRoot) _sendSnapshotNextUpdate = true;
        _client.Host.Verbose($"'{Key}' is alive again (life {Life})");
    }

    /// <summary>Disconnected: finish any death we were waiting on, so nothing stays half-dead.</summary>
    public void OnDisconnected() {
        if (IsRoot) {
            if (Role == GroupRole.Owner) _client.Host.OnStopOwning(this);
            Role = GroupRole.Unowned;
            OwnerId = ProtocolInfo.NoPlayer;
        }
        SyncPhysics();
        if (LocalDeathPending && !Body.IsDead && Body.IsActive) ExecuteLocalDeath();
        LocalDeathPending = false;
    }

    #endregion

    internal static float Distance(float ax, float ay, float bx, float by) {
        float dx = ax - bx;
        float dy = ay - by;
        return (float)Math.Sqrt(dx * dx + dy * dy);
    }

    private static float AngleDelta(float a, float b) {
        float delta = (b - a) % 360f;
        if (delta > 180f) delta -= 360f;
        if (delta < -180f) delta += 360f;
        return delta;
    }
}
