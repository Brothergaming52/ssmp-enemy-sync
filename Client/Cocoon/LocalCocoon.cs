using System;
using System.Collections;
using EnemySyncRevamped.Core.Client;
using EnemySyncRevamped.Protocol;
using GlobalEnums;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EnemySyncRevamped.Client;

/// <summary>Unity entry point to the local player's downed state (<see cref="CocoonCore"/>).</summary>
internal static class LocalCocoon {
    private static readonly UnityHero Hero = new();
    private static readonly CocoonHost Host = new();
    private static readonly CocoonCore Core = new(Host, Hero);

    public static bool IsDown => Core.IsDown;
    public static bool IsCocooned => Core.IsCocooned;
    public static int CurrentHp => Core.CurrentHp;
    public static int MaxHp => Core.MaxHp;
    public static float GiveUpProgress => Core.GiveUpProgress;
    public static bool BlocksRegainControl => Core.BlocksRegainControl;

    public static bool InterceptHealthLoss(int amount) => Core.InterceptHealthLoss(amount);

    public static bool BlockHeroDamage(HazardType hazard, int damageAmount) {
        return Core.BlockHeroDamage(IsTerrainHazard(hazard), damageAmount);
    }

    private static bool IsTerrainHazard(HazardType hazard) {
        return hazard != HazardType.NON_HAZARD && hazard != HazardType.ENEMY && hazard != HazardType.EXPLOSION;
    }

    public static void OnStrike(CocoonHitPacket packet) => Core.OnStrike(packet);

    public static void ForceReset(string reason, bool regainControl) => Core.ForceReset(reason, regainControl);

    public static void Update() => Core.Update(Time.unscaledDeltaTime);

    public static void LateUpdate() => Core.LateUpdate();

    private sealed class CocoonHost : ICocoonHost {
        private bool _legacyInputWorks = true;

        public double Now => Time.unscaledTimeAsDouble;
        public bool Active => EnemySync.Active;
        public SyncSettings Settings => EnemySync.Settings;
        public int OtherStandingPlayers => Players.OtherStandingCount();
        public float GiveUpHoldSeconds => ModConfig.GiveUpHoldSeconds?.Value ?? 1.5f;

        public bool GiveUpPressed {
            get {
                try {
                    var actions = InputHandler.Instance != null ? InputHandler.Instance.inputActions : null;
                    if (actions != null && actions.QuickMap != null && actions.QuickMap.IsPressed) return true;
                } catch {
                    // Input system not ready.
                }
                if (!_legacyInputWorks) return false;
                try {
                    return Input.GetKey(KeyCode.Tab);
                } catch {
                    _legacyInputWorks = false;
                    return false;
                }
            }
        }

        public void SendStatus(CocoonStatus status, ushort hp, ushort maxHp, uint seq) {
            Net.Send(PacketId.CocoonState, new CocoonStatePacket { Status = status, Hp = hp, MaxHp = maxHp, Seq = seq });
        }

        public void ReleaseAllOwnedEnemies() => EnemySync.Client.ReleaseAllOwned();

        public void Log(string message) => global::EnemySyncRevamped.Client.Log.Info(message);
    }

    /// <summary>The real hero (HeroController) as seen by <see cref="CocoonCore"/>.</summary>
    private sealed class UnityHero : IHeroBody {
        private CocoonVisual? _visual;
        private Renderer? _hiddenRenderer;
        private RigidbodyType2D _savedBodyType;
        private bool _frozen;
        private GameObject? _killSource;

        private static HeroController? Hc => Players.Hero;

        public bool Exists => Hc != null;
        public bool Dead => Hc is { } hero && hero.cState != null && hero.cState.dead;
        public bool OnGround => Hc is { } hero && hero.cState != null && hero.cState.onGround;

        public bool OnSafeGround {
            get {
                var state = Hc?.cState;
                return state != null && !state.dead && state.onGround && !state.hazardRespawning
                       && !state.hazardDeath && !state.transitioning;
            }
        }

        public bool Protected => Hc is { } hero && (hero.cState.invulnerable || !hero.CanTakeDamage());
        public int Health => Hc?.playerData.health ?? 0;
        public int BlueHealth => Hc?.playerData.healthBlue ?? 0;
        public int MaxHealth => Hc?.playerData.CurrentMaxHealth ?? 1;
        public bool AcceptingInput => Hc is { } hero && hero.acceptingInput;
        public float X => Hc != null ? Hc.transform.position.x : 0f;
        public float Y => Hc != null ? Hc.transform.position.y : 0f;

        public void RelinquishControl() => Hc?.RelinquishControl();
        public void RegainControl() => Hc?.RegainControl();
        public void AddHealth(int amount) => Hc?.AddHealth(amount);
        public void TakeHealth(int amount) => Hc?.TakeHealth(amount);

        public void Teleport(float x, float y) {
            var hero = Hc;
            if (hero == null) return;
            hero.transform.position = new Vector3(x, y, hero.transform.position.z);
        }

        public void SetFrozen(bool frozen) {
            var body = Hc != null ? Hc.GetComponent<Rigidbody2D>() : null;
            if (body == null) {
                _frozen = false;
                return;
            }
            if (frozen) {
                if (!_frozen) {
                    _savedBodyType = body.bodyType;
                    _frozen = true;
                }
                body.bodyType = RigidbodyType2D.Kinematic;
                body.linearVelocity = Vector2.zero;
                body.angularVelocity = 0f;
            } else if (_frozen) {
                _frozen = false;
                body.bodyType = _savedBodyType;
            }
        }

        public void HoldAt(float x, float y) {
            var hero = Hc;
            if (hero == null) return;
            var position = new Vector3(x, y, hero.transform.position.z);
            hero.transform.position = position;
            var body = hero.GetComponent<Rigidbody2D>();
            if (body != null) {
                body.position = position;
                body.linearVelocity = Vector2.zero;
            }
        }

        /// <summary>
        /// Hides only Hornet's own sprite (on the hero root). Child effects are left alone: hiding
        /// and later re-enabling them could leave a transient effect stuck on screen.
        /// </summary>
        public void SetSpriteHidden(bool hidden) {
            if (hidden) {
                var renderer = Hc != null ? Hc.GetComponent<Renderer>() : null;
                if (renderer == null) return;
                if (renderer.enabled) {
                    renderer.enabled = false;
                    _hiddenRenderer = renderer;
                }
            } else {
                if (_hiddenRenderer != null) _hiddenRenderer.enabled = true;
                _hiddenRenderer = null;
            }
        }

        public void ShowCocoon() {
            var hero = Hc;
            if (hero == null || _visual != null) return;
            _visual = CocoonVisual.Create("EnemySync Local Cocoon", hero.transform, new Vector3(0f, 0.5f, -0.05f), hero.GetComponent<Renderer>());
        }

        public void RemoveCocoon(bool burst) {
            if (_visual == null) return;
            if (burst) _visual.Burst();
            Object.Destroy(_visual.gameObject);
            _visual = null;
        }

        public void CocoonStruck(float direction, float healthFraction) {
            if (_visual == null) return;
            _visual.SetHealth(healthFraction);
            _visual.Punch(1f, direction);
        }

        public void PlayStrikeFeedback(float direction) => CocoonFeedback.Strike(new Vector3(X, Y + 0.5f, 0f), direction);

        public void PlayBreakFeedback() => CocoonFeedback.Break(new Vector3(X, Y + 0.5f, 0f));

        public void Kill() {
            var hero = Hc;
            if (hero == null) return;
            hero.cState.invulnerable = false;
            hero.SetDamageMode(DamageMode.FULL_DAMAGE);
            if (_killSource == null) {
                _killSource = new GameObject("EnemySync Team Defeat");
                Object.DontDestroyOnLoad(_killSource);
            }
            _killSource.transform.position = hero.transform.position;
            hero.TakeDamage(_killSource, CollisionSide.other, 999, HazardType.NON_HAZARD);
        }

        public void ForceDeath() {
            var hero = Hc;
            if (hero == null) return;
            // HeroController.Die is private in the game: call it through reflection.
            var die = AccessTools.Method(typeof(HeroController), "Die", new[] { typeof(bool), typeof(bool) });
            if (die?.Invoke(hero, new object[] { false, false }) is IEnumerator routine) {
                hero.playerData.health = 0;
                hero.StartCoroutine(routine);
            } else {
                throw new InvalidOperationException("the hero's death routine was not found");
            }
        }

        public bool TryGetHazardRespawn(out float x, out float y) {
            x = y = 0;
            try {
                var respawn = Hc?.playerData.GetVector3("hazardRespawnLocation") ?? Vector3.zero;
                if (respawn == Vector3.zero) return false;
                x = respawn.x;
                y = respawn.y;
                return true;
            } catch {
                return false;
            }
        }
    }
}
