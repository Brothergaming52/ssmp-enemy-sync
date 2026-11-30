using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EnemySyncRevamped.Protocol;
using EnemySyncRevamped.Tests.Support;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using Xunit;

namespace EnemySyncRevamped.Tests;

public class PacketRoundTripTests {
    public static IEnumerable<object[]> AllPacketIds() {
        return Enum.GetValues(typeof(PacketId)).Cast<PacketId>().Select(id => new object[] { id });
    }

    /// <summary>
    /// Sends two packets of each type through the exact receive path (PacketFactory collection)
    /// and checks every field survives. Catches mismatched write/read order and wrong factory mappings.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllPacketIds))]
    public void EveryPacketType_SurvivesACollectionRoundTrip(PacketId id) {
        var receiveContainer = (RawPacketDataCollection)PacketFactory.CreateCollection(id);
        Type packetType = receiveContainer.GetType().GetGenericArguments().Single();

        var first = (IPacketData)Activator.CreateInstance(packetType)!;
        var second = (IPacketData)Activator.CreateInstance(packetType)!;
        Fill(first, seed: 1);
        Fill(second, seed: 2);

        var sendContainer = (RawPacketDataCollection)Activator.CreateInstance(receiveContainer.GetType())!;
        sendContainer.DataInstances.Add(first);
        sendContainer.DataInstances.Add(second);

        var wire = new MemoryPacket();
        ((IPacketData)sendContainer).WriteData(wire);
        wire.StartReading();
        ((IPacketData)receiveContainer).ReadData(wire);

        Assert.True(wire.FullyRead);
        Assert.Equal(2, receiveContainer.DataInstances.Count);
        AssertFieldsEqual(first, receiveContainer.DataInstances[0]);
        AssertFieldsEqual(second, receiveContainer.DataInstances[1]);
    }

    [Fact]
    public void OnlyEntityStateIsUnreliable() {
        foreach (PacketId id in Enum.GetValues(typeof(PacketId))) {
            var container = PacketFactory.CreateCollection(id);
            var packet = (IPacketData)Activator.CreateInstance(container.GetType().GetGenericArguments().Single())!;
            Assert.Equal(id != PacketId.EntityState, packet.IsReliable);
        }
    }

    private static void Fill(object target, int seed) {
        int n = seed * 10;
        foreach (var field in target.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) {
            object? value = SampleValue(field.FieldType, ++n);
            if (value == null) {
                if (field.FieldType == typeof(SyncSettings)) {
                    var settings = new SyncSettings();
                    Fill(settings, seed + 5);
                    value = settings;
                } else {
                    throw new InvalidOperationException($"No sample value for {field.FieldType} ({target.GetType().Name}.{field.Name})");
                }
            }
            field.SetValue(target, value);
        }
    }

    private static object? SampleValue(Type type, int n) {
        if (type == typeof(uint)) return (uint)(1000 + n);
        if (type == typeof(int)) return -500 - n;
        if (type == typeof(ushort)) return (ushort)(200 + n);
        if (type == typeof(byte)) return (byte)(n % 200 + 1);
        if (type == typeof(float)) return 1.25f * n;
        if (type == typeof(bool)) return n % 2 == 1;
        if (type == typeof(string)) return "State " + n + " ✦";
        if (type.IsEnum) {
            var values = Enum.GetValues(type);
            return values.GetValue(n % values.Length);
        }
        return null;
    }

    private static void AssertFieldsEqual(object expected, object actual) {
        Assert.Equal(expected.GetType(), actual.GetType());
        foreach (var field in expected.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) {
            object? e = field.GetValue(expected);
            object? a = field.GetValue(actual);
            if (field.FieldType == typeof(SyncSettings)) {
                AssertFieldsEqual(e!, a!);
            } else {
                Assert.True(Equals(e, a), $"{expected.GetType().Name}.{field.Name}: expected {e}, got {a}");
            }
        }
    }
}
