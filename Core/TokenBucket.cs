using System;

namespace EnemySyncRevamped.Core;

/// <summary>Simple rate limiter: allows bursts up to <see cref="Capacity"/>, refilling over time.</summary>
public sealed class TokenBucket {
    public float Capacity { get; }
    public float RefillPerSecond { get; }

    private float _tokens;
    private double _lastTime = double.NaN;

    public TokenBucket(float capacity, float refillPerSecond) {
        Capacity = capacity;
        RefillPerSecond = refillPerSecond;
        _tokens = capacity;
    }

    public bool TryTake(double now) {
        Refill(now);
        if (_tokens < 1f) return false;
        _tokens -= 1f;
        return true;
    }

    private void Refill(double now) {
        if (double.IsNaN(_lastTime)) {
            _lastTime = now;
            return;
        }
        double elapsed = now - _lastTime;
        _lastTime = now;
        if (elapsed <= 0) return;
        _tokens = (float)Math.Min(Capacity, _tokens + elapsed * RefillPerSecond);
    }
}
