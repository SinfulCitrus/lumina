using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Lumina.Compute.Core;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services.Downloads;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Services.Compute;

public record CachedNodeState(
    NodeTelemetryDto? Telemetry,
    DateTime? LastSeenUtc);

public record ResolvedRemoteNode(
    Guid Id,
    string Name,
    string BaseUrl,
    string ApiKey,
    int Priority,
    List<PathMappingDto> PathMappings,
    NodeTelemetryDto Telemetry);

public class ComputeNodeRegistry : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SettingsService _settings;
    private readonly HttpClient _http;
    private readonly IServer _server;
    private readonly IConfiguration _config;
    private readonly ILogger<ComputeNodeRegistry> _logger;

    private readonly ConcurrentDictionary<Guid, CachedNodeState> _nodeStates = new();
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<(string FilePath, string? Sha256)>> _pushWaiters = new();
    private readonly ConcurrentDictionary<Guid, Action<ComputeUpscaleProgressDto>> _progressCallbacks = new();
    private readonly SemaphoreSlim _signal = new(0, 1);

    private volatile int _enabledNodeCount;
    private NodeTelemetryDto? _cachedLocalTelemetry;
    private DateTime _localTelemetryAt = DateTime.MinValue;
    private string? _discoveredServerBaseUrl;

    public void NotifyNodesChanged()
    {
        try { if (_signal.CurrentCount == 0) _signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    public ComputeNodeRegistry(
        IServiceScopeFactory scopeFactory,
        SettingsService settings,
        HttpClient http,
        IServer server,
        IConfiguration config,
        ILogger<ComputeNodeRegistry> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(5);
        _server = server;
        _config = config;
        _logger = logger;
    }

    /// <summary>
    /// Allows test hosts or startup code to explicitly register the bound URL of Lumina.Server.
    /// </summary>
    public void SetAdvertiseUrlOverride(string url) => _discoveredServerBaseUrl = url.TrimEnd('/');

    public async Task<string> ResolveServerUrlForNodeAsync(string nodeBaseUrl, string? requestHostBaseUrl = null)
    {
        if (!string.IsNullOrWhiteSpace(_discoveredServerBaseUrl))
            return _discoveredServerBaseUrl;

        var configured = await GetAdvertiseUrlAsync();
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.TrimEnd('/');

        if (!string.IsNullOrWhiteSpace(requestHostBaseUrl))
            return requestHostBaseUrl.TrimEnd('/');

        // If node is on localhost / 127.0.0.1, prefer local loopback Kestrel address
        var isLocalNode = Uri.TryCreate(nodeBaseUrl, UriKind.Absolute, out var nUri) &&
                          (nUri.IsLoopback || nUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));

        var addrs = _server.Features.Get<IServerAddressesFeature>()?.Addresses;
        if (isLocalNode && addrs is { Count: > 0 })
        {
            var loopback = addrs.FirstOrDefault(a => a.Contains("127.0.0.1") || a.Contains("localhost"));
            if (loopback is not null) return loopback.TrimEnd('/');
            var first = addrs.First();
            if (first.Contains("0.0.0.0") || first.Contains("[::]") || first.Contains("*"))
                return $"http://127.0.0.1:{_settings.HttpPort}";
            return first.TrimEnd('/');
        }

        if (isLocalNode)
            return $"http://127.0.0.1:{_settings.HttpPort}";

        return _settings.GetLanUrls().FirstOrDefault() ?? $"http://127.0.0.1:{_settings.HttpPort}";
    }

    public async Task<bool> GetAllowLocalFallbackAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var row = await db.AppSettings.FindAsync(["ComputeAllowLocalFallback"], ct);
        return row is null || !bool.TryParse(row.Value, out var b) || b;
    }

    public async Task<string?> GetAdvertiseUrlAsync(CancellationToken ct = default)
    {
        var fromCfg = _config["Lumina:AdvertiseServerUrl"];
        if (!string.IsNullOrWhiteSpace(fromCfg)) return fromCfg;
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var row = await db.AppSettings.FindAsync(["ComputeAdvertiseServerUrl"], ct);
        return string.IsNullOrWhiteSpace(row?.Value) ? null : row.Value;
    }

    public async Task UpdateSettingsAsync(UpdateComputeSettingsRequest req, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        async Task Set(string k, string v)
        {
            var r = await db.AppSettings.FindAsync([k], ct);
            if (r is null) db.AppSettings.Add(new AppSetting { Key = k, Value = v });
            else r.Value = v;
        }
        if (req.AllowLocalFallback.HasValue)
            await Set("ComputeAllowLocalFallback", req.AllowLocalFallback.Value.ToString());
        if (req.AdvertiseServerUrl is not null)
            await Set("ComputeAdvertiseServerUrl", req.AdvertiseServerUrl.Trim().TrimEnd('/'));
        await db.SaveChangesAsync(ct);
    }

    public async Task<NodeTelemetryDto> GetLocalNodeTelemetryAsync(bool force = false, CancellationToken ct = default)
    {
        if (!force && _cachedLocalTelemetry is not null && DateTime.UtcNow - _localTelemetryAt < TimeSpan.FromSeconds(4))
            return _cachedLocalTelemetry;

        var tools = await _settings.GetToolStatusAsync(force);
        var (name, util, vramUsed, vramTotal, temp) = await GpuTelemetryProbe.ProbeNvidiaSmiAsync(ct);
        var cfg = await _settings.GetSettingsAsync();

        var gpu = new GpuTelemetryDto(
            GpuName: name ?? tools.GpuName,
            GpuUtilizationPercent: util,
            VramUsedMb: vramUsed,
            VramTotalMb: vramTotal,
            TemperatureC: temp,
            NvencAvailable: tools.NvencAvailable,
            FfmpegAvailable: tools.FfmpegAvailable,
            FfprobeAvailable: tools.FfprobeAvailable,
            RealEsrganAvailable: tools.RealEsrganAvailable,
            SlmAvailable: tools.SlmAvailable,
            AvailableModels: tools.AvailableModels);

        _cachedLocalTelemetry = new NodeTelemetryDto(
            NodeId: "local",
            NodeName: $"{cfg.ServerName} (Local)",
            Version: "1.0.0",
            Online: true,
            IsPaused: false,
            GamingPaused: false,
            ActiveStateReason: "Ready",
            ActiveJobs: 0,
            MaxConcurrentJobs: 1,
            Gpu: gpu,
            Capabilities: new NodeCapabilitiesDto(
                Upscaling: tools.FfmpegAvailable || tools.RealEsrganAvailable,
                HlsTranscoding: tools.FfmpegAvailable,
                Slm: tools.SlmAvailable));
        _localTelemetryAt = DateTime.UtcNow;
        return _cachedLocalTelemetry;
    }

    public async Task<ComputeNodesOverviewDto> GetOverviewAsync(CancellationToken ct = default)
    {
        var local = await GetLocalNodeTelemetryAsync(ct: ct);
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var nodes = await db.ComputeNodes.OrderBy(n => n.Priority).ThenBy(n => n.Name).ToListAsync(ct);

        var dtos = nodes.Select(n =>
        {
            _nodeStates.TryGetValue(n.Id, out var cached);
            List<PathMappingDto> maps = [];
            try { maps = JsonSerializer.Deserialize<List<PathMappingDto>>(n.PathMappingsJson) ?? []; } catch { }
            return new ComputeNodeDto(
                n.Id, n.Name, n.BaseUrl,
                HasApiKey: !string.IsNullOrWhiteSpace(n.EncryptedApiKey),
                n.Priority, n.IsEnabled, n.EnableUpscaling, n.EnableHlsTranscoding, n.EnableSlm,
                maps, n.MacAddress, n.CreatedAt,
                cached?.Telemetry, cached?.LastSeenUtc);
        }).ToList();

        return new ComputeNodesOverviewDto(
            local,
            dtos,
            await GetAllowLocalFallbackAsync(ct),
            await GetAdvertiseUrlAsync(ct));
    }

    public async Task<NodeTelemetryDto?> TestNodeAsync(string baseUrl, string apiKey, CancellationToken ct = default)
    {
        var url = $"{baseUrl.Trim().TrimEnd('/')}/api/v1/compute/telemetry";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-Compute-Key", apiKey.Trim());
        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<NodeTelemetryDto>(ct);
    }

    public async Task RefreshAllNodesNowAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var nodes = await db.ComputeNodes.Where(n => n.IsEnabled).ToListAsync(ct);
        var prevCount = _enabledNodeCount;
        _enabledNodeCount = nodes.Count;
        if (nodes.Count > 0 && prevCount == 0)
            NotifyNodesChanged();

        foreach (var n in nodes)
        {
            try
            {
                var key = SecretProtector.Unprotect(n.EncryptedApiKey);
                var telemetry = await TestNodeAsync(n.BaseUrl, key, ct);
                if (telemetry is not null)
                {
                    _nodeStates[n.Id] = new CachedNodeState(telemetry, DateTime.UtcNow);
                }
                else
                {
                    MarkOffline(n.Id);
                }
            }
            catch
            {
                MarkOffline(n.Id);
            }
        }
    }

    private void MarkOffline(Guid id)
    {
        _nodeStates.AddOrUpdate(
            id,
            _ => new CachedNodeState(null, null),
            (_, old) => old.Telemetry is not null
                ? old with { Telemetry = old.Telemetry with { Online = false, ActiveStateReason = "Offline" } }
                : old);
    }

    /// <summary>
    /// Selects the highest-priority online remote GPU node supporting the workload,
    /// or returns null if work should execute locally in-process.
    /// </summary>
    public async Task<ResolvedRemoteNode?> SelectNodeForWorkloadAsync(
        ComputeWorkloadType workload,
        ComputeEngineType? requiredEngine = null,
        CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var nodes = await db.ComputeNodes
            .Where(n => n.IsEnabled)
            .OrderBy(n => n.Priority)
            .ThenBy(n => n.CreatedAt)
            .ToListAsync(ct);

        if (nodes.Count == 0) return null;

        // Ensure fresh telemetry if never polled yet
        if (nodes.Any(n => !_nodeStates.ContainsKey(n.Id)))
            await RefreshAllNodesNowAsync(ct);

        foreach (var n in nodes)
        {
            if (!_nodeStates.TryGetValue(n.Id, out var st) || st.Telemetry is not { Online: true } tel)
                continue;
            if (tel.IsPaused || tel.GamingPaused)
                continue;

            var supportsWorkload = workload switch
            {
                ComputeWorkloadType.Upscaling => n.EnableUpscaling && tel.Capabilities.Upscaling,
                ComputeWorkloadType.HlsTranscoding => n.EnableHlsTranscoding && tel.Capabilities.HlsTranscoding,
                ComputeWorkloadType.Slm => n.EnableSlm && tel.Capabilities.Slm,
                _ => false
            };
            if (!supportsWorkload) continue;

            if (requiredEngine == ComputeEngineType.RealEsrganVulkan && !tel.Gpu.RealEsrganAvailable)
                continue;

            List<PathMappingDto> maps = [];
            try { maps = JsonSerializer.Deserialize<List<PathMappingDto>>(n.PathMappingsJson) ?? []; } catch { }

            return new ResolvedRemoteNode(
                n.Id, n.Name, n.BaseUrl.TrimEnd('/'),
                SecretProtector.Unprotect(n.EncryptedApiKey),
                n.Priority, maps, tel);
        }

        return null;
    }

    public async Task<bool> IsAnyOnlineNodeSupportingAsync(ComputeEngineType engine, string? requiredModelPrefix = null, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var nodes = await db.ComputeNodes.Where(n => n.IsEnabled && n.EnableUpscaling).ToListAsync(ct);
        foreach (var n in nodes)
        {
            if (!_nodeStates.TryGetValue(n.Id, out var st) || st.Telemetry is not { Online: true } tel)
                continue;
            if (engine == ComputeEngineType.FfmpegNvenc && tel.Gpu.FfmpegAvailable)
                return true;
            if (engine == ComputeEngineType.RealEsrganVulkan && tel.Gpu.RealEsrganAvailable &&
                (string.IsNullOrEmpty(requiredModelPrefix) || tel.Gpu.AvailableModels.Any(m => m.StartsWith(requiredModelPrefix, StringComparison.OrdinalIgnoreCase))))
                return true;
        }
        return false;
    }

    public async Task<List<DiscoveredComputeNodeDto>> DiscoverLanNodesAsync(CancellationToken ct = default)
    {
        var found = new Dictionary<string, DiscoveredComputeNodeDto>(StringComparer.OrdinalIgnoreCase);
        using var udp = new UdpClient { EnableBroadcast = true };
        udp.Client.ReceiveTimeout = 1200;

        var probe = Encoding.UTF8.GetBytes("LuminaComputeDiscover");
        await udp.SendAsync(probe, probe.Length, new IPEndPoint(IPAddress.Broadcast, 7360));

        var deadline = DateTime.UtcNow.AddMilliseconds(1300);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            try
            {
                using var rCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                rCts.CancelAfter(350);
                var res = await udp.ReceiveAsync(rCts.Token);
                var json = Encoding.UTF8.GetString(res.Buffer);
                var dto = JsonSerializer.Deserialize<DiscoveredComputeNodeDto>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                if (dto is not null && !string.IsNullOrWhiteSpace(dto.BaseUrl))
                    found[dto.NodeId] = dto;
            }
            catch
            {
                break;
            }
        }
        return found.Values.ToList();
    }

    // Waiters & callbacks for HTTP push transfers from remote compute nodes
    public TaskCompletionSource<(string FilePath, string? Sha256)> RegisterPushWaiter(Guid jobId)
    {
        var tcs = new TaskCompletionSource<(string, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pushWaiters[jobId] = tcs;
        return tcs;
    }

    public void UnregisterPushWaiter(Guid jobId) => _pushWaiters.TryRemove(jobId, out _);

    public void NotifyPushCompleted(Guid jobId, string filePath, string? sha256)
    {
        if (_pushWaiters.TryGetValue(jobId, out var tcs))
            tcs.TrySetResult((filePath, sha256));
    }

    public void RegisterProgressCallback(Guid jobId, Action<ComputeUpscaleProgressDto> cb) => _progressCallbacks[jobId] = cb;
    public void UnregisterProgressCallback(Guid jobId) => _progressCallbacks.TryRemove(jobId, out _);
    public void NotifyProgress(Guid jobId, ComputeUpscaleProgressDto dto)
    {
        if (_progressCallbacks.TryGetValue(jobId, out var cb))
            cb(dto);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RefreshAllNodesNowAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug("Compute telemetry poll error: {Msg}", ex.Message);
            }

            try
            {
                await _signal.WaitAsync(_enabledNodeCount > 0 ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(60), stoppingToken);
            }
            catch (OperationCanceledException) { break; }
        }
    }
}
