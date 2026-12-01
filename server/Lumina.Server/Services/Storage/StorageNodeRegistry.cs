using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services.Downloads;
using Lumina.Storage.Core;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Services.Storage;

public record CachedStorageNodeState(
    StorageTelemetryDto? Telemetry,
    DateTime? LastSeenUtc);

public record ResolvedStorageNode(
    Guid Id,
    string Name,
    string BaseUrl,
    string ApiKey,
    int Priority,
    bool AllowUpscaleOutputs,
    bool AllowDownloadImports,
    StorageTelemetryDto? Telemetry);

public class StorageNodeRegistry : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IServiceProvider _services;
    private readonly SettingsService _settings;
    private readonly HttpClient _http;
    private readonly ILogger<StorageNodeRegistry> _logger;

    private readonly ConcurrentDictionary<Guid, CachedStorageNodeState> _nodeStates = new();
    private readonly ConcurrentDictionary<Guid, long> _lastSeenSeq = new();
    private readonly ConcurrentDictionary<Guid, string> _nodeNames = new();
    private readonly SemaphoreSlim _signal = new(0, 1);

    private volatile int _enabledNodeCount;
    private StorageTelemetryDto? _cachedLocalTelemetry;
    private DateTime _localTelemetryAt = DateTime.MinValue;

    public void NotifyNodesChanged()
    {
        try { if (_signal.CurrentCount == 0) _signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    public StorageNodeRegistry(
        IServiceScopeFactory scopeFactory,
        IServiceProvider services,
        SettingsService settings,
        HttpClient http,
        ILogger<StorageNodeRegistry> logger)
    {
        _scopeFactory = scopeFactory;
        _services = services;
        _settings = settings;
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(5);
        _logger = logger;
    }

    public string? GetNodeName(Guid? nodeId)
    {
        if (!nodeId.HasValue) return null;
        if (_nodeNames.TryGetValue(nodeId.Value, out var cached))
            return cached;

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var name = db.StorageNodes.Where(n => n.Id == nodeId.Value).Select(n => n.Name).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(name))
            {
                _nodeNames[nodeId.Value] = name;
                return name;
            }
        }
        catch { }
        return null;
    }

    public Dictionary<Guid, string> GetAllNodeNamesSnapshot()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var map = db.StorageNodes.AsNoTracking().ToDictionary(n => n.Id, n => n.Name);
            foreach (var kv in map)
                _nodeNames[kv.Key] = kv.Value;
            return map;
        }
        catch
        {
            return new Dictionary<Guid, string>(_nodeNames);
        }
    }

    public async Task<ResolvedStorageNode?> ResolveNodeAsync(Guid nodeId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var n = await db.StorageNodes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == nodeId, ct);
        if (n is null) return null;

        _nodeNames[n.Id] = n.Name;
        _nodeStates.TryGetValue(n.Id, out var cached);

        return new ResolvedStorageNode(
            n.Id,
            n.Name,
            n.BaseUrl.TrimEnd('/'),
            SecretProtector.Unprotect(n.EncryptedApiKey),
            n.Priority,
            n.AllowUpscaleOutputs,
            n.AllowDownloadImports,
            cached?.Telemetry);
    }

    public async Task<(StorageWritePlacementMode PlacementMode, Guid? PinnedNodeId, bool DirectStreamRedirect)> GetClusterSettingsAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var rows = await db.AppSettings
            .Where(s => s.Key == "StorageUpscalePlacement" || s.Key == "StoragePinnedNodeId" || s.Key == "StorageDirectStreamRedirect")
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);

        var mode = rows.TryGetValue("StorageUpscalePlacement", out var modeStr) && Enum.TryParse<StorageWritePlacementMode>(modeStr, out var parsedMode)
            ? parsedMode
            : StorageWritePlacementMode.SameAsSource;

        Guid? pinned = rows.TryGetValue("StoragePinnedNodeId", out var pStr) && Guid.TryParse(pStr, out var pg)
            ? pg
            : null;

        var redirect = rows.TryGetValue("StorageDirectStreamRedirect", out var rStr) && bool.TryParse(rStr, out var rb) && rb;

        return (mode, pinned, redirect);
    }

    public async Task UpdateSettingsAsync(UpdateStorageSettingsRequest req, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();

        async Task Set(string k, string v)
        {
            var r = await db.AppSettings.FindAsync([k], ct);
            if (r is null) db.AppSettings.Add(new AppSetting { Key = k, Value = v });
            else r.Value = v;
        }

        if (req.UpscalePlacementMode.HasValue)
            await Set("StorageUpscalePlacement", req.UpscalePlacementMode.Value.ToString());

        if (req.ClearPinnedStorageNode)
            await Set("StoragePinnedNodeId", string.Empty);
        else if (req.PinnedStorageNodeId.HasValue)
            await Set("StoragePinnedNodeId", req.PinnedStorageNodeId.Value.ToString());

        if (req.DirectStreamRedirect.HasValue)
            await Set("StorageDirectStreamRedirect", req.DirectStreamRedirect.Value.ToString());

        await db.SaveChangesAsync(ct);
    }

    public async Task<StorageTelemetryDto> GetLocalStorageTelemetryAsync(bool force = false, CancellationToken ct = default)
    {
        if (!force && _cachedLocalTelemetry is not null && DateTime.UtcNow - _localTelemetryAt < TimeSpan.FromSeconds(4))
            return _cachedLocalTelemetry;

        var cfg = await _settings.GetSettingsAsync();
        var tools = await _settings.GetToolStatusAsync(force);
        var drives = StorageMediaInspector.ProbeDrives();

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var localLibs = await db.Libraries.AsNoTracking().Where(l => l.StorageNodeId == null).ToListAsync(ct);

        List<StorageShareRootDto> roots =
        [
            .. localLibs.Select(l =>
            {
                var (free, total) = StorageMediaInspector.TryGetDriveSpace(l.Path);
                return new StorageShareRootDto(l.Id.ToString("N")[..12], l.Name, l.Path, false, free, total);
            })
        ];

        _cachedLocalTelemetry = new StorageTelemetryDto(
            NodeId: "local",
            NodeName: $"{cfg.ServerName} (Local)",
            Version: "1.0.0",
            Online: true,
            FfprobeAvailable: tools.FfprobeAvailable,
            FfmpegAvailable: tools.FfmpegAvailable,
            TotalFreeBytes: drives.Sum(d => d.FreeBytes),
            TotalCapacityBytes: drives.Sum(d => d.TotalBytes),
            ShareRootCount: roots.Count,
            ActiveTransfers: 0,
            LatestChangeSeq: 0,
            Drives: drives,
            ShareRoots: roots,
            LanUrls: _settings.GetLanUrls());
        _localTelemetryAt = DateTime.UtcNow;
        return _cachedLocalTelemetry;
    }

    public async Task<StorageNodesOverviewDto> GetOverviewAsync(CancellationToken ct = default)
    {
        var local = await GetLocalStorageTelemetryAsync(ct: ct);
        var (placement, pinnedId, redirect) = await GetClusterSettingsAsync(ct);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var nodes = await db.StorageNodes.OrderBy(n => n.Priority).ThenBy(n => n.Name).ToListAsync(ct);

        var dtos = nodes.Select(n =>
        {
            _nodeNames[n.Id] = n.Name;
            _nodeStates.TryGetValue(n.Id, out var cached);
            return new StorageNodeDto(
                n.Id, n.Name, n.BaseUrl,
                HasApiKey: !string.IsNullOrWhiteSpace(n.EncryptedApiKey),
                n.Priority, n.IsEnabled, n.AllowUpscaleOutputs, n.AllowDownloadImports,
                n.MacAddress, n.CreatedAt,
                cached?.Telemetry, cached?.LastSeenUtc);
        }).ToList();

        return new StorageNodesOverviewDto(local, dtos, placement, pinnedId, redirect);
    }

    public async Task<StorageTelemetryDto?> TestNodeAsync(string baseUrl, string apiKey, CancellationToken ct = default)
    {
        var url = $"{baseUrl.Trim().TrimEnd('/')}/api/v1/storage/telemetry";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-Storage-Key", apiKey.Trim());
        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<StorageTelemetryDto>(ct);
    }

    public async Task RefreshAllNodesNowAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var nodes = await db.StorageNodes.Where(n => n.IsEnabled).ToListAsync(ct);
        var prevCount = _enabledNodeCount;
        _enabledNodeCount = nodes.Count;
        if (nodes.Count > 0 && prevCount == 0)
            NotifyNodesChanged();

        foreach (var n in nodes)
        {
            _nodeNames[n.Id] = n.Name;
            try
            {
                var key = SecretProtector.Unprotect(n.EncryptedApiKey);
                var telemetry = await TestNodeAsync(n.BaseUrl, key, ct);
                if (telemetry is not null)
                {
                    _nodeStates[n.Id] = new CachedStorageNodeState(telemetry, DateTime.UtcNow);
                    await CheckNodeChangesAsync(n, key, telemetry.LatestChangeSeq, db, ct);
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

    private async Task CheckNodeChangesAsync(
        StorageNode node,
        string apiKey,
        long latestSeq,
        LuminaDbContext db,
        CancellationToken ct)
    {
        if (!_lastSeenSeq.TryGetValue(node.Id, out var sinceSeq))
        {
            // First poll baseline: avoid rescanning historical changes automatically
            _lastSeenSeq[node.Id] = latestSeq;
            return;
        }

        if (latestSeq <= sinceSeq) return;

        try
        {
            var url = $"{node.BaseUrl.Trim().TrimEnd('/')}/api/v1/storage/changes?since={sinceSeq}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("X-Storage-Key", apiKey);
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return;

            var changes = await resp.Content.ReadFromJsonAsync<StorageChangesResponseDto>(ct);
            if (changes is null) return;

            _lastSeenSeq[node.Id] = Math.Max(sinceSeq, changes.LatestSeq);
            if (changes.Events.Count == 0) return;

            var nodeLibs = await db.Libraries.AsNoTracking()
                .Where(l => l.StorageNodeId == node.Id)
                .ToListAsync(ct);

            var libsToScan = new HashSet<Guid>();
            foreach (var ev in changes.Events)
            {
                if (ev.EventType is not ("Created" or "Renamed")) continue;
                foreach (var lib in nodeLibs)
                {
                    if (StoragePathGuard.IsWithinDirectory(ev.FullPath, lib.Path))
                        libsToScan.Add(lib.Id);
                }
            }

            if (libsToScan.Count > 0)
            {
                var scanner = _services.GetRequiredService<LibraryScannerService>();
                foreach (var libId in libsToScan)
                {
                    _logger.LogInformation("Remote StorageNode {Node} reported file changes; queueing scan for library {LibraryId}", node.Name, libId);
                    await scanner.StartScanInBackground(libId);
                }
            }
        }
        catch { }
    }

    private void MarkOffline(Guid id)
    {
        _nodeStates.AddOrUpdate(
            id,
            _ => new CachedStorageNodeState(null, null),
            (_, old) => old.Telemetry is not null
                ? old with { Telemetry = old.Telemetry with { Online = false } }
                : old);
    }

    /// <summary>
    /// Chooses which StorageNode (or null for Local Server) should store a newly produced upscale output or downloaded import.
    /// </summary>
    public async Task<Guid?> SelectTargetNodeForWriteAsync(
        Guid? sourceStorageNodeId,
        bool forUpscale,
        CancellationToken ct = default)
    {
        var (mode, pinnedId, _) = await GetClusterSettingsAsync(ct);
        if (mode == StorageWritePlacementMode.LocalServer)
            return null;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var nodes = await db.StorageNodes.AsNoTracking()
            .Where(n => n.IsEnabled && (forUpscale ? n.AllowUpscaleOutputs : n.AllowDownloadImports))
            .OrderBy(n => n.Priority)
            .ToListAsync(ct);

        if (nodes.Any(n => !_nodeStates.ContainsKey(n.Id)))
            await RefreshAllNodesNowAsync(ct);

        bool IsOnline(StorageNode n) =>
            _nodeStates.TryGetValue(n.Id, out var st) && st.Telemetry is { Online: true };

        if (mode == StorageWritePlacementMode.SameAsSource)
        {
            if (sourceStorageNodeId is null)
                return null;

            var match = nodes.FirstOrDefault(n => n.Id == sourceStorageNodeId.Value && IsOnline(n));
            if (match is not null)
                return match.Id;

            // Fall back to MostFreeSpace node or local server if source node is read-only/unavailable
            mode = StorageWritePlacementMode.MostFreeSpace;
        }

        if (mode == StorageWritePlacementMode.PinnedNode && pinnedId.HasValue)
        {
            var pinned = nodes.FirstOrDefault(n => n.Id == pinnedId.Value && IsOnline(n));
            if (pinned is not null)
                return pinned.Id;
        }

        if (mode == StorageWritePlacementMode.MostFreeSpace)
        {
            var cfg = await _settings.GetSettingsAsync();
            var (localFree, _) = StorageMediaInspector.TryGetDriveSpace(cfg.ManagedOutputDir);
            long bestFree = localFree ?? 0;
            Guid? bestId = null;

            foreach (var n in nodes)
            {
                if (!IsOnline(n)) continue;
                var tel = _nodeStates[n.Id].Telemetry!;
                if (tel.TotalFreeBytes > bestFree)
                {
                    bestFree = tel.TotalFreeBytes;
                    bestId = n.Id;
                }
            }
            return bestId;
        }

        return null;
    }

    public async Task<List<DiscoveredStorageNodeDto>> DiscoverLanNodesAsync(CancellationToken ct = default)
    {
        var found = new Dictionary<string, DiscoveredStorageNodeDto>(StringComparer.OrdinalIgnoreCase);
        using var udp = new UdpClient { EnableBroadcast = true };
        udp.Client.ReceiveTimeout = 1200;

        var probe = Encoding.UTF8.GetBytes("LuminaStorageDiscover");
        await udp.SendAsync(probe, probe.Length, new IPEndPoint(IPAddress.Broadcast, 7361));

        var deadline = DateTime.UtcNow.AddMilliseconds(1300);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            try
            {
                using var rCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                rCts.CancelAfter(350);
                var res = await udp.ReceiveAsync(rCts.Token);
                var json = Encoding.UTF8.GetString(res.Buffer);
                var dto = JsonSerializer.Deserialize<DiscoveredStorageNodeDto>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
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
                _logger.LogDebug("Storage telemetry poll error: {Msg}", ex.Message);
            }

            try
            {
                await _signal.WaitAsync(_enabledNodeCount > 0 ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(60), stoppingToken);
            }
            catch (OperationCanceledException) { break; }
        }
    }
}
