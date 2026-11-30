using System;
using System.Collections.Generic;
using EnemySyncRevamped.Core;
using EnemySyncRevamped.Core.Client;
using EnemySyncRevamped.Protocol;
using HarmonyLib;
using HutongGames.PlayMaker;
using UnityEngine;

namespace EnemySyncRevamped.Client;

/// <summary>
/// Unity side of one synced enemy: gives <see cref="EnemyCore"/> (all the sync rules) access to
/// the game's HealthManager, and moves remote copies smoothly towards their owner's position.
/// </summary>
internal sealed class SyncedEnemy : MonoBehaviour, IEnemyBody {
    public EnemyCore Core = null!;
    public HealthManager Hm = null!;
    public string SceneName = string.Empty;

    /// <summary>The PlayMaker FSMs of the group (root only), for boss target redirection.</summary>
    public PlayMakerFSM[] FsmComponents = Array.Empty<PlayMakerFSM>();

    private Rigidbody2D? _rb;
    private RigidbodyType2D _savedBodyType;
    private bool _bodyOverridden;
    private tk2dSpriteAnimator? _animator;
    private Renderer? _renderer;
    private Collider2D? _collider;
    private readonly PoseFlagCorrector _flags = new();
    private Dictionary<int, tk2dSpriteAnimationClip>? _clipsByHash;
    private float _clipMismatchSince = -1f;

    public void Init(uint id, string key, string sceneName, HealthManager hm, SyncedEnemy? groupRoot) {
        Hm = hm;
        SceneName = sceneName;
        _rb = GetComponent<Rigidbody2D>();
        _animator = GetComponent<tk2dSpriteAnimator>();
        _renderer = GetComponent<Renderer>();
        _collider = GetComponent<Collider2D>();
        Core = EnemySync.Client.CreateEnemy(id, key, this, groupRoot != null ? groupRoot.Core : null, hm.hp >= 200);
        Core.Tag = this;
    }

    public bool IsRoot => Core != null && Core.IsRoot;

    #region IEnemyBody

    public int Hp {
        get => Hm != null ? Hm.hp : 0;
        set {
            if (Hm != null) Hm.hp = value;
        }
    }

    public bool IsDead => Hm == null || Hm.GetIsDead();

    public bool IsActive => this != null && gameObject.activeInHierarchy;

    public EnemyPose Pose {
        get {
            var t = transform;
            Vector2 vel = _rb != null ? _rb.linearVelocity : Vector2.zero;
            return new EnemyPose {
                X = t.position.x, Y = t.position.y, ScaleX = t.localScale.x, Rotation = t.eulerAngles.z,
                VelX = vel.x, VelY = vel.y, ClipHash = CurrentClipHash(),
                Visible = _renderer == null || _renderer.enabled,
                Solid = _collider == null || _collider.enabled
            };
        }
    }

    public void SetPuppetPhysics(bool puppet) {
        if (_rb == null) return;
        if (puppet) {
            if (!_bodyOverridden) {
                _savedBodyType = _rb.bodyType;
                _bodyOverridden = true;
            }
            _rb.bodyType = RigidbodyType2D.Kinematic;
            _rb.linearVelocity = Vector2.zero;
        } else if (_bodyOverridden) {
            _bodyOverridden = false;
            _rb.bodyType = _savedBodyType;
        }
    }

    public void SnapTo(float x, float y) {
        transform.position = new Vector3(x, y, transform.position.z);
    }

    public void Die(float? direction, byte attackType, byte nailElement) {
        Hm.Die(direction, (AttackTypes)attackType, (NailElements)nailElement, null, true, 1f, false, false);
    }

    public void TakeHit(DamagePacket packet, float multiplier, ushort attackerId) {
        // What HealthManager.Hit checks before damage: dead, or blocking hits from that side
        // (invincible phases, shields). The teammate's copy may not have been invincible yet.
        if (Hm.GetIsDead()) return;
        int side = DirectionUtils.GetCardinalDirection(packet.Direction);
        if (Hm.IsBlockingByDirection(side, (AttackTypes)packet.AttackType, (SpecialTypes)packet.SpecialType)) return;

        var attacker = Players.GetPlayerObject(attackerId);
        var hit = new HitInstance {
            Source = attacker != null ? attacker : gameObject,
            AttackType = (AttackTypes)packet.AttackType,
            NailElement = (NailElements)packet.NailElement,
            DamageDealt = packet.Amount,
            Multiplier = multiplier,
            Direction = packet.Direction,
            MagnitudeMultiplier = packet.MagnitudeMultiplier,
            StunDamage = packet.StunDamage,
            SpecialType = (SpecialTypes)packet.SpecialType,
            DamageScalingLevel = packet.DamageScalingLevel,
            CanWeakHit = packet.CanWeakHit,
            CriticalHit = packet.CriticalHit,
            NonLethal = packet.NonLethal,
            IsUsingNeedleDamageMult = packet.IsUsingNeedleDamageMult,
            IsFirstHit = true,
            IsHeroDamage = false
        };
        Hm.TakeDamage(hit);
    }

    #endregion

    #region Unity lifecycle

    private void OnEnable() {
        Core?.OnEnabled();
    }

    private void OnDisable() {
        Core?.OnDisabled();
    }

    private void OnDestroy() {
        EnemyRegistry.Unregister(this);
    }

    private void Update() {
        if (Core == null || Hm == null) return;
        Core.Update();
    }

    private void LateUpdate() {
        if (Core == null || !Core.FollowsRemotePose) {
            _flags.Reset();
            return;
        }
        ApplyRemoteTransform();
    }

    #endregion

    #region Remote movement

    private void ApplyRemoteTransform() {
        float now = Time.unscaledTime;
        var pose = Core.RemotePose;
        var t = transform;
        Vector3 current = t.position;
        // No guessing ahead along the owner's velocity: that overshoots into floors and walls at
        // landings and impacts. The copy glides to the owner's latest position instead.
        Vector2 target = new Vector2(pose.X, pose.Y);
        Vector2 from = current;
        Vector2 next = Core.SnapNext || (target - from).sqrMagnitude > 36f
            ? target
            : Vector2.Lerp(from, target, 1f - Mathf.Exp(-18f * Time.deltaTime));
        Core.SnapNext = false;

        t.position = new Vector3(next.x, next.y, current.z);
        if (_rb != null) {
            if (_rb.bodyType != RigidbodyType2D.Kinematic) {
                // The mirrored FSM changed the body type: remember it for when we stop being a puppet.
                _savedBodyType = _rb.bodyType;
                _bodyOverridden = true;
                _rb.bodyType = RigidbodyType2D.Kinematic;
            }
            _rb.position = next;
            _rb.linearVelocity = Vector2.zero;
            _rb.angularVelocity = 0f;
        }

        var scale = t.localScale;
        if (pose.ScaleX != 0f && !Mathf.Approximately(scale.x, pose.ScaleX)) {
            t.localScale = new Vector3(pose.ScaleX, scale.y, scale.z);
        }

        var euler = t.eulerAngles;
        if (Mathf.Abs(Mathf.DeltaAngle(euler.z, pose.Rotation)) > 0.5f) {
            t.rotation = Quaternion.Euler(euler.x, euler.y, pose.Rotation);
        }

        CorrectAnimation(now, pose.ClipHash);
        CorrectVisibility(now, pose);
    }

    /// <summary>Shows/hides the sprite and turns the hitbox on/off like the owner's, if a missed state left them different.</summary>
    private void CorrectVisibility(float now, in EnemyPose pose) {
        if (_renderer != null && _flags.FixVisible(_renderer.enabled, pose.Visible, now)) {
            _renderer.enabled = pose.Visible;
        }
        if (_collider != null && _flags.FixSolid(_collider.enabled, pose.Solid, now)) {
            _collider.enabled = pose.Solid;
        }
    }

    /// <summary>Plays the owner's animation if ours stays different for a moment (e.g. clips chosen by C# code).</summary>
    private void CorrectAnimation(float now, int remoteClip) {
        if (_animator == null || remoteClip == 0) return;
        if (CurrentClipHash() == remoteClip) {
            _clipMismatchSince = -1f;
            return;
        }
        if (_clipMismatchSince < 0f) {
            _clipMismatchSince = now;
            return;
        }
        if (now - _clipMismatchSince < 0.35f) return;
        _clipMismatchSince = -1f;
        var clip = FindClip(remoteClip);
        if (clip != null) _animator.Play(clip);
    }

    private int CurrentClipHash() {
        if (_animator == null) return 0;
        var clip = _animator.CurrentClip;
        return clip != null ? Fnv1a.HashInt(clip.name) : 0;
    }

    private tk2dSpriteAnimationClip? FindClip(int hash) {
        if (_animator == null || _animator.Library == null) return null;
        if (_clipsByHash == null) {
            _clipsByHash = new Dictionary<int, tk2dSpriteAnimationClip>();
            var clips = _animator.Library.clips;
            if (clips != null) {
                foreach (var clip in clips) {
                    if (clip != null && !string.IsNullOrEmpty(clip.name)) _clipsByHash[Fnv1a.HashInt(clip.name)] = clip;
                }
            }
        }
        return _clipsByHash.TryGetValue(hash, out var found) ? found : null;
    }

    #endregion
}

/// <summary>A PlayMaker FSM seen through <see cref="IFsmHandle"/>.</summary>
internal sealed class PlayMakerFsmHandle : IFsmHandle {
    public readonly PlayMakerFSM Fsm;

    public PlayMakerFsmHandle(PlayMakerFSM fsm) {
        Fsm = fsm;
    }

    public string Name => Fsm != null ? Fsm.FsmName : "?";

    public bool IsReady => Fsm != null && Fsm.gameObject.activeInHierarchy && Fsm.Fsm != null && Fsm.Fsm.Started;

    public string ActiveState => Fsm != null && Fsm.Fsm != null ? Fsm.Fsm.ActiveStateName : string.Empty;

    // FsmState.finished is private in the game.
    private static readonly AccessTools.FieldRef<FsmState, bool> FinishedField = AccessTools.FieldRefAccess<FsmState, bool>("finished");

    public bool StateFinished {
        get {
            var state = Fsm != null && Fsm.Fsm != null ? Fsm.Fsm.ActiveState : null;
            return state != null && FinishedField(state) && state.HasFinishedTransition();
        }
    }

    public bool HasState(string state) => Fsm != null && Fsm.Fsm != null && Fsm.Fsm.HasState(state);

    public void EnterMirroredState(string state) => FsmGate.Apply(Fsm.Fsm, state);

    public void SendEvent(string eventName) => Fsm.SendEvent(eventName);
}
