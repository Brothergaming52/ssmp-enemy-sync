using System;

namespace EnemySyncRevamped.Core;

/// <summary>Co-op difficulty scaling: more players in the room means each hit does less damage.</summary>
public static class DamageScaling {
    /// <summary>
    /// Multiplier applied to every player hit. With <paramref name="extraHealthPerPlayer"/> = 1
    /// and two players, enemies effectively have double health.
    /// </summary>
    public static float Factor(int playersInRoom, float extraHealthPerPlayer) {
        int players = Math.Max(1, playersInRoom);
        float extra = float.IsNaN(extraHealthPerPlayer) ? 0f : Math.Max(0f, extraHealthPerPlayer);
        return 1f / (1f + extra * (players - 1));
    }
}

/// <summary>
/// Scales plain HP losses (damage over time) while keeping the fractional remainder,
/// so many small ticks add up to the correct total instead of rounding to zero.
/// </summary>
public sealed class ScaledDamageAccumulator {
    private float _carry;

    public int Apply(int amount, float factor) {
        if (amount <= 0) return 0;
        float value = amount * factor + _carry;
        int whole = (int)Math.Floor(value);
        _carry = value - whole;
        return whole;
    }
}
