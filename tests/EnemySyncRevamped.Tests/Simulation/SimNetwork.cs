using System;
using System.Collections.Generic;
using System.Linq;
using EnemySyncRevamped.Protocol;
using EnemySyncRevamped.Tests.Support;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>Network conditions for a simulation run.</summary>
public sealed class NetProfile {
    public string Name = "";
    public double Latency;
    public double Jitter;

    /// <summary>Chance a reliable packet is lost once and arrives later through a resend.</summary>
    public double ReliableLoss;

    /// <summary>Chance an unreliable packet (positions) is lost for good.</summary>
    public double UnreliableLoss;

    /// <summary>Chance a packet arrives twice.</summary>
    public double Duplicate;

    public static readonly NetProfile Lan = new() { Name = "LAN", Latency = 0.01, Jitter = 0.005 };

    public static readonly NetProfile Bad = new() {
        Name = "Bad", Latency = 0.12, Jitter = 0.09, ReliableLoss = 0.15, UnreliableLoss = 0.25, Duplicate = 0.05
    };

    public override string ToString() => Name;
}

/// <summary>
/// Carries packets between simulated clients and the server. Every packet is serialized and
/// read back (like on the wire), delayed by latency plus random jitter (so packets overtake each
/// other), and may be lost, resent late or duplicated.
/// </summary>
public sealed class SimNetwork {
    public const ushort Server = ushort.MaxValue - 1;

    private sealed class Message {
        public double DeliverAt;
        public long Order;
        public ushort From;
        public ushort To;
        public PacketId Id;
        public byte[] Bytes = Array.Empty<byte>();
    }

    private static readonly Dictionary<PacketId, Type> Types = Enum.GetValues(typeof(PacketId)).Cast<PacketId>()
        .ToDictionary(id => id, id => PacketFactory.CreateCollection(id).GetType().GetGenericArguments()[0]);

    private readonly Random _random;
    private readonly List<Message> _inFlight = new();
    private long _order;

    public NetProfile Profile { get; }
    public int Sent { get; private set; }
    public int Dropped { get; private set; }

    public SimNetwork(NetProfile profile, int seed) {
        Profile = profile;
        _random = new Random(seed);
    }

    private readonly Dictionary<ushort, double> _stalledUntil = new();

    /// <summary>A lag spike: everything this player sends arrives no earlier than <paramref name="until"/>.</summary>
    public void Stall(ushort player, double until) => _stalledUntil[player] = until;

    public void Send(ushort from, ushort to, PacketId id, IPacketData packet, double now) {
        Sent++;
        double stalledUntil = _stalledUntil.TryGetValue(from, out double s) ? s : 0;
        var bytes = Serialize(packet);
        if (!packet.IsReliable && _random.NextDouble() < Profile.UnreliableLoss) {
            Dropped++;
            return;
        }

        double delay = Profile.Latency + _random.NextDouble() * Profile.Jitter;
        if (packet.IsReliable && _random.NextDouble() < Profile.ReliableLoss) {
            // Lost, noticed by acks and resent: arrives a couple of round trips later.
            delay += Profile.Latency * 3 + 0.05;
        }
        Enqueue(from, to, id, bytes, Math.Max(now + delay, stalledUntil));

        if (_random.NextDouble() < Profile.Duplicate) {
            Enqueue(from, to, id, bytes, now + delay + _random.NextDouble() * 0.2);
        }
    }

    private void Enqueue(ushort from, ushort to, PacketId id, byte[] bytes, double at) {
        _inFlight.Add(new Message { DeliverAt = at, Order = _order++, From = from, To = to, Id = id, Bytes = bytes });
    }

    /// <summary>Removes and returns the packets due by <paramref name="now"/>, in arrival order.</summary>
    public List<(ushort From, ushort To, PacketId Id, IPacketData Packet)> TakeDue(double now) {
        var due = _inFlight.Where(m => m.DeliverAt <= now).OrderBy(m => m.DeliverAt).ThenBy(m => m.Order).ToList();
        if (due.Count == 0) return new();
        _inFlight.RemoveAll(m => m.DeliverAt <= now);
        return due.Select(m => (m.From, m.To, m.Id, Deserialize(m.Id, m.Bytes))).ToList();
    }

    /// <summary>A player dropped: nothing more reaches them, and nothing they sent arrives.</summary>
    public void DropAllFor(ushort player) {
        _inFlight.RemoveAll(m => m.To == player || m.From == player);
    }

    private static byte[] Serialize(IPacketData packet) {
        var wire = new MemoryPacket();
        packet.WriteData(wire);
        return wire.ToArray();
    }

    private static IPacketData Deserialize(PacketId id, byte[] bytes) {
        var packet = (IPacketData)Activator.CreateInstance(Types[id])!;
        var wire = MemoryPacket.From(bytes);
        packet.ReadData(wire);
        return packet;
    }
}
