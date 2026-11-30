using System;
using System.Collections.Generic;
using System.Linq;
using EnemySyncRevamped.Protocol;
using EnemySyncRevamped.Server;
using SSMP.Networking.Packet;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>
/// A simulated multiplayer session: the real <see cref="EnemySyncServer"/>, several clients each
/// running the real client sync logic against a fake game, connected by <see cref="SimNetwork"/>.
/// </summary>
public sealed class SimWorld : IServerOutbox {
    public const double FrameTime = 1.0 / 60.0;

    public double Now { get; private set; }
    public SimNetwork Net { get; }
    public EnemySyncServer Server { get; }
    public SyncSettings Settings { get; } = new();
    public List<SimClient> Clients { get; } = new();
    public Random Random { get; }

    private readonly List<(double At, Action Action)> _scheduled = new();

    public SimWorld(NetProfile profile, int seed = 1) {
        Random = new Random(seed);
        Net = new SimNetwork(profile, seed * 7919 + 17);
        Server = new EnemySyncServer(this, () => Now, PositionOf, () => Settings);
    }

    public SimClient AddClient(ushort id, string name, bool isHost = false) {
        var client = new SimClient(this, id, name);
        Clients.Add(client);
        client.Connect(isHost);
        return client;
    }

    public void Schedule(double delay, Action action) => _scheduled.Add((Now + delay, action));

    public void Disconnect(SimClient client) {
        Net.DropAllFor(client.Id);
        Server.HandlePlayerDisconnect(client.Id);
        client.OnDisconnected();
    }

    public void Step() {
        Now += FrameTime;

        foreach (var (from, to, id, packet) in Net.TakeDue(Now)) {
            if (to == SimNetwork.Server) DeliverToServer(from, id, packet);
            else Clients.FirstOrDefault(c => c.Id == to && c.Connected)?.Receive(id, packet);
        }

        var due = _scheduled.Where(s => s.At <= Now).ToList();
        _scheduled.RemoveAll(s => s.At <= Now);
        foreach (var (_, action) in due) action();

        foreach (var client in Clients) client.Update((float)FrameTime);
        foreach (var client in Clients) client.LateUpdate();
    }

    public void Run(double seconds) {
        double end = Now + seconds;
        while (Now < end) Step();
    }

    /// <summary>Runs until the condition holds; returns false on timeout.</summary>
    public bool RunUntil(Func<bool> condition, double timeout) {
        double end = Now + timeout;
        while (Now < end) {
            if (condition()) return true;
            Step();
        }
        return condition();
    }

    /// <summary>Server -> client.</summary>
    public void Send<T>(PacketId id, T packet, ushort recipient) where T : IPacketData, new() {
        Net.Send(SimNetwork.Server, recipient, id, packet, Now);
    }

    private (float X, float Y)? PositionOf(ushort id) {
        var client = Clients.FirstOrDefault(c => c.Id == id && c.Connected);
        if (client?.Room == null) return null;
        return (client.Hero.X, client.Hero.Y);
    }

    private void DeliverToServer(ushort from, PacketId id, IPacketData packet) {
        switch (id) {
            case PacketId.Hello: Server.HandleHello(from, (HelloPacket)packet); break;
            case PacketId.SceneEnter: Server.HandleSceneEnter(from, (SceneEnterPacket)packet); break;
            case PacketId.Claim: Server.HandleClaim(from, (ClaimPacket)packet); break;
            case PacketId.Release: Server.HandleRelease(from, (ReleasePacket)packet); break;
            case PacketId.EntityState: Server.HandleEntityState(from, (EntityStatePacket)packet); break;
            case PacketId.FsmState: Server.HandleFsmState(from, (FsmStatePacket)packet); break;
            case PacketId.Damage: Server.HandleDamage(from, (DamagePacket)packet); break;
            case PacketId.EntityDeath: Server.HandleDeath(from, (EntityDeathPacket)packet); break;
            case PacketId.EntityHp: Server.HandleHp(from, (EntityHpPacket)packet); break;
            case PacketId.CocoonState: Server.HandleCocoonState(from, (CocoonStatePacket)packet); break;
            case PacketId.CocoonHit: Server.HandleCocoonHit(from, (CocoonHitPacket)packet); break;
            case PacketId.SpawnNotice: Server.HandleSpawnNotice(from, (SpawnNoticePacket)packet); break;
            default: throw new InvalidOperationException($"Server does not expect {id}");
        }
    }
}
