using EnemySyncRevamped.Client;
using EnemySyncRevamped.Protocol;
using SSMP.Api.Client;
using UnityEngine;

namespace EnemySyncRevamped;

/// <summary>SSMP client addon: wires SSMP's networking and player events to the enemy sync.</summary>
public class ClientAddon : SSMP.Api.Client.ClientAddon {
    public const string AddonName = "EnemySyncRevamped";
    public const string AddonVersion = "1.0.0";

    protected override string Name => AddonName;
    protected override string Version => AddonVersion;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    private static bool _initialized;

    public override void Initialize(IClientApi clientApi) {
        if (_initialized) return;
        _initialized = true;

        Players.Api = clientApi;

        var sender = clientApi.NetClient.GetNetworkSender<PacketId>(this);
        Net.Init(sender, () => clientApi.NetClient.IsConnected);

        var receiver = clientApi.NetClient.GetNetworkReceiver<PacketId>(this, PacketFactory.CreateCollection);
        receiver.RegisterPacketHandler<WelcomePacket>(PacketId.Welcome, EnemySync.OnWelcome);
        var client = EnemySync.Client;
        receiver.RegisterPacketHandler<EntityOwnerPacket>(PacketId.EntityOwner, client.OnOwner);
        receiver.RegisterPacketHandler<EntityStatePacket>(PacketId.EntityState, client.OnState);
        receiver.RegisterPacketHandler<FsmStatePacket>(PacketId.FsmState, client.OnFsmState);
        receiver.RegisterPacketHandler<DamagePacket>(PacketId.Damage, client.OnDamage);
        receiver.RegisterPacketHandler<EntityDeathPacket>(PacketId.EntityDeath, client.OnDeath);
        receiver.RegisterPacketHandler<EntityHpPacket>(PacketId.EntityHp, client.OnHp);
        receiver.RegisterPacketHandler<SpawnNoticePacket>(PacketId.SpawnNotice, client.OnSpawnNotice);
        receiver.RegisterPacketHandler<CocoonStatePacket>(PacketId.CocoonState, RemoteCocoons.OnState);
        receiver.RegisterPacketHandler<CocoonHitPacket>(PacketId.CocoonHit, LocalCocoon.OnStrike);

        var manager = clientApi.ClientManager;
        manager.ConnectEvent += EnemySync.OnConnected;
        manager.DisconnectEvent += EnemySync.OnDisconnected;
        manager.PlayerLeaveSceneEvent += player => RemoteCocoons.OnPlayerGone(player.Id);
        manager.PlayerDisconnectEvent += player => {
            if (player != null) RemoteCocoons.OnPlayerGone(player.Id);
        };

        EnemyRegistry.Init();
        EnemySync.Init();

        var runner = new GameObject("EnemySync Runner");
        Object.DontDestroyOnLoad(runner);
        runner.AddComponent<SyncRunner>();

        // Scenes loaded before the addon started (normally none).
        for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) {
            EnemyRegistry.RegisterScene(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i));
        }

        Log.Info($"Client addon {AddonVersion} initialized");
    }
}
