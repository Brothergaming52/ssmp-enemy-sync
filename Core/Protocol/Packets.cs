using SSMP.Networking.Packet;

namespace EnemySyncRevamped.Protocol;

/// <summary>Base for packets that SSMP must resend when lost.</summary>
public abstract class ReliablePacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;
    public abstract void WriteData(IPacket packet);
    public abstract void ReadData(IPacket packet);
}

/// <summary>Client -> server, sent right after connecting.</summary>
public sealed class HelloPacket : ReliablePacket {
    public byte ProtocolVersion = ProtocolInfo.Version;

    /// <summary>True when this client runs the server in its own game (the host).</summary>
    public bool IsServerHost;

    public override void WriteData(IPacket packet) {
        packet.Write(ProtocolVersion);
        packet.Write(IsServerHost);
    }

    public override void ReadData(IPacket packet) {
        ProtocolVersion = packet.ReadByte();
        IsServerHost = packet.ReadBool();
    }
}

/// <summary>Server -> client reply to <see cref="HelloPacket"/>.</summary>
public sealed class WelcomePacket : ReliablePacket {
    public ushort PlayerId = ProtocolInfo.NoPlayer;
    public byte ProtocolVersion = ProtocolInfo.Version;
    public SyncSettings Settings = new();

    public override void WriteData(IPacket packet) {
        packet.Write(PlayerId);
        packet.Write(ProtocolVersion);
        Settings.Write(packet);
    }

    public override void ReadData(IPacket packet) {
        PlayerId = packet.ReadUShort();
        ProtocolVersion = packet.ReadByte();
        Settings = new SyncSettings();
        Settings.Read(packet);
    }
}

/// <summary>Client -> server: the client is now in this room. An empty name means "in no room".</summary>
public sealed class SceneEnterPacket : ReliablePacket {
    public string Scene = string.Empty;

    public override void WriteData(IPacket packet) {
        packet.Write(Scene ?? string.Empty);
    }

    public override void ReadData(IPacket packet) {
        Scene = packet.ReadString() ?? string.Empty;
    }
}

/// <summary>
/// Server -> client: who owns (simulates) an enemy group. Epoch increases on every change,
/// so older ownership messages can always be recognised and ignored.
/// </summary>
public sealed class EntityOwnerPacket : ReliablePacket {
    public uint GroupId;
    public ushort OwnerId = ProtocolInfo.NoPlayer;
    public uint Epoch;

    public override void WriteData(IPacket packet) {
        packet.Write(GroupId);
        packet.Write(OwnerId);
        packet.Write(Epoch);
    }

    public override void ReadData(IPacket packet) {
        GroupId = packet.ReadUInt();
        OwnerId = packet.ReadUShort();
        Epoch = packet.ReadUInt();
    }
}

/// <summary>Client -> server: request ownership of an enemy group.</summary>
public sealed class ClaimPacket : ReliablePacket {
    public uint GroupId;
    public ClaimReason Reason;

    /// <summary>Position of the enemy as seen by the claimer (used when the server has none yet).</summary>
    public float X;
    public float Y;

    public override void WriteData(IPacket packet) {
        packet.Write(GroupId);
        packet.Write((byte)Reason);
        packet.Write(X);
        packet.Write(Y);
    }

    public override void ReadData(IPacket packet) {
        GroupId = packet.ReadUInt();
        Reason = (ClaimReason)packet.ReadByte();
        X = packet.ReadFloat();
        Y = packet.ReadFloat();
    }
}

/// <summary>Client -> server: give up ownership of an enemy group.</summary>
public sealed class ReleasePacket : ReliablePacket {
    public uint GroupId;
    public uint Epoch;

    /// <summary>
    /// Give it to another player near it (the owner paused, went down or walked away). False when
    /// the enemy itself is gone for now (inactive): then nobody needs to run it.
    /// </summary>
    public bool HandOver;

    public override void WriteData(IPacket packet) {
        packet.Write(GroupId);
        packet.Write(Epoch);
        packet.Write(HandOver);
    }

    public override void ReadData(IPacket packet) {
        GroupId = packet.ReadUInt();
        Epoch = packet.ReadUInt();
        HandOver = packet.ReadBool();
    }
}

/// <summary>
/// Owner -> everyone (through the server), unreliable and frequent: where an enemy is,
/// which way it faces, its HP and animation. Lost packets are simply replaced by newer ones.
/// </summary>
public sealed class EntityStatePacket : IPacketData {
    public bool IsReliable => false;
    public bool DropReliableDataIfNewerExists => false;

    public uint EntityId;
    public uint GroupId;
    public uint Epoch;
    public byte Life;
    public float X;
    public float Y;
    public float ScaleX = 1f;
    public float Rotation;
    public float VelX;
    public float VelY;
    public int Hp;
    public uint HpSeq;
    public int ClipHash;
    public ushort TargetId = ProtocolInfo.NoPlayer;

    /// <summary>The enemy's sprite is shown (see <see cref="FlagVisible"/>) and its hitbox is on (<see cref="FlagSolid"/>).</summary>
    public byte Flags = FlagVisible | FlagSolid;

    public const byte FlagVisible = 1;
    public const byte FlagSolid = 2;

    public void WriteData(IPacket packet) {
        packet.Write(EntityId);
        packet.Write(GroupId);
        packet.Write(Epoch);
        packet.Write(Life);
        packet.Write(X);
        packet.Write(Y);
        packet.Write(ScaleX);
        packet.Write(Rotation);
        packet.Write(VelX);
        packet.Write(VelY);
        packet.Write(Hp);
        packet.Write(HpSeq);
        packet.Write(ClipHash);
        packet.Write(TargetId);
        packet.Write(Flags);
    }

    public void ReadData(IPacket packet) {
        EntityId = packet.ReadUInt();
        GroupId = packet.ReadUInt();
        Epoch = packet.ReadUInt();
        Life = packet.ReadByte();
        X = packet.ReadFloat();
        Y = packet.ReadFloat();
        ScaleX = packet.ReadFloat();
        Rotation = packet.ReadFloat();
        VelX = packet.ReadFloat();
        VelY = packet.ReadFloat();
        Hp = packet.ReadInt();
        HpSeq = packet.ReadUInt();
        ClipHash = packet.ReadInt();
        TargetId = packet.ReadUShort();
        Flags = packet.ReadByte();
    }
}

/// <summary>
/// Owner -> everyone (through the server): a PlayMaker FSM of the enemy entered a state.
/// Remote copies enter the same state, so attacks, sounds, spawns and death sequences
/// play on every client.
/// </summary>
public sealed class FsmStatePacket : ReliablePacket {
    public uint GroupId;
    public uint Epoch;
    public uint FsmId;
    public uint Seq;

    /// <summary>
    /// True for "this is the current state" snapshots (not a new transition).
    /// Receivers skip it when they are already in that state, so actions are not restarted.
    /// </summary>
    public bool IsRefresh;

    public string StateName = string.Empty;

    /// <summary>
    /// The random seed the owner's game used for this state (0: none). Copies entering the state
    /// use the same one, so the state's random choices (positions, counts, picks) match.
    /// </summary>
    public uint Seed;

    public override void WriteData(IPacket packet) {
        packet.Write(GroupId);
        packet.Write(Epoch);
        packet.Write(FsmId);
        packet.Write(Seq);
        packet.Write(IsRefresh);
        packet.Write(StateName ?? string.Empty);
        packet.Write(Seed);
    }

    public override void ReadData(IPacket packet) {
        GroupId = packet.ReadUInt();
        Epoch = packet.ReadUInt();
        FsmId = packet.ReadUInt();
        Seq = packet.ReadUInt();
        IsRefresh = packet.ReadBool();
        StateName = packet.ReadString() ?? string.Empty;
        Seed = packet.ReadUInt();
    }
}

/// <summary>
/// Non-owner -> owner (through the server): the local hero hit an enemy that someone else simulates.
/// When <see cref="Raw"/> is true, <see cref="Amount"/> is a plain HP loss (damage over time etc.).
/// </summary>
public sealed class DamagePacket : ReliablePacket {
    private const byte FlagCanWeakHit = 1;
    private const byte FlagCriticalHit = 2;
    private const byte FlagNonLethal = 4;
    private const byte FlagNeedleMult = 8;

    public uint EntityId;
    public uint GroupId;

    /// <summary>Filled in by the server; never trusted from the client.</summary>
    public ushort AttackerId = ProtocolInfo.NoPlayer;

    public bool Raw;
    public int Amount;
    public float Multiplier = 1f;
    public float Direction;
    public float MagnitudeMultiplier = 1f;
    public float StunDamage;
    public byte AttackType;
    public byte NailElement;
    public ushort SpecialType;
    public int DamageScalingLevel;
    public bool CanWeakHit;
    public bool CriticalHit;
    public bool NonLethal;
    public bool IsUsingNeedleDamageMult;

    public override void WriteData(IPacket packet) {
        packet.Write(EntityId);
        packet.Write(GroupId);
        packet.Write(AttackerId);
        packet.Write(Raw);
        packet.Write(Amount);
        packet.Write(Multiplier);
        packet.Write(Direction);
        packet.Write(MagnitudeMultiplier);
        packet.Write(StunDamage);
        packet.Write(AttackType);
        packet.Write(NailElement);
        packet.Write(SpecialType);
        packet.Write(DamageScalingLevel);
        byte flags = 0;
        if (CanWeakHit) flags |= FlagCanWeakHit;
        if (CriticalHit) flags |= FlagCriticalHit;
        if (NonLethal) flags |= FlagNonLethal;
        if (IsUsingNeedleDamageMult) flags |= FlagNeedleMult;
        packet.Write(flags);
    }

    public override void ReadData(IPacket packet) {
        EntityId = packet.ReadUInt();
        GroupId = packet.ReadUInt();
        AttackerId = packet.ReadUShort();
        Raw = packet.ReadBool();
        Amount = packet.ReadInt();
        Multiplier = packet.ReadFloat();
        Direction = packet.ReadFloat();
        MagnitudeMultiplier = packet.ReadFloat();
        StunDamage = packet.ReadFloat();
        AttackType = packet.ReadByte();
        NailElement = packet.ReadByte();
        SpecialType = packet.ReadUShort();
        DamageScalingLevel = packet.ReadInt();
        byte flags = packet.ReadByte();
        CanWeakHit = (flags & FlagCanWeakHit) != 0;
        CriticalHit = (flags & FlagCriticalHit) != 0;
        NonLethal = (flags & FlagNonLethal) != 0;
        IsUsingNeedleDamageMult = (flags & FlagNeedleMult) != 0;
    }
}

/// <summary>
/// Owner -> everyone (through the server): the enemy died. Every client then runs the game's
/// own death code, so corpses, drops, journal entries, arena progress and boss rewards happen
/// for every player.
/// </summary>
public sealed class EntityDeathPacket : ReliablePacket {
    public uint EntityId;
    public uint GroupId;

    /// <summary>Which life ended (enemies that revive get a new life number).</summary>
    public byte Life;

    public bool HasDirection;
    public float Direction;
    public byte AttackType;
    public byte NailElement;

    public override void WriteData(IPacket packet) {
        packet.Write(EntityId);
        packet.Write(GroupId);
        packet.Write(Life);
        packet.Write(HasDirection);
        packet.Write(Direction);
        packet.Write(AttackType);
        packet.Write(NailElement);
    }

    public override void ReadData(IPacket packet) {
        EntityId = packet.ReadUInt();
        GroupId = packet.ReadUInt();
        Life = packet.ReadByte();
        HasDirection = packet.ReadBool();
        Direction = packet.ReadFloat();
        AttackType = packet.ReadByte();
        NailElement = packet.ReadByte();
    }
}

/// <summary>Owner -> everyone (through the server), reliable: HP changed.</summary>
public sealed class EntityHpPacket : ReliablePacket {
    public uint EntityId;
    public uint GroupId;
    public uint Epoch;
    public byte Life;
    public int Hp;
    public uint HpSeq;

    public override void WriteData(IPacket packet) {
        packet.Write(EntityId);
        packet.Write(GroupId);
        packet.Write(Epoch);
        packet.Write(Life);
        packet.Write(Hp);
        packet.Write(HpSeq);
    }

    public override void ReadData(IPacket packet) {
        EntityId = packet.ReadUInt();
        GroupId = packet.ReadUInt();
        Epoch = packet.ReadUInt();
        Life = packet.ReadByte();
        Hp = packet.ReadInt();
        HpSeq = packet.ReadUInt();
    }
}

/// <summary>
/// Player cocoon status. Client -> server describes the sender; server -> client describes
/// <see cref="PlayerId"/> and carries a server-assigned <see cref="Seq"/> for ordering.
/// </summary>
public sealed class CocoonStatePacket : ReliablePacket {
    public ushort PlayerId = ProtocolInfo.NoPlayer;
    public CocoonStatus Status;
    public ushort Hp;
    public ushort MaxHp;
    public uint Seq;

    public override void WriteData(IPacket packet) {
        packet.Write(PlayerId);
        packet.Write((byte)Status);
        packet.Write(Hp);
        packet.Write(MaxHp);
        packet.Write(Seq);
    }

    public override void ReadData(IPacket packet) {
        PlayerId = packet.ReadUShort();
        Status = (CocoonStatus)packet.ReadByte();
        Hp = packet.ReadUShort();
        MaxHp = packet.ReadUShort();
        Seq = packet.ReadUInt();
    }
}

/// <summary>
/// Owner of an enemy group -> everyone (through the server): the group spawned an enemy during
/// play, and this was spawn number <see cref="Ordinal"/> of that kind. Lets remote copies give
/// their own copy of the spawn the same ID.
/// </summary>
public sealed class SpawnNoticePacket : ReliablePacket {
    /// <summary>The spawning group (its owner is the only one allowed to announce).</summary>
    public uint GroupId;
    public uint Epoch;
    public uint PrefabHash;
    public uint Ordinal;

    /// <summary>The spawned enemy's own network ID.</summary>
    public uint SpawnId;

    /// <summary>Where it is on the owner's screen (to create it there if a copy is missing).</summary>
    public float X;
    public float Y;
    public byte Flags;

    /// <summary>Sent to a player entering the room: the spawn already exists, create it now.</summary>
    public const byte FlagSnapshot = 1;

    /// <summary>The owner's game removed this spawn without killing it: remove it everywhere.</summary>
    public const byte FlagRemoved = 2;

    /// <summary>
    /// Sent to a player entering the room, one per kind of spawn: <see cref="Ordinal"/> is the highest
    /// number used so far (dead spawns included), so if they ever take the spawner over, their own
    /// numbering continues above it instead of reusing an ID.
    /// </summary>
    public const byte FlagFloor = 4;

    public bool IsSnapshot => (Flags & FlagSnapshot) != 0;
    public bool IsFloor => (Flags & FlagFloor) != 0;
    public bool IsRemoved => (Flags & FlagRemoved) != 0;

    public SpawnNoticePacket Copy() => (SpawnNoticePacket)MemberwiseClone();

    public override void WriteData(IPacket packet) {
        packet.Write(GroupId);
        packet.Write(Epoch);
        packet.Write(PrefabHash);
        packet.Write(Ordinal);
        packet.Write(SpawnId);
        packet.Write(X);
        packet.Write(Y);
        packet.Write(Flags);
    }

    public override void ReadData(IPacket packet) {
        GroupId = packet.ReadUInt();
        Epoch = packet.ReadUInt();
        PrefabHash = packet.ReadUInt();
        Ordinal = packet.ReadUInt();
        SpawnId = packet.ReadUInt();
        X = packet.ReadFloat();
        Y = packet.ReadFloat();
        Flags = packet.ReadByte();
    }
}

/// <summary>A teammate struck a cocooned player. Forwarded only to the cocooned player.</summary>
public sealed class CocoonHitPacket : ReliablePacket {
    public ushort TargetPlayerId = ProtocolInfo.NoPlayer;

    /// <summary>Filled in by the server.</summary>
    public ushort AttackerId = ProtocolInfo.NoPlayer;

    public ushort Damage;
    public float Direction;

    public override void WriteData(IPacket packet) {
        packet.Write(TargetPlayerId);
        packet.Write(AttackerId);
        packet.Write(Damage);
        packet.Write(Direction);
    }

    public override void ReadData(IPacket packet) {
        TargetPlayerId = packet.ReadUShort();
        AttackerId = packet.ReadUShort();
        Damage = packet.ReadUShort();
        Direction = packet.ReadFloat();
    }
}
