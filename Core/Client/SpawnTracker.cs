using System;
using System.Collections.Generic;
using EnemySyncRevamped.Protocol;

namespace EnemySyncRevamped.Core.Client;

/// <summary>An enemy the game created during play, waiting to get a network ID.</summary>
public interface ISpawnedEnemy {
    /// <summary>Still exists and has not been registered some other way.</summary>
    bool IsValid { get; }

    /// <summary>Registers the enemy (and any enemies nested in it) under this ID.</summary>
    EnemyCore? Register(uint id, string key);

    /// <summary>Removes it from the game without a death (unregistering it first if needed).</summary>
    void Discard();
}

/// <summary>
/// Gives enemies created during play (summons, spawners) the same ID on every client, and makes
/// sure every client has the same ones.
///
/// Remote copies of an enemy replay its owner's moves, so when a boss summons minions, every
/// client's copy usually summons them too. But each game rolls its own random numbers (how many,
/// where) and has its own reasons to fail a spawn (a pre-made set of minions still in use), so the
/// owner of the spawning enemy decides:
///  - The owner announces every spawn (its ID, kind and position). The server keeps the living
///    ones and gives them to players entering the room.
///  - A remote copy pairs each spawn its own game makes with an announcement of the same kind.
///    A spawn nobody announced is an extra and is removed; an announcement this game does not
///    match in time gets the enemy created.
///  - When the owner changes, the new owner announces what it has; spawns this client numbered
///    itself and the new owner does not have are removed.
///  - A spawn the owner's game removes without killing it is removed everywhere.
/// Spawns from scene objects that are not enemies (arena spawners) and from enemies nobody owns
/// are numbered on every client in the order they happen.
/// </summary>
public sealed class SpawnTracker {
    /// <summary>How long a remote copy's own spawn waits for the owner's announcement before being removed.</summary>
    public const double AdoptionWait = 1.5;

    /// <summary>How long an announcement waits for this game to make the spawn itself before creating it.</summary>
    public const double CreateDelay = 1.5;

    /// <summary>How long to keep trying to create an announced spawn.</summary>
    public const double NoticeLifetime = 10.0;

    /// <summary>After losing a spawner, how long the new owner has to announce a spawn this client numbered itself.</summary>
    public const double ConfirmWait = 3.0;

    /// <summary>An owned spawn that stays disabled (not dead) this long was removed by the game.</summary>
    public const double RemovedAfter = 1.0;

    /// <summary>How long a copy made from an announcement leaves claiming it to the announcing owner.</summary>
    public const double AnnouncedClaimHoldoff = 2.0;

    private readonly EnemySyncClient _client;
    private readonly Dictionary<(uint Spawner, uint Prefab), uint> _nextOrdinal = new();
    private readonly List<Notice> _notices = new();
    private readonly List<Pending> _pending = new();
    private readonly List<Tracked> _tracked = new();

    private sealed class Pending {
        public (uint Spawner, uint Prefab) Kind;
        public string Prefab = string.Empty;
        public double Since;
        public ISpawnedEnemy Target = null!;
    }

    private sealed class Notice {
        public SpawnNoticePacket Packet = null!;
        public double ReceivedAt;
        public double CreateAt;
    }

    /// <summary>A spawn registered on this client.</summary>
    private sealed class Tracked {
        public EnemyCore Core = null!;
        public ISpawnedEnemy Handle = null!;
        public (uint Spawner, uint Prefab) Kind;
        public uint Ordinal;
        public string Room = string.Empty;

        /// <summary>Numbered by this client (not taken from an owner's announcement).</summary>
        public bool SelfNumbered;

        /// <summary>Removed unless an announcement confirms it by then (-1: nothing to confirm).</summary>
        public double ConfirmBy = -1;

        public double DisabledSince = -1;
    }

    public SpawnTracker(EnemySyncClient client) {
        _client = client;
    }

    public int PendingCount => _pending.Count;

    public int WaitingAnnouncements => _notices.Count;

    #region Local spawns

    /// <param name="spawnerKey">The spawning group's ID, a stable hash of the spawning scene object, or 0 if unknown.</param>
    /// <param name="spawnerRoot">The spawning enemy group, when an enemy spawned it.</param>
    /// <param name="prefabName">The spawned enemy's name with clone/pool suffixes removed.</param>
    public void OnSpawned(uint spawnerKey, EnemyCore? spawnerRoot, string prefabName, ISpawnedEnemy target) {
        if (!_client.Active) return;
        var kind = (spawnerKey, Fnv1a.Hash(prefabName));

        if (spawnerRoot != null && spawnerRoot.EffectiveRole == GroupRole.Puppet && !spawnerRoot.IsDeadNet) {
            var notice = TakeNotice(kind);
            if (notice != null) {
                Adopt(target, notice.Packet, prefabName);
            } else {
                _pending.Add(new Pending { Kind = kind, Prefab = prefabName, Since = _client.Now, Target = target });
            }
            return;
        }

        bool owner = spawnerRoot != null && spawnerRoot.EffectiveRole == GroupRole.Owner && !spawnerRoot.IsDeadNet;
        RegisterNumbered(target, kind, prefabName, owner ? spawnerRoot : null);
    }

    /// <summary>Gives a spawn the next number of its kind; as the spawner's owner, also announces it.</summary>
    private void RegisterNumbered(ISpawnedEnemy target, (uint Spawner, uint Prefab) kind, string prefab, EnemyCore? ownedSpawner) {
        _nextOrdinal.TryGetValue(kind, out uint ordinal);
        // A number can already be taken (numbering continued after an ownership change): skip it.
        for (int attempt = 0; attempt < 16; attempt++, ordinal++) {
            string key = Key(kind.Spawner, prefab, ordinal);
            uint id = Fnv1a.Hash(key);
            if (_client.Get(id) != null) continue;

            var tracked = Register(target, id, key, kind, ordinal, selfNumbered: true);
            // The owner of the summoner also takes the summon, so both are run by the same player.
            if (tracked != null && ownedSpawner != null) _client.RequestClaim(tracked.Core.Root, ClaimReason.Proximity);
            return;
        }
        _client.Host.Verbose($"No free spawn ID for '{prefab}' from {kind.Spawner}; keeping it local");
    }

    /// <summary>A remote copy's spawn, paired with the owner's announcement.</summary>
    private void Adopt(ISpawnedEnemy target, SpawnNoticePacket notice, string prefab) {
        if (_client.Get(notice.SpawnId) != null) {
            // Already here (created while this game was late making it): this one is extra.
            target.Discard();
            return;
        }
        Register(target, notice.SpawnId, Key(notice.GroupId, prefab, notice.Ordinal),
            (notice.GroupId, notice.PrefabHash), notice.Ordinal, selfNumbered: false);
    }

    private Tracked? Register(ISpawnedEnemy target, uint id, string key, (uint Spawner, uint Prefab) kind, uint ordinal, bool selfNumbered) {
        NoteOrdinal(kind, ordinal);
        var enemy = target.Register(id, key);
        if (enemy == null) return null;
        enemy.IsRuntimeSpawn = true;
        // A spawn taken from an owner's announcement belongs to that owner, who claims it right
        // away: do not race them for it by proximity while their claim is on its way.
        if (!selfNumbered) enemy.Root.NextClaimAllowed = Math.Max(enemy.Root.NextClaimAllowed, _client.Now + AnnouncedClaimHoldoff);
        var tracked = new Tracked {
            Core = enemy, Handle = target, Kind = kind, Ordinal = ordinal, Room = _client.CurrentRoom, SelfNumbered = selfNumbered
        };
        _tracked.Add(tracked);
        _client.Host.Verbose($"Spawned enemy registered as '{key}'");
        _client.ReplayEarlyPackets();

        // As the spawner's owner, every spawn that exists here is announced (including ones made
        // late for an announcement of the previous owner).
        var spawner = _client.Get(kind.Spawner)?.Root;
        if (spawner != null && spawner.EffectiveRole == GroupRole.Owner && !spawner.IsDeadNet) Announce(tracked, spawner);
        return tracked;
    }

    private void Announce(Tracked tracked, EnemyCore spawner) {
        var pose = tracked.Core.Body.Pose;
        _client.Host.Send(PacketId.SpawnNotice, new SpawnNoticePacket {
            GroupId = spawner.Id, Epoch = spawner.Epoch, PrefabHash = tracked.Kind.Prefab, Ordinal = tracked.Ordinal,
            SpawnId = tracked.Core.Id, X = pose.X, Y = pose.Y
        });
    }

    #endregion

    #region Announcements

    public void OnNotice(SpawnNoticePacket packet) {
        if (!_client.Active) return;
        var kind = (packet.GroupId, packet.PrefabHash);
        NoteOrdinal(kind, packet.Ordinal);
        if (packet.IsFloor) return;
        if (packet.IsRemoved) {
            Remove(packet.SpawnId);
            return;
        }

        if (_client.Get(packet.SpawnId) != null) {
            // Already here: the owner confirms it.
            var tracked = _tracked.Find(t => t.Core.Id == packet.SpawnId);
            if (tracked != null) tracked.ConfirmBy = -1;
            return;
        }
        if (_notices.Exists(n => n.Packet.SpawnId == packet.SpawnId)) return;

        // A spawn from the room snapshot already existed before this game's own spawns: it is
        // created as it is, never paired with a new spawn of this game.
        for (int i = 0; i < _pending.Count && !packet.IsSnapshot; i++) {
            var pending = _pending[i];
            if (pending.Kind != kind || !pending.Target.IsValid) continue;
            _pending.RemoveAt(i);
            Adopt(pending.Target, packet, pending.Prefab);
            return;
        }

        double now = _client.Now;
        _notices.Add(new Notice { Packet = packet, ReceivedAt = now, CreateAt = packet.IsSnapshot ? now : now + CreateDelay });
    }

    /// <summary>The waiting announcement of this kind with the lowest number (not from the room snapshot).</summary>
    private Notice? TakeNotice((uint Spawner, uint Prefab) kind) {
        Notice? best = null;
        foreach (var notice in _notices) {
            if (notice.Packet.IsSnapshot) continue;
            if (notice.Packet.GroupId != kind.Spawner || notice.Packet.PrefabHash != kind.Prefab) continue;
            if (best == null || notice.Packet.Ordinal < best.Packet.Ordinal) best = notice;
        }
        if (best != null) _notices.Remove(best);
        return best;
    }

    private void Remove(uint spawnId) {
        _notices.RemoveAll(n => n.Packet.SpawnId == spawnId);
        var tracked = _tracked.Find(t => t.Core.Id == spawnId);
        if (tracked == null || !IsCurrent(tracked) || tracked.Core.IsDeadNet || tracked.Core.Body.IsDead) return;
        _tracked.Remove(tracked);
        _client.Host.Verbose($"'{tracked.Core.Key}' was removed in its owner's game; removing it here");
        tracked.Handle.Discard();
    }

    #endregion

    #region Ownership of the spawner

    /// <summary>This client now owns a group: tell everyone which of its spawns are alive here.</summary>
    public void OnGroupOwned(EnemyCore root) {
        // This game no longer replays the previous owner's moves, so it will not make the spawns
        // it is still waiting for: create them now.
        double now = _client.Now;
        foreach (var notice in _notices) {
            if (notice.Packet.GroupId == root.Id && notice.CreateAt > now) notice.CreateAt = now;
        }

        foreach (var tracked in _tracked) {
            if (tracked.Kind.Spawner != root.Id || !IsCurrent(tracked)) continue;
            tracked.ConfirmBy = -1;
            var core = tracked.Core;
            if (core.IsDeadNet || core.Body.IsDead || !core.Body.IsActive) continue;
            Announce(tracked, root);
        }
    }

    /// <summary>Someone else now owns a group: spawns this client numbered itself must be confirmed by them.</summary>
    public void OnGroupPuppeted(EnemyCore root) {
        double deadline = _client.Now + ConfirmWait;
        foreach (var tracked in _tracked) {
            if (tracked.Kind.Spawner == root.Id && tracked.SelfNumbered) tracked.ConfirmBy = deadline;
        }
    }

    #endregion

    #region Update

    public void Update(double now) {
        CreateAnnouncedSpawns(now);
        ResolvePending(now);
        CheckTracked(now);
    }

    /// <summary>Announced spawns this game did not make in time are created.</summary>
    private void CreateAnnouncedSpawns(double now) {
        for (int i = _notices.Count - 1; i >= 0; i--) {
            var notice = _notices[i];
            var packet = notice.Packet;
            if (_client.Get(packet.SpawnId) != null || now - notice.ReceivedAt > NoticeLifetime) {
                _notices.RemoveAt(i);
                continue;
            }
            if (now < notice.CreateAt) continue;
            // Wait until the room is loaded here (its spawner registered), unless the spawner is gone.
            if (_client.Get(packet.GroupId) == null && now - notice.ReceivedAt < 3) continue;

            var created = _client.Host.CreateSpawn(packet.PrefabHash, packet.X, packet.Y);
            if (created == null) {
                notice.CreateAt = now + 1.0;
                continue;
            }
            _notices.RemoveAt(i);
            var tracked = Register(created, packet.SpawnId, Key(packet.GroupId, "#" + packet.PrefabHash, packet.Ordinal),
                (packet.GroupId, packet.PrefabHash), packet.Ordinal, selfNumbered: false);
            if (tracked == null) {
                created.Discard();
                continue;
            }
            // It skips its own intro: it follows the owner's position and states right away.
            tracked.Core.Root.FollowOwnerNow();
            _client.Host.Verbose($"Created '{tracked.Core.Key}': the owner has it and this game did not spawn it");
        }
    }

    /// <summary>Own spawns of a remote copy that no announcement claimed.</summary>
    private void ResolvePending(double now) {
        for (int i = _pending.Count - 1; i >= 0; i--) {
            var pending = _pending[i];
            if (!pending.Target.IsValid) {
                _pending.RemoveAt(i);
                continue;
            }
            if (now - pending.Since < AdoptionWait) continue;
            _pending.RemoveAt(i);

            // It was made while someone else ran the spawner, and they never announced it. It only
            // stays if this client has taken the spawner over since (then it is ours to announce).
            var spawner = _client.Get(pending.Kind.Spawner)?.Root;
            if (spawner != null && !spawner.IsDeadNet && spawner.EffectiveRole == GroupRole.Owner) {
                RegisterNumbered(pending.Target, pending.Kind, pending.Prefab, spawner);
            } else {
                _client.Host.Verbose($"'{pending.Prefab}' spawned here but not in the owner's game; removing it");
                pending.Target.Discard();
            }
        }
    }

    private void CheckTracked(double now) {
        for (int i = _tracked.Count - 1; i >= 0; i--) {
            var tracked = _tracked[i];
            var core = tracked.Core;
            if (!IsCurrent(tracked)) {
                _tracked.RemoveAt(i);
                continue;
            }
            bool alive = !core.IsDeadNet && !core.Body.IsDead;

            // Numbered here before someone else took the spawner, and they do not have it.
            if (tracked.ConfirmBy >= 0 && now >= tracked.ConfirmBy) {
                tracked.ConfirmBy = -1;
                if (alive) {
                    _tracked.RemoveAt(i);
                    _client.Host.Verbose($"'{core.Key}' is not in the spawner owner's game; removing it");
                    tracked.Handle.Discard();
                    continue;
                }
            }

            // The game removed the spawn without killing it (while the room and its spawner are still
            // here). Reported by whoever runs the spawn, or the spawner: a teammate may take the
            // spawn over moments after this game removed it, and it must still disappear for them.
            var spawner = _client.Get(tracked.Kind.Spawner)?.Root;
            bool decides = core.Root.EffectiveRole == GroupRole.Owner || (spawner != null && spawner.EffectiveRole == GroupRole.Owner);
            bool removed = alive && !core.Body.IsActive && decides
                           && tracked.Room == _client.CurrentRoom && spawner != null && spawner.Body.IsActive;
            if (!removed) {
                tracked.DisabledSince = -1;
                continue;
            }
            if (tracked.DisabledSince < 0) {
                tracked.DisabledSince = now;
                continue;
            }
            if (now - tracked.DisabledSince < RemovedAfter) continue;
            _tracked.RemoveAt(i);
            SendRemoved(tracked, spawner);
            // Unregistered too: if the game uses the object again, that is a new spawn.
            tracked.Handle.Discard();
        }
    }

    /// <summary>
    /// A spawn was unregistered: destroyed by the game, or removed by this tracker. A spawn the game
    /// destroyed while it was alive (many summons are destroyed when they despawn) is a removal the
    /// whole room must see, or players arriving later would get a copy of it. Leaving a room resets
    /// this tracker before its spawns are unregistered, so that reports nothing.
    /// </summary>
    public void OnUnregistered(EnemyCore core) {
        if (!_client.Active) return;
        int index = _tracked.FindIndex(t => ReferenceEquals(t.Core, core));
        if (index < 0) return;
        var tracked = _tracked[index];
        _tracked.RemoveAt(index);
        if (core.IsDeadNet || tracked.Room != _client.CurrentRoom) return;
        var spawner = _client.Get(tracked.Kind.Spawner)?.Root;
        bool decides = core.Root.EffectiveRole == GroupRole.Owner || (spawner != null && spawner.EffectiveRole == GroupRole.Owner);
        if (decides) SendRemoved(tracked, spawner);
    }

    private void SendRemoved(Tracked tracked, EnemyCore? spawner) {
        var core = tracked.Core;
        _client.Host.Send(PacketId.SpawnNotice, new SpawnNoticePacket {
            GroupId = tracked.Kind.Spawner, Epoch = spawner?.Epoch ?? 0, PrefabHash = tracked.Kind.Prefab, Ordinal = tracked.Ordinal,
            SpawnId = core.Id, Flags = SpawnNoticePacket.FlagRemoved
        });
        _client.Host.Verbose($"'{core.Key}' was removed by the game; telling the room");
    }

    #endregion

    /// <summary>New room or connection: numbering starts over.</summary>
    public void Reset() {
        _nextOrdinal.Clear();
        _notices.Clear();
        _pending.Clear();
        _tracked.Clear();
    }

    private bool IsCurrent(Tracked tracked) => ReferenceEquals(_client.Get(tracked.Core.Id), tracked.Core);

    private void NoteOrdinal((uint, uint) kind, uint ordinal) {
        _nextOrdinal.TryGetValue(kind, out uint next);
        if (ordinal + 1 > next) _nextOrdinal[kind] = ordinal + 1;
    }

    private string Key(uint spawner, string prefab, uint ordinal) => $"{_client.CurrentRoom}|spawn|{spawner}|{prefab}|{ordinal}";

    /// <summary>"Crawler(Clone)(Clone) (3)" -> "Crawler": the same on every client.</summary>
    public static string NormalizePrefabName(string name) {
        if (string.IsNullOrEmpty(name)) return string.Empty;
        string clean = name.Replace("(Clone)", string.Empty).Trim();
        int paren = clean.LastIndexOf(" (", StringComparison.Ordinal);
        if (paren > 0 && clean.EndsWith(")", StringComparison.Ordinal)) {
            string inner = clean.Substring(paren + 2, clean.Length - paren - 3);
            if (inner.Length > 0 && IsDigits(inner)) clean = clean.Substring(0, paren).TrimEnd();
        }
        return clean;
    }

    private static bool IsDigits(string text) {
        foreach (char c in text) {
            if (c < '0' || c > '9') return false;
        }
        return true;
    }
}
