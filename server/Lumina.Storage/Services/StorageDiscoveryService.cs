using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Lumina.Storage.Core;

namespace Lumina.Storage.Services;

/// <summary>
/// Responds to UDP LAN discovery broadcasts on port 7361 ("LuminaStorageDiscover")
/// so Lumina.Server can discover storage nodes on the LAN in one click (without exposing PairingKey).
/// </summary>
public class StorageDiscoveryService(
    StorageConfigService config,
    StorageWatcherService watcher,
    ILogger<StorageDiscoveryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var port = config.DiscoveryUdpPort;
        if (port <= 0) return;

        UdpClient? udp = null;
        try
        {
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, port)) { EnableBroadcast = true };
            logger.LogInformation("Lumina.Storage UDP discovery listening on port {Port}", port);

            while (!stoppingToken.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(stoppingToken);
                var msg = Encoding.UTF8.GetString(result.Buffer).Trim();
                if (!msg.Contains("LuminaStorage", StringComparison.OrdinalIgnoreCase))
                    continue;

                var tel = config.GetTelemetry(watcher.LatestSeq);
                var primaryUrl = tel.LanUrls.FirstOrDefault() ?? $"http://localhost:{config.HttpPort}";

                var dto = new DiscoveredStorageNodeDto(
                    NodeId: tel.NodeId,
                    NodeName: tel.NodeName,
                    BaseUrl: primaryUrl,
                    TotalFreeBytes: tel.TotalFreeBytes,
                    ShareRootCount: tel.ShareRootCount);

                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(dto));
                await udp.SendAsync(bytes, bytes.Length, result.RemoteEndPoint);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException ex)
        {
            logger.LogWarning("Storage UDP discovery disabled (port {Port} unavailable: {Msg})", port, ex.Message);
        }
        finally
        {
            udp?.Dispose();
        }
    }
}
