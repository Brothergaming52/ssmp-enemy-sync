namespace EnemySyncRevamped.Core.Client;

/// <summary>
/// Makes a copy's "shown" and "hittable" state match the owner's when they stay different for a
/// moment. Replayed FSM states normally take care of this; this catches the cases where a state
/// was missed (joining mid-fight, an ownership change) and the enemy would otherwise stay
/// invisible or impossible to hit.
/// </summary>
public sealed class PoseFlagCorrector {
    /// <summary>How long a difference must last before it is corrected (lets the FSM do it first).</summary>
    public const double Delay = 0.3;

    private double _visibleSince = -1;
    private double _solidSince = -1;

    /// <summary>True when the copy's visibility should be set to the owner's now.</summary>
    public bool FixVisible(bool current, bool owner, double now) => Check(ref _visibleSince, current != owner, now);

    /// <summary>True when the copy's hitbox should be set to the owner's now.</summary>
    public bool FixSolid(bool current, bool owner, double now) => Check(ref _solidSince, current != owner, now);

    public void Reset() {
        _visibleSince = -1;
        _solidSince = -1;
    }

    private static bool Check(ref double since, bool mismatch, double now) {
        if (!mismatch) {
            since = -1;
            return false;
        }
        if (since < 0) {
            since = now;
            return false;
        }
        if (now - since < Delay) return false;
        since = -1;
        return true;
    }
}
