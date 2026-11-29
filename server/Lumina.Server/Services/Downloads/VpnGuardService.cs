using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Lumina.Server.DTOs;

namespace Lumina.Server.Services.Downloads;

/// <summary>
/// VPN-agnostic network guard supporting any tunnel/WireGuard/OpenVPN/Wintun/TAP adapter
/// (including NordVPN NordLynx, Mullvad, ProtonVPN, Surfshark, ExpressVPN, PIA, WireGuard, OpenVPN, Tailscale).
/// Enforces fail-closed kill-switch semantics for torrent traffic.
/// </summary>
public class VpnGuardService
{
    private readonly HttpClient _http;
    private readonly ILogger<VpnGuardService> _logger;

    private string? _cachedExternalIp;
    private DateTime _externalIpFetchedAt = DateTime.MinValue;
    private string? _lastInterfaceSignature;
    private readonly SemaphoreSlim _ipLock = new(1, 1);

    private static readonly (string Keyword, string Family)[] VpnAdapterMatchers =
    [
        ("nordlynx", "NordVPN"),
        ("nordvpn", "NordVPN"),
        ("mullvad", "Mullvad VPN"),
        ("proton", "Proton VPN"),
        ("surfshark", "Surfshark VPN"),
        ("expressvpn", "ExpressVPN"),
        ("private internet", "PIA VPN"),
        ("wireguard", "WireGuard"),
        ("wintun", "WireGuard / Wintun"),
        ("openvpn", "OpenVPN"),
        ("tap-windows", "OpenVPN TAP"),
        ("tailscale", "Tailscale"),
        ("cyberghost", "CyberGhost VPN"),
        ("windscribe", "Windscribe VPN"),
        ("ivpn", "IVPN"),
        ("vpn", "VPN Tunnel")
    ];

    public VpnGuardService(HttpClient http, ILogger<VpnGuardService> logger)
    {
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(4);
        _logger = logger;
    }

    public List<NetworkInterfaceInfoDto> GetNetworkInterfaces()
    {
        var list = new List<NetworkInterfaceInfoDto>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            var props = nic.GetIPProperties();
            var ipv4 = props.UnicastAddresses
                .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address))
                ?.Address.ToString();

            var hasIpv6 = props.UnicastAddresses
                .Any(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6 && !u.Address.IsIPv6LinkLocal && !IPAddress.IsLoopback(u.Address));

            var (isVpn, family) = ClassifyVpnAdapter(nic);
            list.Add(new NetworkInterfaceInfoDto(
                Name: nic.Name,
                Description: nic.Description,
                Status: nic.OperationalStatus.ToString(),
                Ipv4Address: ipv4,
                HasIpv6: hasIpv6,
                IsLikelyVpn: isVpn,
                DetectedVpnFamily: family));
        }

        return list
            .OrderByDescending(i => i.IsLikelyVpn && i.Status == nameof(OperationalStatus.Up))
            .ThenByDescending(i => i.IsLikelyVpn)
            .ThenByDescending(i => i.Status == nameof(OperationalStatus.Up))
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<VpnStatusDto> GetStatusAsync(
        DownloadPolicyDto policy,
        string? homeIpHash,
        bool forceRefreshIp = false,
        CancellationToken ct = default)
    {
        var nics = GetNetworkInterfaces();
        var selectedNic = ResolveActiveVpnAdapter(nics, policy.VpnInterfaceName);

        var sig = selectedNic is null ? "none" : $"{selectedNic.Name}:{selectedNic.Ipv4Address}:{selectedNic.Status}";
        if (sig != _lastInterfaceSignature)
        {
            _lastInterfaceSignature = sig;
            forceRefreshIp = true;
        }

        string? externalIp = null;
        if (policy.EnableExternalIpCheck)
        {
            externalIp = await GetExternalIpAsync(forceRefreshIp, ct);
        }

        var homeConfigured = !string.IsNullOrWhiteSpace(homeIpHash);
        var matchesHomeIp = homeConfigured &&
                            !string.IsNullOrWhiteSpace(externalIp) &&
                            string.Equals(SecretProtector.HashIp(externalIp), homeIpHash, StringComparison.OrdinalIgnoreCase);

        var adapterUp = selectedNic is not null &&
                        selectedNic.Status == nameof(OperationalStatus.Up) &&
                        !string.IsNullOrWhiteSpace(selectedNic.Ipv4Address);

        var isProtected = adapterUp && !matchesHomeIp;

        string reason;
        if (!policy.RequireVpnForTorrents)
        {
            reason = isProtected
                ? $"VPN active ({selectedNic!.Name}), but Kill-Switch guard is disabled"
                : "VPN Kill-Switch is disabled (torrents allowed without VPN)";
        }
        else if (!adapterUp)
        {
            reason = string.Equals(policy.VpnInterfaceName, "auto", StringComparison.OrdinalIgnoreCase)
                ? "No active VPN adapter detected — torrents blocked (fail-closed)"
                : $"VPN adapter '{policy.VpnInterfaceName}' is disconnected — torrents blocked";
        }
        else if (matchesHomeIp)
        {
            reason = "Public IP matches saved Home ISP IP — torrents blocked (fail-closed)";
        }
        else
        {
            var family = selectedNic!.DetectedVpnFamily;
            reason = string.IsNullOrWhiteSpace(family) || family.Contains(selectedNic.Name, StringComparison.OrdinalIgnoreCase)
                ? $"Protected via {family ?? selectedNic.Name}"
                : $"Protected via {family} ({selectedNic.Name})";
        }

        var checks = new List<AnonymityCheckItemDto>
        {
            new(
                "vpn_adapter",
                "VPN Tunnel Adapter",
                adapterUp,
                adapterUp
                    ? $"{selectedNic!.Name} UP ({selectedNic.Ipv4Address})"
                    : "No active VPN adapter found (connect your VPN app)",
                adapterUp ? "ok" : (policy.RequireVpnForTorrents ? "block" : "warn")),
            new(
                "kill_switch",
                "Fail-Closed Kill-Switch",
                policy.RequireVpnForTorrents,
                policy.RequireVpnForTorrents
                    ? "Enabled — torrents halt immediately if VPN drops"
                    : "Disabled — torrents may use your ISP connection!",
                policy.RequireVpnForTorrents ? "ok" : "warn"),
            new(
                "home_ip",
                "Exit IP Isolation",
                !matchesHomeIp,
                matchesHomeIp
                    ? "ALERT: Public IP matches your Home ISP IP!"
                    : !string.IsNullOrWhiteSpace(externalIp)
                        ? (homeConfigured ? $"Exit IP {externalIp} ≠ Home IP" : $"Exit IP {externalIp} (set Home IP for extra check)")
                        : "External IP check disabled or offline",
                matchesHomeIp ? "block" : "ok"),
            new(
                "encryption",
                "Forced Peer Encryption",
                policy.ForceTorrentEncryption,
                policy.ForceTorrentEncryption ? "RC4 encrypted peers only (no plaintext)" : "Plaintext peer fallback allowed",
                policy.ForceTorrentEncryption ? "ok" : "warn"),
            new(
                "no_leaks",
                "Zero-Leak Local Guards",
                policy.DisableUpnpOnVpn && policy.DisableLpdOnVpn && policy.DisableIpv6Torrents,
                $"UPnP: {(policy.DisableUpnpOnVpn ? "Off" : "On")} · LPD: {(policy.DisableLpdOnVpn ? "Off" : "On")} · IPv6: {(policy.DisableIpv6Torrents ? "Off" : "On")}",
                (policy.DisableUpnpOnVpn && policy.DisableLpdOnVpn && policy.DisableIpv6Torrents) ? "ok" : "warn"),
            new(
                "malware_guard",
                "Executable & Allowlist Guard",
                policy.BlockDangerousExtensions,
                policy.BlockDangerousExtensions
                    ? (policy.ScanWithDefenderBeforeImport ? "Executables blocked + Windows Defender scan ON" : "Executables blocked; media/subs allowlist only")
                    : "Dangerous extension blocker disabled",
                policy.BlockDangerousExtensions ? "ok" : "warn")
        };

        return new VpnStatusDto(
            Protected: isProtected,
            RequireVpnForTorrents: policy.RequireVpnForTorrents,
            ActiveInterfaceName: selectedNic?.Name,
            ActiveInterfaceIp: selectedNic?.Ipv4Address,
            DetectedVpnFamily: selectedNic?.DetectedVpnFamily,
            ExternalIp: externalIp,
            MatchesHomeIp: matchesHomeIp,
            HomeIpConfigured: homeConfigured,
            Reason: reason,
            Checks: checks);
    }

    public async Task<(bool Allowed, string Reason, IPAddress? BindIpv4)> EvaluateTorrentAllowedAsync(
        DownloadPolicyDto policy,
        string? homeIpHash,
        CancellationToken ct = default)
    {
        var status = await GetStatusAsync(policy, homeIpHash, forceRefreshIp: false, ct);
        IPAddress? bindIp = null;
        if (!string.IsNullOrWhiteSpace(status.ActiveInterfaceIp))
            IPAddress.TryParse(status.ActiveInterfaceIp, out bindIp);

        if (!policy.RequireVpnForTorrents)
            return (true, status.Reason, bindIp);

        if (!status.Protected)
            return (false, status.Reason, null);

        return (true, status.Reason, bindIp);
    }

    public async Task<string?> GetExternalIpAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && _cachedExternalIp is not null && DateTime.UtcNow - _externalIpFetchedAt < TimeSpan.FromSeconds(60))
            return _cachedExternalIp;

        await _ipLock.WaitAsync(ct);
        try
        {
            if (!forceRefresh && _cachedExternalIp is not null && DateTime.UtcNow - _externalIpFetchedAt < TimeSpan.FromSeconds(60))
                return _cachedExternalIp;

            using var resp = await _http.GetAsync("https://api.ipify.org?format=json", ct);
            if (!resp.IsSuccessStatusCode) return _cachedExternalIp;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("ip", out var ipEl))
            {
                _cachedExternalIp = ipEl.GetString();
                _externalIpFetchedAt = DateTime.UtcNow;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug("External IP lookup skipped: {Message}", ex.Message);
        }
        finally
        {
            _ipLock.Release();
        }

        return _cachedExternalIp;
    }

    private static NetworkInterfaceInfoDto? ResolveActiveVpnAdapter(List<NetworkInterfaceInfoDto> nics, string configuredName)
    {
        if (!string.IsNullOrWhiteSpace(configuredName) && !configuredName.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return nics.FirstOrDefault(n =>
                n.Name.Equals(configuredName, StringComparison.OrdinalIgnoreCase) ||
                n.Description.Equals(configuredName, StringComparison.OrdinalIgnoreCase));
        }

        return nics.FirstOrDefault(n =>
            n.IsLikelyVpn &&
            n.Status == nameof(OperationalStatus.Up) &&
            !string.IsNullOrWhiteSpace(n.Ipv4Address));
    }

    private static (bool IsVpn, string? Family) ClassifyVpnAdapter(NetworkInterface nic)
    {
        var combined = $"{nic.Name} {nic.Description}".ToLowerInvariant();
        foreach (var (keyword, family) in VpnAdapterMatchers)
        {
            if (combined.Contains(keyword, StringComparison.Ordinal))
                return (true, family);
        }

        if (nic.NetworkInterfaceType is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
            return (true, "Tunnel / VPN");

        return (false, null);
    }
}
