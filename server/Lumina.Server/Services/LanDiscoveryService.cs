using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Lumina.Server.Services;

/// <summary>
/// Responds to UDP LAN discovery broadcasts on port 7359 so Android TV and mobile clients
/// on the same local network can find this PC automatically.
/// </summary>
public class LanDiscoveryService : BackgroundService
{
    private readonly SettingsService _settings;
    private readonly ILogger<LanDiscoveryService> _logger;

    public LanDiscoveryService(SettingsService settings, ILogger<LanDiscoveryService> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        UdpClient? udp = null;
        try
        {
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, _settings.DiscoveryUdpPort));
            udp.EnableBroadcast = true;
            _logger.LogInformation("LAN UDP discovery listening on port {Port}", _settings.DiscoveryUdpPort);

            while (!stoppingToken.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(stoppingToken);
                var message = Encoding.UTF8.GetString(result.Buffer).Trim();
                if (!message.Contains("LuminaServer", StringComparison.OrdinalIgnoreCase))
                    continue;

                var cfg = await _settings.GetSettingsAsync();
                var serverId = await _settings.GetServerIdAsync();
                var lanUrl = _settings.GetLanUrls().FirstOrDefault() ?? $"http://localhost:{_settings.HttpPort}";

                var payload = JsonSerializer.Serialize(new
                {
                    serverId,
                    name = cfg.ServerName,
                    address = lanUrl,
                    port = _settings.HttpPort,
                    version = "1.0.0"
                });

                var bytes = Encoding.UTF8.GetBytes(payload);
                await udp.SendAsync(bytes, bytes.Length, result.RemoteEndPoint);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException ex)
        {
            _logger.LogWarning("LAN UDP discovery disabled (port {Port} unavailable: {Msg})", _settings.DiscoveryUdpPort, ex.Message);
        }
        finally
        {
            udp?.Dispose();
        }
    }
}
