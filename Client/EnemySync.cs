using System;
using EnemySyncRevamped.Core.Client;
using EnemySyncRevamped.Protocol;
using SSMP.Networking.Packet;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EnemySyncRevamped.Client;

/// <summary>Unity entry point to the client sync logic (<see cref="EnemySyncClient"/>).</summary>
internal static class EnemySync {
    public static readonly UnityClientHost Host = new();
    public static readonly EnemySyncClient Client = new(Host);

    public static bool Active => Client.Active;
    public static SyncSettings Settings => Client.Settings;

    public static void Init() {
        SceneManager.activeSceneChanged += OnActiveSceneChanged;
    }

    public static void OnConnected() {
        Players.ResetStatuses();
        Client.OnConnected(ServerAddon.IsHostingLocally);
        Log.Info("Connected; waiting for the enemy sync server");
    }

    public static void OnWelcome(WelcomePacket packet) {
        Client.OnWelcome(packet, SceneManager.GetActiveScene().name);
    }

    public static void OnDisconnected() {
        Client.OnDisconnected();
        LocalCocoon.ForceReset("disconnected", regainControl: true);
        RemoteCocoons.ClearAll();
        Players.ForgetStatusSequences();
        BossTargeting.Reset();
        RuntimeSpawns.Reset();
        Log.Info("Disconnected; enemies run locally again");
    }

    private static void OnActiveSceneChanged(Scene from, Scene to) {
        try {
            RemoteCocoons.ClearAll();
            // The game manages control during room transitions; do not hand it back mid-transition.
            LocalCocoon.ForceReset("room changed", regainControl: false);
            RuntimeSpawns.Reset();
            // Before unregistering the old room's spawns: leaving a room must not report them as removed.
            Client.Spawns.Reset();
            EnemyRegistry.UnregisterAllRuntime();
            Client.OnRoomChanged(to.name);
        } catch (Exception e) {
            Log.ErrorOnce("scene-change", e);
        }
    }

    public static void Update() {
        Client.Update();
    }
}

/// <summary>UnityEngine.Random, which PlayMaker's random actions and the game's code use.</summary>
internal sealed class UnityGameRandom : IGameRandom {
    public object Capture() => UnityEngine.Random.state;

    public void Restore(object state) => UnityEngine.Random.state = (UnityEngine.Random.State)state;

    public void Seed(uint seed) => UnityEngine.Random.InitState(unchecked((int)seed));
}

/// <summary>The real game and network as seen by <see cref="EnemySyncClient"/>.</summary>
internal sealed class UnityClientHost : IClientHost {
    public double Now => Time.unscaledTimeAsDouble;

    public bool IsConnected => Net.IsConnected;

    public int RemotePlayersInRoom => Players.RemoteInRoom().Count;

    public bool HeroCanFight => Players.LocalHeroCanFight;

    public bool TryGetHeroPosition(out float x, out float y) {
        var hero = Players.HeroObject;
        x = y = 0;
        if (hero == null) return false;
        var p = hero.transform.position;
        x = p.x;
        y = p.y;
        return true;
    }

    public bool TryGetPlayerPosition(ushort player, out float x, out float y) {
        var obj = Players.GetPlayerObject(player);
        x = y = 0;
        if (obj == null) return false;
        var p = obj.transform.position;
        x = p.x;
        y = p.y;
        return true;
    }

    public CocoonStatus GetPlayerStatus(ushort player) => Players.GetStatus(player);

    public void Send<T>(PacketId id, T packet) where T : IPacketData, new() => Net.Send(id, packet);

    public ISpawnedEnemy? CreateSpawn(uint prefabHash, float x, float y) => RuntimeSpawns.CreateForNetwork(prefabHash, x, y);

    public IGameRandom GameRandom { get; } = new UnityGameRandom();

    public void OnOwnerFrame(EnemyCore root) {
        if (root.Tag is SyncedEnemy enemy) BossTargeting.UpdateOwner(enemy);
    }

    public void OnStopOwning(EnemyCore root) {
        if (root.Tag is SyncedEnemy enemy) BossTargeting.Restore(enemy);
    }

    public void Log(string message) => global::EnemySyncRevamped.Client.Log.Info(message);

    public void Verbose(string message) => global::EnemySyncRevamped.Client.Log.Verbose(message);
}
