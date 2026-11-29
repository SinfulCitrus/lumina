using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Connections;

namespace Lumina.Server.Services.Downloads;

public class MonoTorrentProvider : IDownloadProvider, IAsyncDisposable
{
    private readonly DownloadPolicyService _policyService;
    private readonly ILogger<MonoTorrentProvider> _logger;
    private readonly SemaphoreSlim _engineLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, TorrentManager> _managers = new();
    private readonly ConcurrentDictionary<Guid, bool> _metadataSanitized = new();

    private ClientEngine? _engine;
    private IPAddress? _boundIp;
    private bool _boundDisableUpnp;
    private bool _boundDisableLpd;
    private bool _boundForceEncryption;
    private bool _boundDisableIpv6;

    public DownloadMethod Method => DownloadMethod.TorrentBuiltIn;

    public MonoTorrentProvider(DownloadPolicyService policyService, ILogger<MonoTorrentProvider> logger)
    {
        _policyService = policyService;
        _logger = logger;
    }

    public static TorrentInspectResponse InspectTorrentBytes(byte[] torrentBytes, bool blockDangerous)
    {
        var torrent = Torrent.Load(torrentBytes);
        var files = torrent.Files.Select((f, idx) =>
        {
            var isDangerous = DownloadSecurityValidator.IsBlockedDangerousFile(f.Path);
            var isMedia = DownloadSecurityValidator.IsAllowedMediaOrSubtitle(f.Path);
            return new DownloadFileEntryDto(
                Index: idx,
                Path: f.Path,
                SizeBytes: f.Length,
                ProgressPercent: 0,
                Selected: (!blockDangerous || !isDangerous) && isMedia,
                IsBlockedDangerous: isDangerous,
                IsMediaOrSubtitle: isMedia);
        }).ToList();

        return new TorrentInspectResponse(
            Name: torrent.Name,
            InfoHash: torrent.InfoHashes.V1OrV2.ToHex(),
            TotalBytes: torrent.Size,
            Files: files);
    }

    private async Task<ClientEngine> EnsureEngineAsync(DownloadPolicyDto policy, IPAddress? vpnBindIp, CancellationToken ct)
    {
        await _engineLock.WaitAsync(ct);
        try
        {
            var needsRecreate = _engine is null
                || !Equals(_boundIp, vpnBindIp)
                || _boundDisableUpnp != policy.DisableUpnpOnVpn
                || _boundDisableLpd != policy.DisableLpdOnVpn
                || _boundForceEncryption != policy.ForceTorrentEncryption
                || _boundDisableIpv6 != policy.DisableIpv6Torrents;

            if (!needsRecreate && _engine is not null)
                return _engine;

            if (_engine is not null)
            {
                await _engine.StopAllAsync();
                _engine.Dispose();
                _engine = null;
                _managers.Clear();
            }

            var port = policy.RandomizeListenPort
                ? Random.Shared.Next(49152, 65000)
                : policy.ListenPort;

            var listenIp = (policy.RequireVpnForTorrents && vpnBindIp is not null)
                ? vpnBindIp
                : IPAddress.Any;

            var listenEndpoints = new Dictionary<string, IPEndPoint>
            {
                ["ipv4"] = new IPEndPoint(listenIp, port)
            };
            if (!policy.DisableIpv6Torrents)
            {
                listenEndpoints["ipv6"] = new IPEndPoint(IPAddress.IPv6Any, port);
            }

            var encryption = policy.ForceTorrentEncryption
                ? new List<EncryptionType> { EncryptionType.RC4Full, EncryptionType.RC4Header }
                : new List<EncryptionType> { EncryptionType.RC4Full, EncryptionType.RC4Header, EncryptionType.PlainText };

            var builder = new EngineSettingsBuilder
            {
                CacheDirectory = _policyService.EngineCacheDir,
                AutoSaveLoadFastResume = true,
                AutoSaveLoadDhtCache = policy.EnableDht,
                AllowPortForwarding = !policy.DisableUpnpOnVpn,
                AllowLocalPeerDiscovery = !policy.DisableLpdOnVpn,
                AllowedEncryption = encryption,
                ListenEndPoints = listenEndpoints,
                DhtEndPoint = policy.EnableDht ? new IPEndPoint(listenIp, port) : null,
                MaximumDownloadRate = policy.MaxDownloadSpeedKbps * 1024,
                MaximumUploadRate = policy.MaxUploadSpeedKbps * 1024
            };

            _engine = new ClientEngine(builder.ToSettings());
            _boundIp = vpnBindIp;
            _boundDisableUpnp = policy.DisableUpnpOnVpn;
            _boundDisableLpd = policy.DisableLpdOnVpn;
            _boundForceEncryption = policy.ForceTorrentEncryption;
            _boundDisableIpv6 = policy.DisableIpv6Torrents;

            _logger.LogInformation(
                "MonoTorrent engine initialized (Bind={Ip}:{Port}, EncryptedOnly={Enc}, UPnP={Upnp}, LPD={Lpd}, IPv6={Ipv6})",
                listenIp, port, policy.ForceTorrentEncryption, !policy.DisableUpnpOnVpn, !policy.DisableLpdOnVpn, !policy.DisableIpv6Torrents);

            return _engine;
        }
        finally
        {
            _engineLock.Release();
        }
    }

    public async Task StartAsync(DownloadJob job, DownloadPolicyDto policy, IPAddress? vpnBindIp, CancellationToken ct)
    {
        var engine = await EnsureEngineAsync(policy, vpnBindIp, ct);
        Directory.CreateDirectory(job.StagingPath);

        if (_managers.TryGetValue(job.Id, out var existing))
        {
            if (existing.State is TorrentState.Stopped or TorrentState.Paused)
                await existing.StartAsync();
            return;
        }

        var settings = new TorrentSettingsBuilder
        {
            AllowDht = policy.EnableDht,
            AllowPeerExchange = true,
            AllowInitialSeeding = false
        }.ToSettings();

        TorrentManager manager;
        if (!string.IsNullOrWhiteSpace(job.TorrentFilePath) && File.Exists(job.TorrentFilePath))
        {
            var torrent = await Torrent.LoadAsync(job.TorrentFilePath);
            manager = await engine.AddAsync(torrent, job.StagingPath, settings);
            job.InfoHash = torrent.InfoHashes.V1OrV2.ToHex();
            if (string.IsNullOrWhiteSpace(job.Name)) job.Name = torrent.Name;
        }
        else if (!string.IsNullOrWhiteSpace(job.SourceUri) && job.SourceUri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            var magnet = MagnetLink.Parse(job.SourceUri);
            manager = await engine.AddAsync(magnet, job.StagingPath, settings);
            job.InfoHash = magnet.InfoHashes.V1OrV2.ToHex();
            if (string.IsNullOrWhiteSpace(job.Name) && !string.IsNullOrWhiteSpace(magnet.Name))
                job.Name = magnet.Name;
        }
        else
        {
            throw new InvalidOperationException("No valid magnet link or .torrent file provided.");
        }

        _managers[job.Id] = manager;
        _metadataSanitized[job.Id] = false;

        if (manager.HasMetadata)
        {
            await ApplyInitialFilePrioritiesAsync(job, manager, policy.BlockDangerousExtensions);
        }

        await manager.StartAsync();
    }

    private async Task ApplyInitialFilePrioritiesAsync(DownloadJob job, TorrentManager manager, bool blockDangerous)
    {
        List<int>? selected = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(job.SelectedFilesJson) && job.SelectedFilesJson != "[]")
                selected = JsonSerializer.Deserialize<List<int>>(job.SelectedFilesJson);
        }
        catch { /* ignore malformed */ }

        for (int i = 0; i < manager.Files.Count; i++)
        {
            var file = manager.Files[i];
            if (blockDangerous && DownloadSecurityValidator.IsBlockedDangerousFile(file.Path))
            {
                await manager.SetFilePriorityAsync(file, Priority.DoNotDownload);
                continue;
            }
            if (selected is not null && selected.Count > 0)
            {
                await manager.SetFilePriorityAsync(file, selected.Contains(i) ? Priority.Normal : Priority.DoNotDownload);
            }
        }
        _metadataSanitized[job.Id] = true;
    }

    public async Task PauseAsync(DownloadJob job, CancellationToken ct)
    {
        if (_managers.TryGetValue(job.Id, out var mgr))
            await mgr.PauseAsync();
    }

    public async Task ResumeAsync(DownloadJob job, DownloadPolicyDto policy, IPAddress? vpnBindIp, CancellationToken ct)
    {
        if (_managers.TryGetValue(job.Id, out var mgr))
            await mgr.StartAsync();
        else
            await StartAsync(job, policy, vpnBindIp, ct);
    }

    public async Task CancelAsync(DownloadJob job, bool deleteFiles, CancellationToken ct)
    {
        if (_managers.TryRemove(job.Id, out var mgr))
        {
            _metadataSanitized.TryRemove(job.Id, out _);
            try
            {
                await mgr.StopAsync();
                if (_engine is not null)
                    await _engine.RemoveAsync(mgr, deleteFiles ? RemoveMode.CacheDataAndDownloadedData : RemoveMode.CacheDataOnly);
            }
            catch (Exception ex)
            {
                _logger.LogDebug("Error removing torrent manager: {Msg}", ex.Message);
            }
        }
    }

    public async Task StopAllForVpnKillSwitchAsync()
    {
        foreach (var kv in _managers)
        {
            try
            {
                if (kv.Value.State is not TorrentState.Stopped and not TorrentState.Stopping)
                    await kv.Value.StopAsync();
            }
            catch { /* best effort immediate halt */ }
        }
    }

    public async Task<DownloadProgressSnapshot?> PollProgressAsync(DownloadJob job, CancellationToken ct)
    {
        if (!_managers.TryGetValue(job.Id, out var mgr))
            return null;

        if (mgr.HasMetadata && !_metadataSanitized.GetValueOrDefault(job.Id))
        {
            var policy = await _policyService.GetPolicyAsync(ct);
            await ApplyInitialFilePrioritiesAsync(job, mgr, policy.BlockDangerousExtensions);
        }

        var state = mgr.State switch
        {
            TorrentState.Metadata => DownloadStatus.ResolvingMetadata,
            TorrentState.Downloading or TorrentState.Hashing or TorrentState.HashingPaused => DownloadStatus.Downloading,
            TorrentState.Seeding => DownloadStatus.Seeding,
            TorrentState.Paused => DownloadStatus.Paused,
            TorrentState.Error => DownloadStatus.Failed,
            TorrentState.Stopped or TorrentState.Stopping => job.Status == DownloadStatus.PausedVpn ? DownloadStatus.PausedVpn : DownloadStatus.Paused,
            _ => DownloadStatus.Downloading
        };

        var totalBytes = mgr.Torrent?.Size ?? 0;
        var dlBytes = totalBytes > 0 ? (long)(totalBytes * (mgr.Progress / 100.0)) : mgr.Monitor.DataBytesReceived;
        var ulBytes = mgr.Monitor.DataBytesSent;
        var dlSpeed = mgr.Monitor.DownloadRate;
        var ulSpeed = mgr.Monitor.UploadRate;
        double? eta = dlSpeed > 0 && totalBytes > dlBytes
            ? (totalBytes - dlBytes) / (double)dlSpeed
            : null;
        var ratio = dlBytes > 0 ? Math.Round(ulBytes / (double)dlBytes, 3) : 0;

        return new DownloadProgressSnapshot(
            Status: state,
            ProgressPercent: Math.Round(mgr.Progress, 2),
            DownloadedBytes: dlBytes,
            TotalBytes: totalBytes,
            UploadedBytes: ulBytes,
            DownloadSpeedBytesPerSec: dlSpeed,
            UploadSpeedBytesPerSec: ulSpeed,
            Seeders: mgr.Peers.Seeds,
            Leechers: mgr.Peers.Leechs,
            EtaSeconds: eta,
            Ratio: ratio,
            ResolvedName: mgr.Torrent?.Name,
            ResolvedInfoHash: mgr.InfoHashes.V1OrV2.ToHex(),
            StatusMessage: mgr.State == TorrentState.Metadata ? "Fetching torrent metadata..." : null,
            ErrorMessage: mgr.Error?.Reason.ToString());
    }

    public Task<List<DownloadFileEntryDto>> GetFilesAsync(DownloadJob job, CancellationToken ct)
    {
        if (!_managers.TryGetValue(job.Id, out var mgr) || !mgr.HasMetadata)
            return Task.FromResult(new List<DownloadFileEntryDto>());

        var files = mgr.Files.Select((f, idx) => new DownloadFileEntryDto(
            Index: idx,
            Path: f.Path,
            SizeBytes: f.Length,
            ProgressPercent: Math.Round(f.Length > 0 ? (f.BytesDownloaded() / (double)f.Length) * 100.0 : 0, 1),
            Selected: f.Priority != Priority.DoNotDownload,
            IsBlockedDangerous: DownloadSecurityValidator.IsBlockedDangerousFile(f.Path),
            IsMediaOrSubtitle: DownloadSecurityValidator.IsAllowedMediaOrSubtitle(f.Path)
        )).ToList();

        return Task.FromResult(files);
    }

    public async Task SetSelectedFilesAsync(DownloadJob job, List<int> selectedIndices, bool blockDangerous, CancellationToken ct)
    {
        if (!_managers.TryGetValue(job.Id, out var mgr) || !mgr.HasMetadata)
            return;

        var set = selectedIndices.ToHashSet();
        for (int i = 0; i < mgr.Files.Count; i++)
        {
            var f = mgr.Files[i];
            var allow = set.Contains(i) && (!blockDangerous || !DownloadSecurityValidator.IsBlockedDangerousFile(f.Path));
            await mgr.SetFilePriorityAsync(f, allow ? Priority.Normal : Priority.DoNotDownload);
        }
    }

    public async Task ApplySpeedLimitsAsync(int maxDownloadKbps, int maxUploadKbps, CancellationToken ct)
    {
        if (_engine is null) return;
        var builder = new EngineSettingsBuilder(_engine.Settings)
        {
            MaximumDownloadRate = Math.Max(0, maxDownloadKbps) * 1024,
            MaximumUploadRate = Math.Max(0, maxUploadKbps) * 1024
        };
        await _engine.UpdateSettingsAsync(builder.ToSettings());
    }

    public async ValueTask DisposeAsync()
    {
        if (_engine is not null)
        {
            try { await _engine.StopAllAsync(); } catch { }
            _engine.Dispose();
            _engine = null;
        }
    }
}
