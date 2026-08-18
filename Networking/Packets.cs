using SSMP.Networking.Packet;
using Math_Vector2 = SSMP.Math.Vector2;
using Math_Vector3 = SSMP.Math.Vector3;

namespace EnemySyncing.Networking;

public class EnemyPositionPacket : IPacketData {
    public bool IsReliable => false;
    public bool DropReliableDataIfNewerExists => false;

    public string EnemyName { get; set; } = string.Empty;
    public Math_Vector2 Position { get; set; } = Math_Vector2.Zero;
    public float ScaleX { get; set; }
    public bool Active { get; set; }
    public ushort ControllerId { get; set; } = ushort.MaxValue;

    public void WriteData(IPacket packet) {
        packet.Write(EnemyName ?? string.Empty);
        packet.Write(Position);
        packet.Write(ScaleX);
        packet.Write(Active);
        packet.Write(ControllerId);
    }

    public void ReadData(IPacket packet) {
        EnemyName = packet.ReadString() ?? string.Empty;
        Position = packet.ReadVector2();
        ScaleX = packet.ReadFloat();
        Active = packet.ReadBool();
        ControllerId = packet.ReadUShort();
    }
}

public class EnemyAnimationPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public string EnemyName { get; set; } = string.Empty;
    public string ClipName { get; set; } = string.Empty;

    public void WriteData(IPacket packet) {
        packet.Write(EnemyName ?? string.Empty);
        packet.Write(ClipName ?? string.Empty);
    }

    public void ReadData(IPacket packet) {
        EnemyName = packet.ReadString() ?? string.Empty;
        ClipName = packet.ReadString() ?? string.Empty;
    }
}

public class EnemyTargetPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public string EnemyName { get; set; } = string.Empty;
    public ushort TargetPlayerId { get; set; }
    public ushort ControllerId { get; set; }

    public void WriteData(IPacket packet) {
        packet.Write(EnemyName ?? string.Empty);
        packet.Write(TargetPlayerId);
        packet.Write(ControllerId);
    }

    public void ReadData(IPacket packet) {
        EnemyName = packet.ReadString() ?? string.Empty;
        TargetPlayerId = packet.ReadUShort();
        ControllerId = packet.ReadUShort();
    }
}

public class EnemyTakeDamagePacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public string EnemyName { get; set; } = string.Empty;
    public ushort AttackerPlayerId { get; set; } = ushort.MaxValue;
    public int DamageDealt { get; set; }
    public float Direction { get; set; }
    public int AttackType { get; set; }
    public float Multiplier { get; set; }
    public float MagnitudeMultiplier { get; set; }
    public int NailElement { get; set; }
    public bool NonLethal { get; set; }
    public bool CriticalHit { get; set; }
    public bool CanWeakHit { get; set; }
    public int DamageScalingLevel { get; set; }
    public int SpecialType { get; set; }

    public void WriteData(IPacket packet) {
        packet.Write(EnemyName ?? string.Empty);
        packet.Write(AttackerPlayerId);
        packet.Write(DamageDealt);
        packet.Write(Direction);
        packet.Write(AttackType);
        packet.Write(Multiplier);
        packet.Write(MagnitudeMultiplier);
        packet.Write(NailElement);
        packet.Write(NonLethal);
        packet.Write(CriticalHit);
        packet.Write(CanWeakHit);
        packet.Write(DamageScalingLevel);
        packet.Write(SpecialType);
    }

    public void ReadData(IPacket packet) {
        EnemyName = packet.ReadString() ?? string.Empty;
        AttackerPlayerId = packet.ReadUShort();
        DamageDealt = packet.ReadInt();
        Direction = packet.ReadFloat();
        AttackType = packet.ReadInt();
        Multiplier = packet.ReadFloat();
        MagnitudeMultiplier = packet.ReadFloat();
        NailElement = packet.ReadInt();
        NonLethal = packet.ReadBool();
        CriticalHit = packet.ReadBool();
        CanWeakHit = packet.ReadBool();
        DamageScalingLevel = packet.ReadInt();
        SpecialType = packet.ReadInt();
    }
}

public class EnemyHpPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public string EnemyName { get; set; } = string.Empty;
    public int Hp { get; set; }

    public void WriteData(IPacket packet) {
        packet.Write(EnemyName ?? string.Empty);
        packet.Write(Hp);
    }

    public void ReadData(IPacket packet) {
        EnemyName = packet.ReadString() ?? string.Empty;
        Hp = packet.ReadInt();
    }
}

public class EnemyDiePacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public string EnemyName { get; set; } = string.Empty;
    public float AttackDirection { get; set; }
    public int AttackType { get; set; }
    public bool HasCorpseSnapshot { get; set; }
    public Math_Vector2 CorpsePosition { get; set; } = Math_Vector2.Zero;
    public float CorpseRotation { get; set; }
    public Math_Vector2 CorpseVelocity { get; set; } = Math_Vector2.Zero;

    public void WriteData(IPacket packet) {
        packet.Write(EnemyName ?? string.Empty);
        packet.Write(AttackDirection);
        packet.Write(AttackType);
        packet.Write(HasCorpseSnapshot);
        if (HasCorpseSnapshot) {
            packet.Write(CorpsePosition);
            packet.Write(CorpseRotation);
            packet.Write(CorpseVelocity);
        }
    }

    public void ReadData(IPacket packet) {
        EnemyName = packet.ReadString() ?? string.Empty;
        AttackDirection = packet.ReadFloat();
        AttackType = packet.ReadInt();
        HasCorpseSnapshot = packet.ReadBool();
        if (HasCorpseSnapshot) {
            CorpsePosition = packet.ReadVector2();
            CorpseRotation = packet.ReadFloat();
            CorpseVelocity = packet.ReadVector2();
        }
    }
}

public class SpawnProjectilePacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public string PrefabName { get; set; } = string.Empty;
    public string UniqueName { get; set; } = string.Empty;
    public Math_Vector2 Position { get; set; } = Math_Vector2.Zero;
    public Math_Vector3 Rotation { get; set; } = new Math_Vector3(0, 0, 0);
    public Math_Vector2 Velocity { get; set; } = Math_Vector2.Zero;
    public float ScaleX { get; set; } = 1f;
    public string ClipName { get; set; } = string.Empty;

    public void WriteData(IPacket packet) {
        packet.Write(PrefabName ?? string.Empty);
        packet.Write(UniqueName ?? string.Empty);
        packet.Write(Position);
        packet.Write(Rotation);
        packet.Write(Velocity);
        packet.Write(ScaleX);
        packet.Write(ClipName ?? string.Empty);
    }

    public void ReadData(IPacket packet) {
        PrefabName = packet.ReadString() ?? string.Empty;
        UniqueName = packet.ReadString() ?? string.Empty;
        Position = packet.ReadVector2();
        Rotation = packet.ReadVector3();
        Velocity = packet.ReadVector2();
        ScaleX = packet.ReadFloat();
        ClipName = packet.ReadString() ?? string.Empty;
    }
}

public class RequestPlayerIdPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet) {
    }

    public void ReadData(IPacket packet) {
    }
}

public class PlayerIdNotifyPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public ushort AssignedPlayerId { get; set; }

    public void WriteData(IPacket packet) {
        packet.Write(AssignedPlayerId);
    }

    public void ReadData(IPacket packet) {
        AssignedPlayerId = packet.ReadUShort();
    }
}

public class EnemyFsmStatePacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public string EnemyName { get; set; } = string.Empty;
    public string FsmName { get; set; } = string.Empty;
    public string StateName { get; set; } = string.Empty;
    public Math_Vector2 Position { get; set; } = Math_Vector2.Zero;
    public float ScaleX { get; set; } = 1f;

    public void WriteData(IPacket packet) {
        packet.Write(EnemyName ?? string.Empty);
        packet.Write(FsmName ?? string.Empty);
        packet.Write(StateName ?? string.Empty);
        packet.Write(Position);
        packet.Write(ScaleX);
    }

    public void ReadData(IPacket packet) {
        EnemyName = packet.ReadString() ?? string.Empty;
        FsmName = packet.ReadString() ?? string.Empty;
        StateName = packet.ReadString() ?? string.Empty;
        Position = packet.ReadVector2();
        ScaleX = packet.ReadFloat();
    }
}

public class BossSyncRequestPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public string EnemyName { get; set; } = string.Empty;
    public bool Subscribe { get; set; }

    public void WriteData(IPacket packet) {
        packet.Write(EnemyName ?? string.Empty);
        packet.Write(Subscribe);
    }

    public void ReadData(IPacket packet) {
        EnemyName = packet.ReadString() ?? string.Empty;
        Subscribe = packet.ReadBool();
    }
}

public class PlayerCocoonPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public ushort PlayerId { get; set; }
    public bool IsCocooned { get; set; }

    public void WriteData(IPacket packet) {
        packet.Write(PlayerId);
        packet.Write(IsCocooned);
    }

    public void ReadData(IPacket packet) {
        PlayerId = packet.ReadUShort();
        IsCocooned = packet.ReadBool();
    }
}

public class CocoonDamagePacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public ushort TargetPlayerId { get; set; }
    public int DamageDealt { get; set; }

    public void WriteData(IPacket packet) {
        packet.Write(TargetPlayerId);
        packet.Write(DamageDealt);
    }

    public void ReadData(IPacket packet) {
        TargetPlayerId = packet.ReadUShort();
        DamageDealt = packet.ReadInt();
    }
}

public class SceneOwnerNotifyPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public ushort SceneOwnerId { get; set; } = ushort.MaxValue;

    public void WriteData(IPacket packet) {
        packet.Write(SceneOwnerId);
    }

    public void ReadData(IPacket packet) {
        SceneOwnerId = packet.ReadUShort();
    }
}

public class VerifyEnemyDieRequestPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public string EnemyName { get; set; } = string.Empty;
    public float AttackDirection { get; set; }
    public int AttackType { get; set; }
    public ushort RequesterPlayerId { get; set; } = ushort.MaxValue;

    public void WriteData(IPacket packet) {
        packet.Write(EnemyName ?? string.Empty);
        packet.Write(AttackDirection);
        packet.Write(AttackType);
        packet.Write(RequesterPlayerId);
    }

    public void ReadData(IPacket packet) {
        EnemyName = packet.ReadString() ?? string.Empty;
        AttackDirection = packet.ReadFloat();
        AttackType = packet.ReadInt();
        RequesterPlayerId = packet.ReadUShort();
    }
}
