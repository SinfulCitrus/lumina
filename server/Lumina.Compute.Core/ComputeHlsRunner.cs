using System.Collections.Concurrent;
using System.Diagnostics;

namespace Lumina.Compute.Core;

public sealed class ComputeHlsSession
{
    public string SessionId { get; init; } = string.Empty;
    public string Quality { get; init; } = "1080p";
    public string OutputDir { get; init; } = string.Empty;
    public bool UsingNvenc { get; init; }
    public Process? Process { get; set; }
    public DateTime LastAccessed { get; set; } = DateTime.UtcNow;
}

public sealed class ComputeHlsRunner : IDisposable
{
    private readonly string _cacheRoot;
    private readonly ConcurrentDictionary<string, ComputeHlsSession> _sessions = new();

    public ComputeHlsRunner(string cacheRoot)
    {
        _cacheRoot = cacheRoot;
        Directory.CreateDirectory(_cacheRoot);
    }

    public async Task<ComputeHlsSession> StartOrGetSessionAsync(
        string sessionId,
        string sourceFileOrUrl,
        string quality,
        int audioTrackIndex,
        ComputeToolsConfig tools,
        bool nvencAvailable,
        CancellationToken ct)
    {
        if (_sessions.TryGetValue(sessionId, out var existing))
        {
            existing.LastAccessed = DateTime.UtcNow;
            return existing;
        }

        var safeAudio = Math.Max(0, audioTrackIndex);
        var outDir = Path.Combine(_cacheRoot, Path.GetFileName(sessionId));
        Directory.CreateDirectory(outDir);

        var useNvenc = nvencAvailable && !string.Equals(tools.HardwareAccelMode, "cpu", StringComparison.OrdinalIgnoreCase);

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

        var playlistPath = Path.Combine(outDir, "index.m3u8");
        var segmentPattern = Path.Combine(outDir, "seg_%05d.ts");
        var inputArgs = ComputeUpscaleEngines.BuildInputArgs(sourceFileOrUrl);

        var args = $"-y {inputArgs} -map 0:v:0 -map 0:a:{safeAudio}? " +
                   $"-vf \"{scaleFilter}\" {videoCodecArgs} -pix_fmt yuv420p -g 48 -sc_threshold 0 " +
                   $"-c:a aac -b:a 192k -ac 2 " +
                   $"-f hls -hls_time 4 -hls_list_size 0 -hls_flags independent_segments " +
                   $"-hls_segment_filename \"{segmentPattern}\" \"{playlistPath}\"";

        var psi = new ProcessStartInfo
        {
            FileName = tools.FfmpegPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };

        var proc = new Process { StartInfo = psi };
        proc.Start();

        _ = Task.Run(async () =>
        {
            try
            {
                while (!proc.HasExited && await proc.StandardError.ReadLineAsync() is not null) { }
            }
            catch { }
        });

        var session = new ComputeHlsSession
        {
            SessionId = sessionId,
            Quality = quality,
            OutputDir = outDir,
            UsingNvenc = useNvenc,
            Process = proc
        };
        _sessions[sessionId] = session;

        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (File.Exists(playlistPath) && File.Exists(Path.Combine(outDir, "seg_00000.ts")))
                break;
            if (proc.HasExited) break;
            await Task.Delay(200, ct);
        }

        return session;
    }

    public string? GetSegmentPath(string sessionId, string fileName)
    {
        var safeFile = Path.GetFileName(fileName);
        if (_sessions.TryGetValue(sessionId, out var session))
        {
            session.LastAccessed = DateTime.UtcNow;
            var full = Path.Combine(session.OutputDir, safeFile);
            return File.Exists(full) ? full : null;
        }
        return null;
    }

    public void StopSession(string sessionId)
    {
        if (_sessions.TryRemove(sessionId, out var s))
            Cleanup(s);
    }

    public void EvictStale(TimeSpan maxIdle)
    {
        var cutoff = DateTime.UtcNow - maxIdle;
        foreach (var kv in _sessions)
        {
            if (kv.Value.LastAccessed < cutoff && _sessions.TryRemove(kv.Key, out var stale))
                Cleanup(stale);
        }
    }

    private static void Cleanup(ComputeHlsSession session)
    {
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
            if (Directory.Exists(session.OutputDir))
                Directory.Delete(session.OutputDir, recursive: true);
        }
        catch { }
    }

    public void Dispose()
    {
        foreach (var kv in _sessions)
            Cleanup(kv.Value);
        _sessions.Clear();
    }
}
