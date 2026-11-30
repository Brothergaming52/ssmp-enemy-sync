namespace EnemySyncRevamped.Protocol;

/// <summary>
/// Addon packet IDs. Every packet is sent as a collection (SendCollectionData) so several
/// packets of the same type in one network tick are all delivered. SSMP's SendSingleData
/// keeps only the last packet per ID per tick, which silently dropped deaths, HP updates
/// and FSM transitions in the previous version.
/// </summary>
public enum PacketId : byte {
    Hello = 0,
    Welcome = 1,
    SceneEnter = 2,
    EntityOwner = 3,
    Claim = 4,
    Release = 5,
    EntityState = 6,
    FsmState = 7,
    Damage = 8,
    EntityDeath = 9,
    EntityHp = 10,
    CocoonState = 11,
    CocoonHit = 12,
    SpawnNotice = 13
}

public enum ClaimReason : byte {
    /// <summary>The local hero is close to the enemy.</summary>
    Proximity = 0,
    /// <summary>The local hero hit the enemy.</summary>
    Damage = 1,
    /// <summary>The local game tried to change the enemy's FSM state (e.g. a wake-up trigger).</summary>
    Stimulus = 2,
    /// <summary>The enemy died locally while nobody owned it.</summary>
    Death = 3
}

public enum CocoonStatus : byte {
    Standing = 0,
    Cocooned = 1,
    Dead = 2
}

public static class ProtocolInfo {
    /// <summary>Bump whenever the wire format changes.</summary>
    public const byte Version = 2;

    public const ushort NoPlayer = ushort.MaxValue;
}
