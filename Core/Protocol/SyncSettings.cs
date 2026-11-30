using SSMP.Networking.Packet;

namespace EnemySyncRevamped.Protocol;

/// <summary>
/// Gameplay settings decided by the host (server) and sent to every client on join,
/// so all players use the same rules.
/// </summary>
public sealed class SyncSettings {
    /// <summary>
    /// Extra enemy health for each additional player in the room, as a fraction.
    /// 1.0 means two players face enemies with twice the health (each hit does half damage).
    /// 0 disables scaling.
    /// </summary>
    public float ExtraEnemyHealthPerPlayer = 1f;

    /// <summary>When false, players die normally instead of becoming a cocoon.</summary>
    public bool CocoonEnabled = true;

    /// <summary>Damage a cocoon must take from teammates before the player is revived.</summary>
    public ushort CocoonHealth = 25;

    /// <summary>Masks the player has after being revived from a cocoon.</summary>
    public byte ReviveHealth = 1;

    /// <summary>Large enemies (bosses) periodically switch which player they chase.</summary>
    public bool BossTargetRotation = true;

    /// <summary>
    /// Enemies' random choices (attack picks, positions, how many minions) use the same random
    /// numbers on every player's game. Off: each game rolls its own (the sync still corrects
    /// positions and spawns, just less smoothly).
    /// </summary>
    public bool RandomSync = true;

    public SyncSettings Clone() {
        return (SyncSettings)MemberwiseClone();
    }

    public void Write(IPacket packet) {
        packet.Write(ExtraEnemyHealthPerPlayer);
        packet.Write(CocoonEnabled);
        packet.Write(CocoonHealth);
        packet.Write(ReviveHealth);
        packet.Write(BossTargetRotation);
        packet.Write(RandomSync);
    }

    public void Read(IPacket packet) {
        ExtraEnemyHealthPerPlayer = packet.ReadFloat();
        CocoonEnabled = packet.ReadBool();
        CocoonHealth = packet.ReadUShort();
        ReviveHealth = packet.ReadByte();
        BossTargetRotation = packet.ReadBool();
        RandomSync = packet.ReadBool();
    }
}
