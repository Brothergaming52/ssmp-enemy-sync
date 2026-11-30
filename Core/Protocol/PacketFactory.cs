using System;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;

namespace EnemySyncRevamped.Protocol;

/// <summary>
/// Creates empty receive containers. Because every packet is sent as a collection,
/// the receiver must always read a collection.
/// </summary>
public static class PacketFactory {
    public static IPacketData CreateCollection(PacketId id) {
        return id switch {
            PacketId.Hello => new PacketDataCollection<HelloPacket>(),
            PacketId.Welcome => new PacketDataCollection<WelcomePacket>(),
            PacketId.SceneEnter => new PacketDataCollection<SceneEnterPacket>(),
            PacketId.EntityOwner => new PacketDataCollection<EntityOwnerPacket>(),
            PacketId.Claim => new PacketDataCollection<ClaimPacket>(),
            PacketId.Release => new PacketDataCollection<ReleasePacket>(),
            PacketId.EntityState => new PacketDataCollection<EntityStatePacket>(),
            PacketId.FsmState => new PacketDataCollection<FsmStatePacket>(),
            PacketId.Damage => new PacketDataCollection<DamagePacket>(),
            PacketId.EntityDeath => new PacketDataCollection<EntityDeathPacket>(),
            PacketId.EntityHp => new PacketDataCollection<EntityHpPacket>(),
            PacketId.CocoonState => new PacketDataCollection<CocoonStatePacket>(),
            PacketId.CocoonHit => new PacketDataCollection<CocoonHitPacket>(),
            PacketId.SpawnNotice => new PacketDataCollection<SpawnNoticePacket>(),
            _ => throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown packet ID")
        };
    }
}
