using System;
using System.Diagnostics;
using EnemySyncRevamped.Protocol;
using EnemySyncRevamped.Server;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Networking.Packet;

namespace EnemySyncRevamped;

/// <summary>
/// SSMP server addon. Runs wherever the server runs (inside the host's game when hosting) and
/// hosts <see cref="EnemySyncServer"/>, the single authority for enemy ownership and deaths.
/// </summary>
public class ServerAddon : SSMP.Api.Server.ServerAddon {
    protected override string Name => ClientAddon.AddonName;
    protected override string Version => ClientAddon.AddonVersion;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    private static IServerApi? _serverApi;

    /// <summary>Settings sent to joining players; replaced by the plugin with the host's config.</summary>
    public static Func<SyncSettings> SettingsProvider = () => new SyncSettings();

    /// <summary>True in the game that is currently hosting the server.</summary>
    public static bool IsHostingLocally {
        get {
            try {
                return _serverApi != null && _serverApi.NetServer.IsStarted;
            } catch {
                return false;
            }
        }
    }

    private EnemySyncServer? _server;

    public override void Initialize(IServerApi serverApi) {
        _serverApi = serverApi;
        var sender = serverApi.NetServer.GetNetworkSender<PacketId>(this);
        var clock = Stopwatch.StartNew();

        _server = new EnemySyncServer(
            new Outbox(sender, message => Logger.Warn(message)),
            () => clock.Elapsed.TotalSeconds,
            id => {
                var player = serverApi.ServerManager.GetPlayer(id);
                var position = player?.Position;
                return position == null ? null : ((float X, float Y)?)(position.X, position.Y);
            },
            () => SettingsProvider(),
            message => Logger.Info(message)
        );

        var server = _server;
        var receiver = serverApi.NetServer.GetNetworkReceiver<PacketId>(this, PacketFactory.CreateCollection);
        receiver.RegisterPacketHandler<HelloPacket>(PacketId.Hello, server.HandleHello);
        receiver.RegisterPacketHandler<SceneEnterPacket>(PacketId.SceneEnter, server.HandleSceneEnter);
        receiver.RegisterPacketHandler<ClaimPacket>(PacketId.Claim, server.HandleClaim);
        receiver.RegisterPacketHandler<ReleasePacket>(PacketId.Release, server.HandleRelease);
        receiver.RegisterPacketHandler<EntityStatePacket>(PacketId.EntityState, server.HandleEntityState);
        receiver.RegisterPacketHandler<FsmStatePacket>(PacketId.FsmState, server.HandleFsmState);
        receiver.RegisterPacketHandler<DamagePacket>(PacketId.Damage, server.HandleDamage);
        receiver.RegisterPacketHandler<EntityDeathPacket>(PacketId.EntityDeath, server.HandleDeath);
        receiver.RegisterPacketHandler<EntityHpPacket>(PacketId.EntityHp, server.HandleHp);
        receiver.RegisterPacketHandler<SpawnNoticePacket>(PacketId.SpawnNotice, server.HandleSpawnNotice);
        receiver.RegisterPacketHandler<CocoonStatePacket>(PacketId.CocoonState, server.HandleCocoonState);
        receiver.RegisterPacketHandler<CocoonHitPacket>(PacketId.CocoonHit, server.HandleCocoonHit);

        serverApi.ServerManager.PlayerDisconnectEvent += player => {
            if (player != null) server.HandlePlayerDisconnect(player.Id);
        };
        serverApi.ServerManager.ServerShutdownEvent += server.Reset;

        Logger.Info($"Enemy sync server {ClientAddon.AddonVersion} initialized");
    }

    private sealed class Outbox : IServerOutbox {
        private readonly IServerAddonNetworkSender<PacketId> _sender;
        private readonly Action<string> _warn;

        public Outbox(IServerAddonNetworkSender<PacketId> sender, Action<string> warn) {
            _sender = sender;
            _warn = warn;
        }

        public void Send<T>(PacketId id, T packet, ushort recipient) where T : IPacketData, new() {
            try {
                _sender.SendCollectionData(id, packet, recipient);
            } catch (Exception e) {
                _warn($"[EnemySync] Could not send {id} to player {recipient}: {e.Message}");
            }
        }
    }
}
