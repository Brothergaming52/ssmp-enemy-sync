using EnemySyncRevamped.Protocol;
using SSMP.Networking.Packet;

namespace EnemySyncRevamped.Core.Client;

/// <summary>Where an enemy is and how it looks, as sent by its owner.</summary>
public struct EnemyPose {
    public float X;
    public float Y;
    public float ScaleX;
    public float Rotation;
    public float VelX;
    public float VelY;
    public int ClipHash;

    /// <summary>The sprite is shown.</summary>
    public bool Visible;

    /// <summary>The hitbox is on (it can be hit and can touch the hero).</summary>
    public bool Solid;
}

/// <summary>
/// The game-side enemy (a HealthManager in the real game). The sync logic only talks to the
/// game through this, so it can run against a simulated game in tests.
/// </summary>
public interface IEnemyBody {
    int Hp { get; set; }

    /// <summary>The game's own "is dead" flag.</summary>
    bool IsDead { get; }

    /// <summary>The enemy exists in the world right now (active object).</summary>
    bool IsActive { get; }

    EnemyPose Pose { get; }

    /// <summary>True: physics off, the owner's pose is applied. False: back to normal physics.</summary>
    void SetPuppetPhysics(bool puppet);

    void SnapTo(float x, float y);

    /// <summary>Runs the game's own death code (which passes through <see cref="EnemySyncClient.AllowDie"/>).</summary>
    void Die(float? direction, byte attackType, byte nailElement);

    /// <summary>Runs the game's own damage code with a teammate's hit.</summary>
    void TakeHit(DamagePacket hit, float multiplier, ushort attackerId);
}

/// <summary>A PlayMaker FSM of an enemy.</summary>
public interface IFsmHandle {
    string Name { get; }

    /// <summary>Running and able to enter states.</summary>
    bool IsReady { get; }

    string ActiveState { get; }

    /// <summary>The active state has finished its actions and has a FINISHED exit (raised once, maybe refused).</summary>
    bool StateFinished { get; }

    bool HasState(string state);

    /// <summary>Enters a state the owner entered (allowed through the transition gate).</summary>
    void EnterMirroredState(string state);

    void SendEvent(string eventName);
}

/// <summary>Everything the client sync logic needs from the outside world.</summary>
public interface IClientHost {
    /// <summary>Seconds, not affected by the game pausing.</summary>
    double Now { get; }

    bool IsConnected { get; }

    /// <summary>Teammates currently in the local room.</summary>
    int RemotePlayersInRoom { get; }

    /// <summary>Local hero exists, is alive, not downed and the game is not paused.</summary>
    bool HeroCanFight { get; }

    bool TryGetHeroPosition(out float x, out float y);

    /// <summary>Position of a teammate in the local room.</summary>
    bool TryGetPlayerPosition(ushort player, out float x, out float y);

    CocoonStatus GetPlayerStatus(ushort player);

    void Send<T>(PacketId id, T packet) where T : IPacketData, new();

    /// <summary>The game's shared random generator (seeded around synced FSM states).</summary>
    IGameRandom GameRandom { get; }

    /// <summary>
    /// Makes an enemy of the given kind (hash of its normalized prefab name) at a position, for a
    /// spawn the owner has and this game did not make. Returns null if it cannot be made yet.
    /// </summary>
    ISpawnedEnemy? CreateSpawn(uint prefabHash, float x, float y);

    /// <summary>Every update of a group this client owns (boss target rotation).</summary>
    void OnOwnerFrame(EnemyCore root);

    /// <summary>A group stopped being owned here, or died: undo target redirection.</summary>
    void OnStopOwning(EnemyCore root);

    void Log(string message);

    void Verbose(string message);
}
