using System.Collections.Generic;
using System.Linq;
using EnemySyncRevamped.Protocol;
using EnemySyncRevamped.Server;
using SSMP.Networking.Packet;

namespace EnemySyncRevamped.Tests.Support;

/// <summary>Drives <see cref="EnemySyncServer"/> with a fake clock, fake player positions and a captured outbox.</summary>
public sealed class ServerHarness : IServerOutbox {
    public readonly record struct Sent(PacketId Id, IPacketData Packet, ushort Recipient);

    public readonly List<Sent> Outbox = new();
    public readonly Dictionary<ushort, (float X, float Y)> Positions = new();
    public SyncSettings Settings = new();
    public double Now;

    public EnemySyncServer Server { get; }

    public ServerHarness() {
        Server = new EnemySyncServer(this, () => Now, id => Positions.TryGetValue(id, out var p) ? p : null, () => Settings);
    }

    public void Send<T>(PacketId id, T packet, ushort recipient) where T : IPacketData, new() {
        Outbox.Add(new Sent(id, packet, recipient));
    }

    public void Join(ushort player, string scene, bool isHost = false, (float X, float Y)? position = null) {
        Server.HandleHello(player, new HelloPacket { IsServerHost = isHost });
        if (position.HasValue) Positions[player] = position.Value;
        Server.HandleSceneEnter(player, new SceneEnterPacket { Scene = scene });
    }

    public void Claim(ushort player, uint group, ClaimReason reason = ClaimReason.Proximity, float x = 0, float y = 0) {
        Server.HandleClaim(player, new ClaimPacket { GroupId = group, Reason = reason, X = x, Y = y });
    }

    public IEnumerable<T> SentTo<T>(ushort recipient) where T : IPacketData {
        return Outbox.Where(s => s.Recipient == recipient).Select(s => s.Packet).OfType<T>();
    }

    public IEnumerable<ushort> RecipientsOf(IPacketData packet) {
        return Outbox.Where(s => ReferenceEquals(s.Packet, packet)).Select(s => s.Recipient);
    }

    public void ClearOutbox() => Outbox.Clear();
}
