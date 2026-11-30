using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SSMP.Networking.Packet;
using Vector2 = SSMP.Math.Vector2;
using Vector3 = SSMP.Math.Vector3;

namespace EnemySyncRevamped.Tests.Support;

/// <summary>In-memory IPacket used to check that every packet reads back exactly what it wrote.</summary>
public sealed class MemoryPacket : IPacket {
    private readonly MemoryStream _stream = new();
    private readonly BinaryWriter _writer;
    private BinaryReader? _reader;

    public MemoryPacket() {
        _writer = new BinaryWriter(_stream, Encoding.UTF8, leaveOpen: true);
    }

    public void StartReading() {
        _writer.Flush();
        _stream.Position = 0;
        _reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);
    }

    public bool FullyRead => _stream.Position == _stream.Length;

    public byte[] ToArray() {
        _writer.Flush();
        return _stream.ToArray();
    }

    public static MemoryPacket From(byte[] bytes) {
        var packet = new MemoryPacket();
        packet._writer.Write(bytes);
        packet.StartReading();
        return packet;
    }

    private BinaryReader Reader => _reader ?? throw new InvalidOperationException("Call StartReading first");

    public void Write(byte value) => _writer.Write(value);
    public void Write(ushort value) => _writer.Write(value);
    public void Write(uint value) => _writer.Write(value);
    public void Write(ulong value) => _writer.Write(value);
    public void Write(sbyte value) => _writer.Write(value);
    public void Write(short value) => _writer.Write(value);
    public void Write(int value) => _writer.Write(value);
    public void Write(long value) => _writer.Write(value);
    public void Write(float value) => _writer.Write(value);
    public void Write(double value) => _writer.Write(value);
    public void Write(bool value) => _writer.Write(value);

    public void Write(string value) {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        _writer.Write((ushort)bytes.Length);
        _writer.Write(bytes);
    }

    public void Write(Vector2 value) {
        _writer.Write(value.X);
        _writer.Write(value.Y);
    }

    public void Write(Vector3 value) {
        _writer.Write(value.X);
        _writer.Write(value.Y);
        _writer.Write(value.Z);
    }

    public void WriteBitFlag<TEnum>(ISet<TEnum> set) where TEnum : Enum => throw new NotSupportedException();
    public void Write(byte[] values) => _writer.Write(values);

    public byte ReadByte() => Reader.ReadByte();
    public ushort ReadUShort() => Reader.ReadUInt16();
    public uint ReadUInt() => Reader.ReadUInt32();
    public ulong ReadULong() => Reader.ReadUInt64();
    public sbyte ReadSByte() => Reader.ReadSByte();
    public short ReadShort() => Reader.ReadInt16();
    public int ReadInt() => Reader.ReadInt32();
    public long ReadLong() => Reader.ReadInt64();
    public float ReadFloat() => Reader.ReadSingle();
    public double ReadDouble() => Reader.ReadDouble();
    public bool ReadBool() => Reader.ReadBoolean();

    public string ReadString() {
        ushort length = Reader.ReadUInt16();
        return length == 0 ? string.Empty : Encoding.UTF8.GetString(Reader.ReadBytes(length));
    }

    public Vector2 ReadVector2() => new(Reader.ReadSingle(), Reader.ReadSingle());
    public Vector3 ReadVector3() => new(Reader.ReadSingle(), Reader.ReadSingle(), Reader.ReadSingle());
    public ISet<TEnum> ReadBitFlag<TEnum>() where TEnum : Enum => throw new NotSupportedException();
    public byte[] ReadBytes(int length) => Reader.ReadBytes(length);
}
