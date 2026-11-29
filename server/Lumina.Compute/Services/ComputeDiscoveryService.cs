using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Lumina.Compute.Core;

namespace Lumina.Compute.Services;

/// <summary>
/// Responds to UDP LAN discovery broadcasts on port 7360 ("LuminaComputeDiscover")
/// so Lumina.Server can discover GPU nodes on the LAN in one click (without exposing PairingKey).
/// </summary>
public class ComputeDiscoveryService(NodeConfigService config, ILogger<ComputeDiscoveryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var port = config.DiscoveryUdpPort;
        if (port <= 0) return;

        UdpClient? udp = null;
        try
        {
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, port)) { EnableBroadcast = true };
            logger.LogInformation("Lumina.Compute UDP discovery listening on port {Port}", port);

            while (!stoppingToken.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(stoppingToken);
                var msg = Encoding.UTF8.GetString(result.Buffer).Trim();
                if (!msg.Contains("LuminaCompute", StringComparison.OrdinalIgnoreCase))
                    continue;

                var cfg = config.GetConfigSnapshot();
                var gpu = await config.GetGpuTelemetryAsync(ct: stoppingToken);
                var primaryUrl = config.GetLanUrls().FirstOrDefault() ?? $"http://localhost:{config.HttpPort}";

                var dto = new DiscoveredComputeNodeDto(
                    NodeId: cfg.NodeId,
                    NodeName: cfg.NodeName,
                    BaseUrl: primaryUrl,
                    GpuName: gpu.GpuName,
                    NvencAvailable: gpu.NvencAvailable,
                    RealEsrganAvailable: gpu.RealEsrganAvailable,
                    SlmAvailable: gpu.SlmAvailable);

                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(dto));
                await udp.SendAsync(bytes, bytes.Length, result.RemoteEndPoint);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException ex)
        {
            logger.LogWarning("Compute UDP discovery disabled (port {Port} unavailable: {Msg})", port, ex.Message);
        }
        finally
        {
            udp?.Dispose();
        }
    }
}
