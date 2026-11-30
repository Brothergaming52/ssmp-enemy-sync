using System.Collections.Generic;
using EnemySyncRevamped.Core.Client;
using EnemySyncRevamped.Protocol;
using SSMP.Api.Client;
using UnityEngine;

namespace EnemySyncRevamped.Client;

/// <summary>Who is where: the local hero, teammates in the same room and their cocoon status.</summary>
internal static class Players {
    private const string ContainerPrefix = "Player Container";

    public static IClientApi? Api;

    /// <summary>Teammates' downed status, as reported by the server.</summary>
    public static readonly CocoonStatusTracker Statuses = new();

    private static readonly List<IClientPlayer> RoomCache = new();
    private static int _roomCacheFrame = -1;

    public static ushort LocalId => EnemySync.Client.LocalId;

    public static HeroController? Hero {
        get {
            var hero = HeroController.instance;
            return hero != null ? hero : null;
        }
    }

    public static GameObject? HeroObject => Hero != null ? Hero.gameObject : null;

    public static bool IsPaused {
        get {
            var gm = GameManager.instance;
            return gm != null && gm.isPaused;
        }
    }

    /// <summary>The local player can engage enemies: alive, not downed and not paused.</summary>
    public static bool LocalHeroCanFight {
        get {
            var hero = Hero;
            if (hero == null || hero.cState == null || hero.cState.dead) return false;
            if (LocalCocoon.IsDown || IsPaused) return false;
            return true;
        }
    }

    /// <summary>Remote players currently in the local room (cached for the frame).</summary>
    public static List<IClientPlayer> RemoteInRoom() {
        if (_roomCacheFrame == Time.frameCount) return RoomCache;
        _roomCacheFrame = Time.frameCount;
        RoomCache.Clear();
        if (Api == null) return RoomCache;
        try {
            foreach (var player in Api.ClientManager.Players) {
                if (player != null && player.Id != LocalId && player.IsInLocalScene) RoomCache.Add(player);
            }
        } catch {
            // The player list can change while SSMP is (dis)connecting.
        }
        return RoomCache;
    }

    public static IClientPlayer? GetRemote(ushort id) {
        foreach (var player in RemoteInRoom()) {
            if (player.Id == id) return player;
        }
        return null;
    }

    /// <summary>The visible object of a player in this room (the hero for the local player).</summary>
    public static GameObject? GetPlayerObject(ushort id) {
        if (id == ProtocolInfo.NoPlayer) return null;
        if (id == LocalId) return HeroObject;
        var obj = GetRemote(id)?.PlayerObject;
        return obj != null && obj.activeInHierarchy ? obj : null;
    }

    public static CocoonStatus GetStatus(ushort id) {
        if (id == LocalId) {
            if (LocalCocoon.IsDown) return CocoonStatus.Cocooned;
            var hero = Hero;
            return hero != null && hero.cState != null && hero.cState.dead ? CocoonStatus.Dead : CocoonStatus.Standing;
        }
        return Statuses.GetStatus(id);
    }

    /// <summary>Teammates in this room who are up and can revive or keep fighting.</summary>
    public static int OtherStandingCount() {
        int count = 0;
        foreach (var player in RemoteInRoom()) {
            if (Statuses.GetStatus(player.Id) == CocoonStatus.Standing) count++;
        }
        return count;
    }

    /// <summary>Players a boss may chase: alive, not downed, visible in this room.</summary>
    public static void FightCandidates(List<ushort> output) {
        output.Clear();
        if (LocalHeroCanFight) output.Add(LocalId);
        foreach (var player in RemoteInRoom()) {
            if (Statuses.GetStatus(player.Id) != CocoonStatus.Standing) continue;
            var obj = player.PlayerObject;
            if (obj != null && obj.activeInHierarchy) output.Add(player.Id);
        }
    }

    /// <summary>True for any part of a remote player's avatar (SSMP "Player Container" hierarchy).</summary>
    public static bool IsRemotePlayerObject(GameObject? obj) {
        if (obj == null) return false;
        var t = obj.transform;
        for (int depth = 0; t != null && depth < 16; depth++, t = t.parent) {
            if (t.name.StartsWith(ContainerPrefix, System.StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>True for the local hero or anything parented under it.</summary>
    public static bool IsLocalHeroObject(GameObject? obj) {
        var hero = HeroObject;
        if (obj == null || hero == null) return false;
        return obj == hero || obj.transform.IsChildOf(hero.transform);
    }

    public static void ResetStatuses() {
        Statuses.ClearStates();
        RoomCache.Clear();
        _roomCacheFrame = -1;
    }

    public static void ForgetStatusSequences() {
        Statuses.ClearStates();
        Statuses.ForgetSequences();
    }
}
