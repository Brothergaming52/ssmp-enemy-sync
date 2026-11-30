using System;

namespace EnemySyncRevamped.Core;

public static class CocoonRules {
    /// <summary>A lethal hit becomes a cocoon only if a teammate in the room can still revive.</summary>
    public static bool ShouldCocoon(bool enabled, int otherStandingPlayersInRoom) {
        return enabled && otherStandingPlayersInRoom > 0;
    }

    public static bool IsLethal(int health, int blueHealth, int damage) {
        if (damage <= 0) return false;
        return health + Math.Max(0, blueHealth) - damage <= 0;
    }

    /// <summary>Health after a revive, always between 1 and the player's maximum.</summary>
    public static int ReviveHealth(int maxHealth, int configuredReviveHealth) {
        int max = Math.Max(1, maxHealth);
        return Math.Min(max, Math.Max(1, configuredReviveHealth));
    }

    /// <summary>Damage dealt to a cocoon by one strike (at least 1).</summary>
    public static int StrikeDamage(int damageDealt, float multiplier) {
        float m = float.IsNaN(multiplier) || multiplier <= 0f ? 1f : multiplier;
        return Math.Max(1, (int)Math.Round(damageDealt * m));
    }
}

/// <summary>Cocoon health shared by the local cocoon logic and its UI.</summary>
public sealed class CocoonHealth {
    public int Max { get; private set; }
    public int Current { get; private set; }

    public bool IsBroken => Current <= 0;

    public float Fraction => Max <= 0 ? 0f : (float)Current / Max;

    public void Reset(int max) {
        Max = Math.Max(1, max);
        Current = Max;
    }

    /// <summary>Applies a strike. Returns true if this strike broke the cocoon.</summary>
    public bool ApplyStrike(int damage) {
        if (IsBroken || damage <= 0) return false;
        Current = Math.Max(0, Current - damage);
        return IsBroken;
    }
}

/// <summary>
/// Decides when every player in the room is down. Waits a short moment first, because a
/// teammate's status packet can arrive slightly after they actually went down or recovered.
/// </summary>
public sealed class TeamWipeDetector {
    private double _aloneSince = -1;

    public float Debounce { get; }

    public TeamWipeDetector(float debounceSeconds) {
        Debounce = debounceSeconds;
    }

    public bool Update(bool locallyCocooned, int otherStandingPlayers, double now) {
        if (!locallyCocooned || otherStandingPlayers > 0) {
            _aloneSince = -1;
            return false;
        }
        if (_aloneSince < 0) _aloneSince = now;
        return now - _aloneSince >= Debounce;
    }

    public void Reset() => _aloneSince = -1;
}

/// <summary>Tracks how long the "give up" key has been held.</summary>
public sealed class HoldTimer {
    public float Required { get; }
    public float Held { get; private set; }

    public float Progress => Required <= 0 ? 1f : Math.Min(1f, Held / Required);

    public HoldTimer(float requiredSeconds) {
        Required = requiredSeconds;
    }

    /// <summary>Returns true once, at the moment the hold completes.</summary>
    public bool Update(bool pressed, float deltaTime) {
        if (!pressed) {
            Held = 0;
            return false;
        }
        bool wasComplete = Held >= Required;
        Held += Math.Max(0f, deltaTime);
        return !wasComplete && Held >= Required;
    }

    public void Reset() => Held = 0;
}
