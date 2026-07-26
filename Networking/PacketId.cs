namespace EnemySyncing.Networking;

/// <summary>
/// Packet IDs for normal enemy syncing and FOV position syncing.
/// </summary>
public enum EnemySyncPacketId : byte {
    EnemyPosition = 0,
    EnemyAnimation = 1,
    EnemyTarget = 2,
    EnemyTakeDamage = 3,
    EnemyHp = 4,
    EnemyDie = 5,
    RequestPlayerId = 6,
    PlayerIdNotify = 7,
    SpawnProjectile = 8,
    EnemyFsmState = 9,
    EnemyChildStates = 10,
    BossSyncRequest = 11,
    PlayerCocoon = 12,
    CocoonDamage = 13
}
