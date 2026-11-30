using EnemySyncRevamped.Core.Client;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>
/// The fake game's shared random generator, like UnityEngine.Random: one global sequence that the
/// game's random actions draw from, and that the mod can seed, save and restore.
/// </summary>
public sealed class SimGameRandom : IGameRandom {
    private uint _state;

    public SimGameRandom(uint seed) {
        _state = seed == 0 ? 0x9E3779B9u : seed;
    }

    public object Capture() => _state;

    public void Restore(object state) => _state = (uint)state;

    public void Seed(uint seed) {
        _state = seed == 0 ? 0x9E3779B9u : seed;
        NextUInt();
    }

    public uint NextUInt() {
        uint x = _state;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _state = x;
        return x;
    }

    public double NextDouble() => NextUInt() / 4294967296.0;

    /// <summary>min inclusive, max exclusive.</summary>
    public int Next(int min, int max) => min + (int)(NextUInt() % (uint)(max - min));
}
