using System;
using EnemySyncRevamped.Protocol;
using SSMP.Api.Client.Networking;
using SSMP.Networking.Packet;

namespace EnemySyncRevamped.Client;

/// <summary>Sends addon packets to the server. Always uses collections, never single data.</summary>
internal static class Net {
    private static IClientAddonNetworkSender<PacketId>? _sender;
    private static Func<bool>? _isConnected;

    public static void Init(IClientAddonNetworkSender<PacketId> sender, Func<bool> isConnected) {
        _sender = sender;
        _isConnected = isConnected;
    }

    public static bool IsConnected => _isConnected != null && _isConnected();

    public static void Send<T>(PacketId id, T packet) where T : IPacketData, new() {
        if (_sender == null || !IsConnected) return;
        try {
            _sender.SendCollectionData(id, packet);
        } catch (Exception e) {
            Log.WarnOnce("send-" + id, $"Could not send {id}: {e.Message}");
        }
    }
}
