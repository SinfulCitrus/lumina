using System.Net;
using System.Net.Sockets;

namespace Lumina.Compute.Core;

public static class WakeOnLanHelper
{
    public static byte[] BuildMagicPacket(string macAddress)
    {
        if (string.IsNullOrWhiteSpace(macAddress))
            throw new ArgumentException("MAC address is required.", nameof(macAddress));

        var hex = new string(macAddress.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12)
            throw new FormatException($"Invalid MAC address '{macAddress}'. Expected 12 hex characters (e.g. AA:BB:CC:DD:EE:FF).");

        var macBytes = Convert.FromHexString(hex);
        var packet = new byte[6 + 16 * 6]; // 102 bytes
        Array.Fill(packet, (byte)0xFF, 0, 6);
        for (int i = 0; i < 16; i++)
            Buffer.BlockCopy(macBytes, 0, packet, 6 + i * 6, 6);

        return packet;
    }

    public static async Task SendMagicPacketAsync(string macAddress, CancellationToken ct = default)
    {
        var packet = BuildMagicPacket(macAddress);
        using var udp = new UdpClient { EnableBroadcast = true };
        await udp.SendAsync(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
    }
}
