using System;
using EnemySyncRevamped.Protocol;

namespace EnemySyncRevamped.Core.Client;

/// <summary>The local hero, as the cocoon logic sees it.</summary>
public interface IHeroBody {
    bool Exists { get; }
    bool Dead { get; }
    bool OnGround { get; }

    /// <summary>Standing on normal ground (not in a hazard, respawning or changing rooms).</summary>
    bool OnSafeGround { get; }

    /// <summary>The game would ignore damage right now (invulnerability frames, parry, no-damage mode).</summary>
    bool Protected { get; }

    int Health { get; }
    int BlueHealth { get; }
    int MaxHealth { get; }
    bool AcceptingInput { get; }
    float X { get; }
    float Y { get; }

    void RelinquishControl();
    void RegainControl();

    /// <summary>The game's own heal (updates the health display).</summary>
    void AddHealth(int amount);

    /// <summary>The game's own health loss (updates the health display).</summary>
    void TakeHealth(int amount);

    void Teleport(float x, float y);

    /// <summary>Physics off (true) or back on (false).</summary>
    void SetFrozen(bool frozen);

    /// <summary>Keeps a frozen hero exactly here (called every late update).</summary>
    void HoldAt(float x, float y);

    void SetSpriteHidden(bool hidden);
    void ShowCocoon();
    void RemoveCocoon(bool burst);
    void CocoonStruck(float direction, float healthFraction);
    void PlayStrikeFeedback(float direction);
    void PlayBreakFeedback();

    /// <summary>Normal death through the game's damage code.</summary>
    void Kill();

    /// <summary>Starts the death sequence directly (when the normal death did not happen).</summary>
    void ForceDeath();

    bool TryGetHazardRespawn(out float x, out float y);
}

public interface ICocoonHost {
    double Now { get; }
    bool Active { get; }
    SyncSettings Settings { get; }

    /// <summary>Teammates in the room who are standing (not downed or dead).</summary>
    int OtherStandingPlayers { get; }

    float GiveUpHoldSeconds { get; }
    bool GiveUpPressed { get; }
    void SendStatus(CocoonStatus status, ushort hp, ushort maxHp, uint seq);
    void ReleaseAllOwnedEnemies();
    void Log(string message);
}

/// <summary>
/// The local player's downed state.
///
/// A lethal hit is cancelled before any health is lost (so the health display always shows the
/// real health), the hero is frozen in a cocoon, and teammates strike the cocoon to revive.
/// On revive, health is set with the game's own heal/damage functions so the display and the
/// low-health effect match. If nobody is left standing, or the player holds the give-up key,
/// the hero dies normally.
/// </summary>
public sealed class CocoonCore {
    private enum Phase {
        None,
        Pending,
        Settling,
        Locked
    }

    public const float SettleTimeout = 1.5f;
    public const float ReviveInvulnerability = 2f;
    public const float KillFallbackDelay = 0.75f;
    public const float KillGiveUpDelay = 6f;

    private readonly ICocoonHost _host;
    private readonly IHeroBody _hero;
    private readonly CocoonHealth _health = new();
    private readonly TeamWipeDetector _teamWipe = new(1f);
    private HoldTimer _giveUp = new(1.5f);

    private Phase _phase = Phase.None;
    private double _settleStart;
    private float _lockX, _lockY;
    private float _safeX, _safeY;
    private bool _hasSafeGround;
    private bool _allowRegainControl;
    private double _reviveInvulnerableUntil = -100;
    private bool _killInProgress;
    private double _killStartedAt;
    private bool _killFallbackUsed;
    private bool _deathReported;
    private bool _enterInHazard;
    private bool _spriteHidden;

    public CocoonCore(ICocoonHost host, IHeroBody hero) {
        _host = host;
        _hero = hero;
    }

    public bool IsDown => _phase != Phase.None;
    public bool IsCocooned => _phase == Phase.Settling || _phase == Phase.Locked;
    public bool IsLocked => _phase == Phase.Locked;
    public bool KillInProgress => _killInProgress;
    public int CurrentHp => _health.Current;
    public int MaxHp => _health.Max;
    public float GiveUpProgress => _giveUp.Progress;

    /// <summary>The game's RegainControl is refused while cocooned, except for our own revive.</summary>
    public bool BlocksRegainControl => IsCocooned && !_allowRegainControl;

    #region Hooks

    /// <summary>The game is about to take health from the hero. True = cancel it.</summary>
    public bool InterceptHealthLoss(int amount) {
        if (!_host.Active || _killInProgress) return false;
        if (IsDown) return true;
        if (!_hero.Exists || _hero.Dead) return false;
        if (!CocoonRules.IsLethal(_hero.Health, _hero.BlueHealth, amount)) return false;
        if (!CocoonRules.ShouldCocoon(_host.Settings.CocoonEnabled, _host.OtherStandingPlayers)) return false;

        // Entered at the end of the frame, after the game finishes processing this hit.
        _phase = Phase.Pending;
        _enterInHazard = false;
        return true;
    }

    /// <summary>The hero is about to be damaged. True = ignore the damage completely.</summary>
    public bool BlockHeroDamage(bool terrainHazard, int damageAmount) {
        if (!_host.Active || _killInProgress) return false;
        if (_phase == Phase.Pending) return true;
        if (IsCocooned) {
            if (terrainHazard) MoveToSafety();
            return true;
        }
        if (_host.Now < _reviveInvulnerableUntil && !terrainHazard) return true;

        // Catch a lethal hit before the game processes it at all (in case it decides death before
        // taking health). Health loss is still guarded too, for damage changed by the game on the way.
        if (!_hero.Exists || _hero.Dead) return false;
        // Respect the game's own protection: a hit the game would ignore must not down the player.
        if (_hero.Protected) return false;
        if (!CocoonRules.IsLethal(_hero.Health, _hero.BlueHealth, damageAmount)) return false;
        if (!CocoonRules.ShouldCocoon(_host.Settings.CocoonEnabled, _host.OtherStandingPlayers)) return false;
        _phase = Phase.Pending;
        _enterInHazard = terrainHazard;
        return true;
    }

    /// <summary>A teammate's strike reached us.</summary>
    public void OnStrike(CocoonHitPacket packet) {
        if (!IsCocooned) return;
        bool broke = _health.ApplyStrike(packet.Damage);
        _hero.CocoonStruck(packet.Direction, _health.Fraction);
        _hero.PlayStrikeFeedback(packet.Direction);
        if (broke) Revive();
        else SendStatus(CocoonStatus.Cocooned);
    }

    #endregion

    #region Frame updates

    public void Update(float deltaTime) {
        double now = _host.Now;
        if (_killInProgress) UpdateKill(now);
        if (!_host.Active || !_hero.Exists) return;

        ReportDeathStatus();

        if (_phase == Phase.None) {
            if (_hero.OnSafeGround) {
                _safeX = _hero.X;
                _safeY = _hero.Y;
                _hasSafeGround = true;
            }
            return;
        }
        if (_phase == Phase.Pending) return;

        if (_hero.Dead) {
            ForceReset("hero died", regainControl: false);
            return;
        }

        if (_hero.AcceptingInput) _hero.RelinquishControl();
        if (_spriteHidden) _hero.SetSpriteHidden(true);

        if (_phase == Phase.Settling && (_hero.OnGround || now - _settleStart > SettleTimeout)) {
            if (!_hero.OnGround && _hasSafeGround) _hero.Teleport(_safeX, _safeY);
            Lock();
        }

        if (_giveUp.Update(_host.GiveUpPressed, deltaTime)) {
            Kill("gave up");
            return;
        }
        if (_teamWipe.Update(true, _host.OtherStandingPlayers, now)) {
            Kill("everyone in the room is down");
        }
    }

    public void LateUpdate() {
        if (!_hero.Exists) return;
        if (_phase == Phase.Pending) {
            Enter();
            return;
        }
        if (_phase == Phase.Locked) _hero.HoldAt(_lockX, _lockY);
    }

    private void ReportDeathStatus() {
        bool dead = _hero.Dead;
        if (dead == _deathReported) return;
        _deathReported = dead;
        SendStatus(dead ? CocoonStatus.Dead : CocoonStatus.Standing);
    }

    #endregion

    #region Enter, revive, exit

    private void Enter() {
        if (_hero.Dead) {
            _phase = Phase.None;
            return;
        }

        _health.Reset(_host.Settings.CocoonHealth);
        _teamWipe.Reset();
        _giveUp = new HoldTimer(Math.Max(0.2f, _host.GiveUpHoldSeconds));
        _settleStart = _host.Now;
        _phase = Phase.Settling;

        // An enemy we simulate would keep chasing a hero who cannot fight: hand them over.
        _host.ReleaseAllOwnedEnemies();

        _hero.RelinquishControl();
        _hero.SetSpriteHidden(true);
        _spriteHidden = true;
        _hero.ShowCocoon();
        if (_enterInHazard) MoveToSafety();
        SendStatus(CocoonStatus.Cocooned);
        _host.Log("Downed: waiting for a teammate to strike the cocoon");
    }

    private void Lock() {
        _phase = Phase.Locked;
        _lockX = _hero.X;
        _lockY = _hero.Y;
        _hero.SetFrozen(true);
    }

    /// <summary>Hazards while downed: move the cocoon to the last safe ground instead of hurting it.</summary>
    private void MoveToSafety() {
        if (_hasSafeGround) {
            _hero.Teleport(_safeX, _safeY);
        } else if (_hero.TryGetHazardRespawn(out float x, out float y)) {
            _hero.Teleport(x, y);
        }
        Lock();
    }

    private void Revive() {
        _hero.RemoveCocoon(burst: true);
        Exit(regainControl: true);
        _hero.PlayBreakFeedback();

        // Set health through the game so the health display and low-health effect match reality.
        int target = CocoonRules.ReviveHealth(_hero.MaxHealth, _host.Settings.ReviveHealth);
        int current = _hero.Health;
        try {
            if (current < target) _hero.AddHealth(target - current);
            else if (current > target) _hero.TakeHealth(current - target);
        } catch (Exception e) {
            _host.Log($"Could not set health on revive: {e.Message}");
        }

        _reviveInvulnerableUntil = _host.Now + ReviveInvulnerability;
        _host.Log($"Revived with {_hero.Health} health");
    }

    /// <summary>
    /// Leaves the downed state without changing health (disconnect, room change, hero died).
    /// Control is only handed back when the game will not do it itself (not during a death or a
    /// room transition).
    /// </summary>
    public void ForceReset(string reason, bool regainControl) {
        if (_phase == Phase.None) return;
        _host.Log($"Cocoon cleared: {reason}");
        _hero.RemoveCocoon(burst: false);
        Exit(regainControl && _hero.Exists);
    }

    private void Exit(bool regainControl) {
        _phase = Phase.None;
        _teamWipe.Reset();
        _giveUp.Reset();

        if (_hero.Exists) {
            if (_spriteHidden) _hero.SetSpriteHidden(false);
            _hero.SetFrozen(false);
            if (regainControl) {
                _allowRegainControl = true;
                try {
                    _hero.RegainControl();
                } catch (Exception e) {
                    _host.Log($"Could not give control back: {e.Message}");
                } finally {
                    _allowRegainControl = false;
                }
            }
        }
        _spriteHidden = false;
        SendStatus(CocoonStatus.Standing);
    }

    #endregion

    #region Giving up and team wipe

    /// <summary>Real death through the game's own damage, so it plays exactly like dying alone.</summary>
    private void Kill(string reason) {
        _host.Log($"Dying: {reason}");
        _hero.RemoveCocoon(burst: false);
        Exit(regainControl: true);

        _killInProgress = true;
        _killStartedAt = _host.Now;
        _killFallbackUsed = false;
        try {
            _hero.Kill();
        } catch (Exception e) {
            _host.Log($"Normal death failed, using fallback: {e.Message}");
        }
    }

    private void UpdateKill(double now) {
        if (!_hero.Exists || _hero.Dead || now - _killStartedAt > KillGiveUpDelay) {
            _killInProgress = false;
            return;
        }
        if (_killFallbackUsed || now - _killStartedAt < KillFallbackDelay) return;

        // The hit did not land (e.g. invulnerability frames): start the death sequence directly.
        _killFallbackUsed = true;
        try {
            _hero.ForceDeath();
        } catch (Exception e) {
            _host.Log($"Could not kill the hero: {e.Message}");
            _killInProgress = false;
        }
    }

    #endregion

    private uint _statusSeq;

    private void SendStatus(CocoonStatus status) {
        if (!_host.Active) return;
        // Numbered, so the server can ignore an older status that arrives after a newer one.
        _host.SendStatus(status,
            (ushort)Math.Max(0, Math.Min(ushort.MaxValue, _health.Current)),
            (ushort)Math.Max(0, Math.Min(ushort.MaxValue, _health.Max)),
            ++_statusSeq);
    }
}

/// <summary>
/// Teammates' cocoon status as reported by the server. Updates are numbered by the server;
/// older numbers are late duplicates and ignored.
/// </summary>
public sealed class CocoonStatusTracker {
    public enum Change {
        Ignored,
        StoodUp,
        Downed,
        Struck,
        Updated
    }

    private readonly System.Collections.Generic.Dictionary<ushort, (CocoonStatus Status, ushort Hp, ushort MaxHp)> _states = new();
    private readonly System.Collections.Generic.Dictionary<ushort, uint> _lastSeq = new();

    public Change Apply(CocoonStatePacket packet, ushort localId) {
        ushort id = packet.PlayerId;
        if (id == localId || id == ProtocolInfo.NoPlayer) return Change.Ignored;
        // The same number again is allowed: the server resends a teammate's current status when we
        // re-enter their room, and applying it twice is harmless.
        if (_lastSeq.TryGetValue(id, out uint last) && packet.Seq < last) return Change.Ignored;
        _lastSeq[id] = packet.Seq;

        bool had = _states.TryGetValue(id, out var previous);
        if (packet.Status == CocoonStatus.Standing) {
            _states.Remove(id);
            return had ? Change.StoodUp : Change.Updated;
        }

        _states[id] = (packet.Status, packet.Hp, packet.MaxHp);
        if (packet.Status != CocoonStatus.Cocooned) return Change.Updated;
        if (!had || previous.Status != CocoonStatus.Cocooned) return Change.Downed;
        return packet.Hp < previous.Hp ? Change.Struck : Change.Updated;
    }

    public CocoonStatus GetStatus(ushort id) => _states.TryGetValue(id, out var s) ? s.Status : CocoonStatus.Standing;

    public bool TryGetCocoon(ushort id, out ushort hp, out ushort maxHp) {
        hp = maxHp = 0;
        if (!_states.TryGetValue(id, out var s) || s.Status != CocoonStatus.Cocooned) return false;
        hp = s.Hp;
        maxHp = s.MaxHp;
        return true;
    }

    public System.Collections.Generic.IEnumerable<ushort> CocoonedPlayers {
        get {
            foreach (var pair in _states) {
                if (pair.Value.Status == CocoonStatus.Cocooned) yield return pair.Key;
            }
        }
    }

    public int CocoonedCount {
        get {
            int count = 0;
            foreach (var pair in _states) {
                if (pair.Value.Status == CocoonStatus.Cocooned) count++;
            }
            return count;
        }
    }

    /// <summary>A teammate left our room or disconnected.</summary>
    public void Forget(ushort id) => _states.Remove(id);

    /// <summary>We changed rooms: the server resends the status of everyone in the new room.</summary>
    public void ClearStates() => _states.Clear();

    /// <summary>Disconnected: the next server may number its updates from scratch.</summary>
    public void ForgetSequences() => _lastSeq.Clear();
}
