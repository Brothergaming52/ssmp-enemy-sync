using System;
using System.Collections.Generic;
using System.Linq;
using EnemySyncRevamped.Core;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>Rooms and helpers shared by the simulated scenarios.</summary>
public static class Scenarios {
    public static IEnumerable<object[]> Networks() {
        yield return new object[] { NetProfile.Lan };
        yield return new object[] { NetProfile.Bad };
    }

    public static RoomTemplate Bench() => new() { Name = "Bellshrine" };

    public static RoomTemplate BossArena(bool summons = false) => new() {
        Name = "Bone_Bell_Arena",
        Enemies = { new EnemySpec { Key = "BellBeast", Kind = EnemyKind.Boss, X = 30, Hp = 240, Summons = summons } }
    };

    public static RoomTemplate MossMotherArena() => new() {
        Name = "Mosstown_Boss",
        Enemies = { new EnemySpec { Key = "MossMother", Kind = EnemyKind.Boss, X = 30, Hp = 480, Slams = true, PoolSize = 3 } }
    };

    public static RoomTemplate HuntersMarch() => new() {
        Name = "Hunters_March",
        Enemies = { new EnemySpec { Key = "BigAnt", Kind = EnemyKind.Grunt, X = 25, Hp = 60 } }
    };

    public static RoomTemplate Gauntlet() {
        var room = new RoomTemplate { Name = "Hunters_Gauntlet", ArenaTriggerX = 15 };
        var waves = new[] { new[] { "w0a", "w0b" }, new[] { "w1a", "w1b", "w1c" }, new[] { "w2a" } };
        float x = 18;
        foreach (var wave in waves) {
            foreach (var key in wave) {
                room.Enemies.Add(new EnemySpec { Key = key, Kind = EnemyKind.WaveGrunt, X = x, Hp = 24 });
                x += 2;
            }
            room.Waves.Add(wave.ToList());
        }
        return room;
    }

    /// <summary>Two connected players (host and friend) standing in the same room.</summary>
    public static (SimWorld World, SimClient Host, SimClient Friend) TwoPlayers(NetProfile network, RoomTemplate room, int seed = 1, bool randomSync = true) {
        var world = new SimWorld(network, seed);
        world.Settings.RandomSync = randomSync;
        var host = world.AddClient(1, "Host", isHost: true);
        var friend = world.AddClient(2, "Friend");
        host.BenchRoom = Bench();
        friend.BenchRoom = Bench();
        host.EnterRoom(room, 0);
        friend.EnterRoom(room, -2);
        world.Run(1.0);
        return (world, host, friend);
    }

    /// <summary>Enough masks to survive a long fight (for scenarios not about dying).</summary>
    public static void Tough(params SimClient[] clients) {
        foreach (var client in clients) client.Hero.SetMaxHealth(80);
    }

    /// <summary>Each hero fights the nearest visible enemy in its own game.</summary>
    public static void FightEverything(params SimClient[] clients) {
        foreach (var client in clients) client.Brain.AutoTarget = true;
    }

    public static string Describe(params SimClient[] clients) {
        return string.Join("\n", clients.Select(c => {
            string enemies = c.Room == null ? "-" : string.Join("; ", c.Room.All.Select(e =>
                $"{e.Spec.Key}[{e.State} hp={e.Hp} x={e.X:F1} active={e.Active} dead={e.Dead} role={e.Core?.Root.Role} owner={e.Core?.Root.OwnerId} epoch={e.Core?.Root.Epoch} deadNet={e.Core?.IsDeadNet}]"));
            return $"{c.Name} (id {c.Sync.LocalId}, room {c.Room?.Name}, active {c.Sync.Active}, hero hp={c.Hero.Health} x={c.Hero.X:F1} dead={c.Hero.Dead} down={c.Cocoon.IsDown})\n" +
                   $"  enemies: {enemies}\n  events=[{string.Join(", ", c.Events)}]\n  log:\n    " + string.Join("\n    ", c.Logs.TakeLast(25));
        }));
    }

    /// <summary>The ID-registered copies of every enemy across clients agree on who owns it.</summary>
    public static ushort OwnerSeenBy(SimClient client, SimEnemy enemy) {
        return enemy.Core?.Root.Role == GroupRole.Owner ? client.Id : enemy.Core?.Root.OwnerId ?? ushort.MaxValue;
    }
}
