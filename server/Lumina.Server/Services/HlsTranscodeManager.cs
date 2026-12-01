using System.Collections.Concurrent;
using System.Diagnostics;
using Lumina.Compute.Core;
using Lumina.Server.Services.Compute;
using Lumina.Server.Services.Storage;

namespace Lumina.Server.Services;

public class HlsSession
{
    public string SessionId { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public Guid VersionId { get; init; }
    public string Quality { get; init; } = "1080p";
    public string OutputDir { get; init; } = string.Empty;
    public Process? Process { get; set; }
    public DateTime LastAccessed { get; set; } = DateTime.UtcNow;

    // Remote GPU offload properties (null when running locally)
    public string? RemoteNodeBaseUrl { get; set; }
    public string? RemoteNodeApiKey { get; set; }
    public string? RemoteSessionId { get; set; }
}

public class HlsTranscodeManager : BackgroundService
{
    private readonly SettingsService _settings;
    private readonly ComputeNodeRegistry _computeRegistry;
    private readonly RemoteComputeClient _remoteCompute;
    private readonly StorageAccessService _storageAccess;
    private readonly ILogger<HlsTranscodeManager> _logger;
    private readonly ConcurrentDictionary<string, HlsSession> _sessions = new();

    public HlsTranscodeManager(
        SettingsService settings,
        ComputeNodeRegistry computeRegistry,
        RemoteComputeClient remoteCompute,
        StorageAccessService storageAccess,
        ILogger<HlsTranscodeManager> logger)
    {
        _settings = settings;
        _computeRegistry = computeRegistry;
        _remoteCompute = remoteCompute;
        _storageAccess = storageAccess;
        _logger = logger;
    }

    public async Task<HlsSession> GetOrStartSessionAsync(
        Guid versionId,
        string sourceFilePath,
        string quality,
        int audioTrackIndex,
        CancellationToken ct,
        string? requestBaseUrl = null,
        Guid? sourceStorageNodeId = null)
    {
        var safeAudio = Math.Max(0, audioTrackIndex);
        var key = $"{versionId:N}_{quality}_a{safeAudio}";
        if (_sessions.TryGetValue(key, out var existing))
        {
            existing.LastAccessed = DateTime.UtcNow;
            return existing;
        }

        string? directSourceUrl = null;
        if (sourceStorageNodeId.HasValue)
            directSourceUrl = await _storageAccess.BuildSignedReadUrlAsync(sourceStorageNodeId.Value, sourceFilePath, TimeSpan.FromHours(6), ct);

        // Try offloading live HLS transcode to highest-priority online remote GPU node
        var remoteNode = await _computeRegistry.SelectNodeForWorkloadAsync(ComputeWorkloadType.HlsTranscoding, ct: ct);
        if (remoteNode is not null)
        {
            try
            {
                var remoteStarted = await _remoteCompute.StartRemoteHlsAsync(
                    remoteNode, key, versionId, sourceFilePath, quality, safeAudio, requestBaseUrl, ct, directSourceUrl);

                var remoteSession = new HlsSession
                {
                    SessionId = key,
                    VersionId = versionId,
                    Quality = quality,
                    RemoteNodeBaseUrl = remoteNode.BaseUrl,
                    RemoteNodeApiKey = remoteNode.ApiKey,
                    RemoteSessionId = remoteStarted.SessionId
                };
                _sessions[key] = remoteSession;
                _logger.LogInformation("Offloaded HLS session {SessionId} to GPU node {Node}", key, remoteNode.Name);
                return remoteSession;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Remote HLS offload to {Node} failed; falling back to local transcode.", remoteNode.Name);
            }
        }

        var localFfmpegInput = directSourceUrl ?? sourceFilePath;

        var session = new HlsSession
        {
            SessionId = key,
            VersionId = versionId,
            Quality = quality,
            OutputDir = Path.Combine(_settings.HlsCacheDir, key)
        };

        Directory.CreateDirectory(session.OutputDir);

        var cfg = await _settings.GetSettingsAsync();
        var tools = await _settings.GetToolStatusAsync();
        var useNvenc = tools.NvencAvailable && !string.Equals(cfg.HardwareAccelMode, "cpu", StringComparison.OrdinalIgnoreCase);

        var (scaleFilter, bitrate) = quality.ToLowerInvariant() switch
        {
            "480p" => ("scale=-2:480", "1500k"),
            "720p" => ("scale=-2:720", "3500k"),
            "1080p" => ("scale=-2:1080", "7000k"),
            _ => ("scale=-2:min(ih\\,2160)", "14000k")
        };

        var videoCodecArgs = useNvenc
            ? $"-c:v h264_nvenc -preset p4 -tune ll -rc vbr -b:v {bitrate} -maxrate {bitrate}"
            : $"-c:v libx264 -preset veryfast -crf 22 -maxrate {bitrate}";

        var playlistPath = Path.Combine(session.OutputDir, "index.m3u8");
        var segmentPattern = Path.Combine(session.OutputDir, "seg_%05d.ts");

        var args = $"-y -i \"{localFfmpegInput}\" -map 0:v:0 -map 0:a:{safeAudio}? " +
                   $"-vf \"{scaleFilter}\" {videoCodecArgs} -pix_fmt yuv420p -g 48 -sc_threshold 0 " +
                   $"-c:a aac -b:a 192k -ac 2 " +
                   $"-f hls -hls_time 4 -hls_list_size 0 -hls_flags independent_segments " +
                   $"-hls_segment_filename \"{segmentPattern}\" \"{playlistPath}\"";

        var psi = new ProcessStartInfo
        {
            FileName = cfg.FfmpegPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };

        var proc = new Process { StartInfo = psi };
        proc.Start();
        // Drain stderr so the FFmpeg process never deadlocks
        _ = Task.Run(async () =>
        {
            try
            {
                while (!proc.HasExited)
                {
                    var line = await proc.StandardError.ReadLineAsync();
                    if (line is null) break;
                }
            }
            catch { }
        });

        session.Process = proc;
        _sessions[key] = session;

        // Wait up to 12 seconds for the playlist + first segment to appear
        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (File.Exists(playlistPath) && File.Exists(Path.Combine(session.OutputDir, "seg_00000.ts")))
                break;
            if (proc.HasExited) break;
            await Task.Delay(200, ct);
        }

        return session;
    }

    public string? GetSessionFilePath(string sessionId, string fileName)
    {
        // Sanitize fileName to prevent path traversal
        var safeName = Path.GetFileName(fileName);
        if (_sessions.TryGetValue(sessionId, out var session))
        {
            session.LastAccessed = DateTime.UtcNow;
            if (session.RemoteNodeBaseUrl is not null) return null;
            var full = Path.Combine(session.OutputDir, safeName);
            return File.Exists(full) ? full : null;
        }
        return null;
    }

    public async Task<(bool IsRemote, byte[] Bytes, string ContentType)?> TryGetRemoteSessionFileAsync(
        string sessionId,
        string fileName,
        CancellationToken ct)
    {
        if (!_sessions.TryGetValue(sessionId, out var session) ||
            string.IsNullOrWhiteSpace(session.RemoteNodeBaseUrl) ||
            string.IsNullOrWhiteSpace(session.RemoteNodeApiKey) ||
            string.IsNullOrWhiteSpace(session.RemoteSessionId))
        {
            return null;
        }

        session.LastAccessed = DateTime.UtcNow;
        var res = await _remoteCompute.FetchRemoteHlsFileAsync(
            session.RemoteNodeBaseUrl,
            session.RemoteNodeApiKey,
            session.RemoteSessionId,
            fileName,
            ct);
        return res.Found ? (true, res.Bytes, res.ContentType) : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            var cutoff = DateTime.UtcNow.AddMinutes(-10);
            foreach (var kv in _sessions)
            {
                if (kv.Value.LastAccessed < cutoff)
                {
                    if (_sessions.TryRemove(kv.Key, out var stale))
                        CleanupSession(stale);
                }
            }
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var kv in _sessions)
            CleanupSession(kv.Value);
        _sessions.Clear();
        return base.StopAsync(cancellationToken);
    }

    private void CleanupSession(HlsSession session)
    {
        if (!string.IsNullOrWhiteSpace(session.RemoteNodeBaseUrl) &&
            !string.IsNullOrWhiteSpace(session.RemoteNodeApiKey) &&
            !string.IsNullOrWhiteSpace(session.RemoteSessionId))
        {
            _ = _remoteCompute.StopRemoteHlsAsync(session.RemoteNodeBaseUrl, session.RemoteNodeApiKey, session.RemoteSessionId);
        }

        try
        {
            if (session.Process is { HasExited: false })
                session.Process.Kill(entireProcessTree: true);
        }
        catch { }

        try { session.Process?.Dispose(); }
        catch { }

        try
        {
            if (!string.IsNullOrWhiteSpace(session.OutputDir) && Directory.Exists(session.OutputDir))
                Directory.Delete(session.OutputDir, recursive: true);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to clean HLS session dir {Dir}", session.OutputDir);
        }
    }
}
