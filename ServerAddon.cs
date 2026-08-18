using System;
using System.Collections.Generic;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using EnemySyncing.Networking;

namespace EnemySyncing;

public class ServerAddon : SSMP.Api.Server.ServerAddon {
    public static ServerAddon? Instance { get; private set; }

    protected override string Name => "EnemySyncingAddon";
    protected override string Version => "1.0.1";
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    private IServerApi? _serverApi;
    private IServerAddonNetworkSender<EnemySyncPacketId>? _serverSender;

    private readonly HashSet<string> _knownBosses = new HashSet<string>();
    private readonly Dictionary<string, HashSet<ushort>> _bossSubscriptions = new Dictionary<string, HashSet<ushort>>();
    private readonly Dictionary<string, ushort> _sceneOwners = new Dictionary<string, ushort>();

    public override void Initialize(IServerApi serverApi) {
        Instance = this;
        _serverApi = serverApi;

        var receiver = serverApi.NetServer.GetNetworkReceiver<EnemySyncPacketId>(this, InstantiatePacket);
        _serverSender = serverApi.NetServer.GetNetworkSender<EnemySyncPacketId>(this);

        receiver.RegisterPacketHandler<EnemyPositionPacket>(EnemySyncPacketId.EnemyPosition, (id, p) => ForwardToScene(id, EnemySyncPacketId.EnemyPosition, p));
        receiver.RegisterPacketHandler<EnemyAnimationPacket>(EnemySyncPacketId.EnemyAnimation, (id, p) => ForwardToScene(id, EnemySyncPacketId.EnemyAnimation, p));
        receiver.RegisterPacketHandler<EnemyTargetPacket>(EnemySyncPacketId.EnemyTarget, (id, p) => ForwardToScene(id, EnemySyncPacketId.EnemyTarget, p));
        receiver.RegisterPacketHandler<EnemyTakeDamagePacket>(EnemySyncPacketId.EnemyTakeDamage, (id, p) => ForwardToScene(id, EnemySyncPacketId.EnemyTakeDamage, p));
        receiver.RegisterPacketHandler<EnemyHpPacket>(EnemySyncPacketId.EnemyHp, (id, p) => ForwardToScene(id, EnemySyncPacketId.EnemyHp, p));
        receiver.RegisterPacketHandler<EnemyDiePacket>(EnemySyncPacketId.EnemyDie, (id, p) => ForwardToScene(id, EnemySyncPacketId.EnemyDie, p));
        receiver.RegisterPacketHandler<SpawnProjectilePacket>(EnemySyncPacketId.SpawnProjectile, (id, p) => ForwardToScene(id, EnemySyncPacketId.SpawnProjectile, p));
        receiver.RegisterPacketHandler<EnemyFsmStatePacket>(EnemySyncPacketId.EnemyFsmState, (id, p) => ForwardToScene(id, EnemySyncPacketId.EnemyFsmState, p));
        receiver.RegisterPacketHandler<RequestPlayerIdPacket>(EnemySyncPacketId.RequestPlayerId, HandleRequestPlayerId);
        receiver.RegisterPacketHandler<BossSyncRequestPacket>(EnemySyncPacketId.BossSyncRequest, HandleBossSyncRequest);
        receiver.RegisterPacketHandler<PlayerCocoonPacket>(EnemySyncPacketId.PlayerCocoon, (id, p) => ForwardToScene(id, EnemySyncPacketId.PlayerCocoon, p));
        receiver.RegisterPacketHandler<CocoonDamagePacket>(EnemySyncPacketId.CocoonDamage, (id, p) => ForwardToScene(id, EnemySyncPacketId.CocoonDamage, p));
        receiver.RegisterPacketHandler<VerifyEnemyDieRequestPacket>(EnemySyncPacketId.VerifyEnemyDieRequest, HandleVerifyEnemyDieRequest);

        serverApi.ServerManager.PlayerEnterSceneEvent += OnPlayerEnterScene;
        serverApi.ServerManager.PlayerLeaveSceneEvent += OnPlayerLeaveScene;
    }

    private void OnPlayerEnterScene(IServerPlayer player) {
        if (player == null || string.IsNullOrEmpty(player.CurrentScene)) return;
        UpdateSceneOwner(player.CurrentScene);
    }

    private void OnPlayerLeaveScene(IServerPlayer player) {
        if (player == null || string.IsNullOrEmpty(player.CurrentScene)) return;
        UpdateSceneOwner(player.CurrentScene);
    }

    public ushort GetSceneOwner(string sceneName) {
        if (string.IsNullOrEmpty(sceneName) || _serverApi == null) return ushort.MaxValue;

        var playersInScene = new List<IServerPlayer>();
        foreach (var p in _serverApi.ServerManager.Players) {
            if (p.CurrentScene == sceneName) {
                playersInScene.Add(p);
            }
        }

        if (playersInScene.Count == 0) {
            _sceneOwners.Remove(sceneName);
            return ushort.MaxValue;
        }

        if (_sceneOwners.TryGetValue(sceneName, out var currentOwner)) {
            if (playersInScene.Exists(p => p.Id == currentOwner)) {
                return currentOwner;
            }
        }

        // Scene Owner is strictly defined as the first player in scene (lowest ID among current scene occupants)
        playersInScene.Sort((a, b) => a.Id.CompareTo(b.Id));
        ushort newOwner = playersInScene[0].Id;
        _sceneOwners[sceneName] = newOwner;

        var notifyPacket = new SceneOwnerNotifyPacket { SceneOwnerId = newOwner };
        var recipientIds = playersInScene.ConvertAll(p => p.Id).ToArray();
        _serverSender?.SendSingleData(EnemySyncPacketId.SceneOwnerNotify, notifyPacket, recipientIds);

        Logger.Info($"[EnemySync] Assigned player {newOwner} as Scene Owner for '{sceneName}'");
        return newOwner;
    }

    private void UpdateSceneOwner(string sceneName) {
        GetSceneOwner(sceneName);
    }

    private void HandleVerifyEnemyDieRequest(ushort senderId, VerifyEnemyDieRequestPacket packet) {
        if (_serverApi == null || _serverSender == null) return;
        var senderPlayer = _serverApi.ServerManager.GetPlayer(senderId);
        if (senderPlayer == null) return;

        ushort ownerId = GetSceneOwner(senderPlayer.CurrentScene);
        packet.RequesterPlayerId = senderId;

        if (ownerId != ushort.MaxValue) {
            Logger.Info($"[EnemySync] Forwarding death verification request for '{packet.EnemyName}' from player {senderId} to Scene Owner {ownerId}");
            _serverSender.SendSingleData(EnemySyncPacketId.VerifyEnemyDieRequest, packet, ownerId);
        }
    }

    private void HandleRequestPlayerId(ushort senderId, RequestPlayerIdPacket packet) {
        if (_serverSender == null || _serverApi == null) return;
        var reply = new PlayerIdNotifyPacket { AssignedPlayerId = senderId };
        _serverSender.SendSingleData(EnemySyncPacketId.PlayerIdNotify, reply, senderId);
        Logger.Info($"[EnemySync] Sent player ID notification {senderId} to client");

        var senderPlayer = _serverApi.ServerManager.GetPlayer(senderId);
        if (senderPlayer != null && !string.IsNullOrEmpty(senderPlayer.CurrentScene)) {
            UpdateSceneOwner(senderPlayer.CurrentScene);
        }
    }

    private void HandleBossSyncRequest(ushort senderId, BossSyncRequestPacket packet) {
        if (string.IsNullOrEmpty(packet.EnemyName)) return;

        lock (_knownBosses) {
            _knownBosses.Add(packet.EnemyName);
        }

        lock (_bossSubscriptions) {
            if (packet.Subscribe) {
                if (!_bossSubscriptions.TryGetValue(packet.EnemyName, out var subs)) {
                    subs = new HashSet<ushort>();
                    _bossSubscriptions[packet.EnemyName] = subs;
                }
                subs.Add(senderId);
                Logger.Info($"[EnemySync] Player {senderId} subscribed to boss sync for '{packet.EnemyName}'");
            } else {
                if (_bossSubscriptions.TryGetValue(packet.EnemyName, out var subs)) {
                    subs.Remove(senderId);
                    Logger.Info($"[EnemySync] Player {senderId} unsubscribed from boss sync for '{packet.EnemyName}'");
                }
            }
        }

        ForwardToScene(senderId, EnemySyncPacketId.BossSyncRequest, packet);
    }

    private IPacketData InstantiatePacket(EnemySyncPacketId id) {
        return id switch {
            EnemySyncPacketId.EnemyPosition => new PacketDataCollection<EnemyPositionPacket>(),
            EnemySyncPacketId.EnemyAnimation => new EnemyAnimationPacket(),
            EnemySyncPacketId.EnemyTarget => new EnemyTargetPacket(),
            EnemySyncPacketId.EnemyTakeDamage => new EnemyTakeDamagePacket(),
            EnemySyncPacketId.EnemyHp => new EnemyHpPacket(),
            EnemySyncPacketId.EnemyDie => new EnemyDiePacket(),
            EnemySyncPacketId.SpawnProjectile => new SpawnProjectilePacket(),
            EnemySyncPacketId.RequestPlayerId => new RequestPlayerIdPacket(),
            EnemySyncPacketId.PlayerIdNotify => new PlayerIdNotifyPacket(),
            EnemySyncPacketId.EnemyFsmState => new EnemyFsmStatePacket(),
            EnemySyncPacketId.BossSyncRequest => new BossSyncRequestPacket(),
            EnemySyncPacketId.PlayerCocoon => new PlayerCocoonPacket(),
            EnemySyncPacketId.CocoonDamage => new CocoonDamagePacket(),
            EnemySyncPacketId.SceneOwnerNotify => new SceneOwnerNotifyPacket(),
            EnemySyncPacketId.VerifyEnemyDieRequest => new VerifyEnemyDieRequestPacket(),
            _ => throw new ArgumentException("Unknown packet ID")
        };
    }

    private void ForwardToScene<TPacketData>(ushort senderId, EnemySyncPacketId packetId, TPacketData packet) where TPacketData : IPacketData, new() {
        if (_serverApi == null || _serverSender == null) return;

        var senderPlayer = _serverApi.ServerManager.GetPlayer(senderId);
        if (senderPlayer == null) return;

        string sceneName = senderPlayer.CurrentScene;

        string enemyName = string.Empty;
        var enemyNameProp = packet.GetType().GetProperty("EnemyName");
        if (enemyNameProp != null) {
            enemyName = enemyNameProp.GetValue(packet) as string ?? string.Empty;
        } else {
            var uniqueNameProp = packet.GetType().GetProperty("UniqueName");
            if (uniqueNameProp != null) {
                enemyName = uniqueNameProp.GetValue(packet) as string ?? string.Empty;
            }
        }

        bool isBoss = false;
        if (!string.IsNullOrEmpty(enemyName)) {
            lock (_knownBosses) {
                isBoss = _knownBosses.Contains(enemyName);
            }
        }

        var recipientIds = new List<ushort>();

        foreach (var player in _serverApi.ServerManager.Players) {
            if (player.Id != senderId && player.CurrentScene == sceneName) {
                if (isBoss) {
                    bool isSubscribed = false;
                    lock (_bossSubscriptions) {
                        if (_bossSubscriptions.TryGetValue(enemyName, out var subs)) {
                            isSubscribed = subs.Contains(player.Id);
                        }
                    }
                    if (!isSubscribed) continue;
                }
                recipientIds.Add(player.Id);
            }
        }

        if (recipientIds.Count > 0) {
            if (packetId == EnemySyncPacketId.EnemyPosition) {
                _serverSender.SendCollectionData(packetId, packet, recipientIds.ToArray());
            } else {
                _serverSender.SendSingleData(packetId, packet, recipientIds.ToArray());
            }
        }
    }
}
