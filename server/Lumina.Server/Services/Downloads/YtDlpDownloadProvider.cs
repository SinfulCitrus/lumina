using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lumina.Server.DTOs;
using Lumina.Server.Models;

namespace Lumina.Server.Services.Downloads;

public partial class YtDlpDownloadProvider : IDownloadProvider
{
    private readonly SettingsService _settings;
    private readonly DownloadPolicyService _policyService;
    private readonly HttpClient _http;
    private readonly ILogger<YtDlpDownloadProvider> _logger;
    private readonly ConcurrentDictionary<Guid, ActiveYtDlpJob> _active = new();

    public DownloadMethod Method => DownloadMethod.YtDlp;

    public YtDlpDownloadProvider(
        SettingsService settings,
        DownloadPolicyService policyService,
        HttpClient http,
        ILogger<YtDlpDownloadProvider> logger)
    {
        _settings = settings;
        _policyService = policyService;
        _http = http;
        _logger = logger;
    }

    private sealed class ActiveYtDlpJob
    {
        public CancellationTokenSource Cts { get; } = new();
        public DownloadProgressSnapshot Snapshot { get; set; } = new(DownloadStatus.Downloading, 0, 0, 0, 0, 0, 0, 0, 0, null, 0);
    }

    public async Task<YtDlpProbeResponse> ProbeUrlAsync(string rawUrl, CancellationToken ct = default)
    {
        var (valid, err, uri) = await DownloadSecurityValidator.ValidateExternalHttpUrlAsync(rawUrl, ct: ct);
        if (!valid || uri is null)
            throw new InvalidOperationException(err ?? "Invalid URL.");

        var policy = await _policyService.GetPolicyAsync(ct);
        if (!File.Exists(policy.YtDlpPath))
            throw new InvalidOperationException("yt-dlp is not installed yet. Click 'Install yt-dlp' in Downloads or run scripts/setup-ytdlp.ps1.");

        var res = await ProcessRunner.RunCaptureAsync(
            policy.YtDlpPath,
            $"--dump-single-json --no-playlist --no-warnings \"{uri.AbsoluteUri}\"",
            timeout: TimeSpan.FromSeconds(30),
            cancellationToken: ct);

        if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
            throw new InvalidOperationException($"Could not inspect URL: {res.StdErr.Trim()}");

        using var doc = JsonDocument.Parse(res.StdOut);
        var root = doc.RootElement;
        var title = root.TryGetProperty("title", out var t) ? t.GetString() ?? "Video" : "Video";
        var uploader = root.TryGetProperty("uploader", out var u) ? u.GetString() : null;
        double? duration = root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : null;
        var thumb = root.TryGetProperty("thumbnail", out var th) ? th.GetString() : null;

        var heights = new SortedSet<int>();
        if (root.TryGetProperty("formats", out var fmts) && fmts.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fmts.EnumerateArray())
            {
                if (f.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number)
                {
                    var hv = h.GetInt32();
                    if (hv >= 360) heights.Add(hv);
                }
            }
        }

        var available = heights.Reverse().Take(5).Select(h => $"{h}p").ToList();
        if (available.Count == 0) available = ["1080p", "720p"];

        return new YtDlpProbeResponse(title, uploader, duration, thumb, available);
    }

    public async Task<string> InstallYtDlpAsync(CancellationToken ct = default)
    {
        var destPath = _policyService.ResolveBundledYtDlp();
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

        using var req = new HttpRequestMessage(HttpMethod.Get, "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe");
        req.Headers.UserAgent.ParseAdd("LuminaMediaServer/2.0");
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        var tmpPath = destPath + ".tmp";
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(tmpPath))
        {
            await src.CopyToAsync(dst, ct);
        }
        File.Move(tmpPath, destPath, overwrite: true);
        await _policyService.UpdatePolicyAsync(new UpdateDownloadPolicyRequest(YtDlpPath: destPath), ct);
        return destPath;
    }

    public async Task StartAsync(DownloadJob job, DownloadPolicyDto policy, IPAddress? vpnBindIp, CancellationToken ct)
    {
        var (valid, err, uri) = await DownloadSecurityValidator.ValidateExternalHttpUrlAsync(job.SourceUri, ct: ct);
        if (!valid || uri is null)
            throw new InvalidOperationException(err ?? "Invalid URL.");

        if (!File.Exists(policy.YtDlpPath))
            throw new InvalidOperationException("yt-dlp.exe is not installed. Click 'Install yt-dlp' in the Add Download modal.");

        Directory.CreateDirectory(job.StagingPath);
        if (_active.TryRemove(job.Id, out var old))
        {
            old.Cts.Cancel();
            old.Cts.Dispose();
        }

        var state = new ActiveYtDlpJob();
        _active[job.Id] = state;

        var appSettings = await _settings.GetSettingsAsync();
        var ffmpegDir = Path.GetDirectoryName(appSettings.FfmpegPath) ?? "";

        _ = Task.Run(() => RunYtDlpAsync(job, uri, policy, ffmpegDir, state), CancellationToken.None);
    }

    private async Task RunYtDlpAsync(DownloadJob job, Uri uri, DownloadPolicyDto policy, string ffmpegDir, ActiveYtDlpJob state)
    {
        var ct = state.Cts.Token;
        try
        {
            var quality = job.YtDlpQuality ?? policy.YtDlpDefaultQuality;
            var container = (job.YtDlpContainer ?? policy.YtDlpPreferredContainer).ToLowerInvariant();
            if (container is not ("mp4" or "mkv")) container = "mp4";

            var formatSelector = quality switch
            {
                "2160p" => "bestvideo[height<=2160]+bestaudio/best[height<=2160]/best",
                "1080p" => "bestvideo[height<=1080]+bestaudio/best[height<=1080]/best",
                "720p" => "bestvideo[height<=720]+bestaudio/best[height<=720]/best",
                _ => "bestvideo+bestaudio/best"
            };

            var outTemplate = Path.Combine(job.StagingPath, "%(title).120s.%(ext)s");
            var args = $"--newline --no-playlist --no-warnings -f \"{formatSelector}\" --merge-output-format {container} " +
                       $"--progress-template \"download:LUMINA_PROG|%(progress._percent_str)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.speed)s|%(progress.eta)s\" " +
                       $"-o \"{outTemplate}\"";

            if (!string.IsNullOrWhiteSpace(ffmpegDir) && Directory.Exists(ffmpegDir))
                args += $" --ffmpeg-location \"{ffmpegDir}\"";
            if (policy.MaxDownloadSpeedKbps > 0)
                args += $" --limit-rate {policy.MaxDownloadSpeedKbps}K";

            args += $" \"{uri.AbsoluteUri}\"";

            var errLines = new List<string>();
            var exitCode = await ProcessRunner.RunStreamingAsync(
                policy.YtDlpPath,
                args,
                onStdOut: line =>
                {
                    if (!line.StartsWith("LUMINA_PROG|", StringComparison.Ordinal)) return;
                    var parts = line.Split('|');
                    if (parts.Length < 6) return;

                    var pctMatch = PercentRegex().Match(parts[1]);
                    var pct = pctMatch.Success && double.TryParse(pctMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var p) ? p : state.Snapshot.ProgressPercent;
                    long.TryParse(parts[2], out var dlBytes);
                    long.TryParse(parts[3], out var totalBytes);
                    double.TryParse(parts[4], CultureInfo.InvariantCulture, out var speed);
                    double.TryParse(parts[5], CultureInfo.InvariantCulture, out var eta);

                    state.Snapshot = new DownloadProgressSnapshot(
                        DownloadStatus.Downloading,
                        Math.Clamp(Math.Round(pct, 2), 0, 99.5),
                        dlBytes,
                        Math.Max(totalBytes, dlBytes),
                        0,
                        (long)Math.Max(0, speed),
                        0, 0, 0,
                        eta > 0 ? eta : null,
                        0,
                        StatusMessage: "Downloading via yt-dlp...");
                },
                onStdErr: line =>
                {
                    if (errLines.Count < 20) errLines.Add(line);
                },
                cancellationToken: ct);

            if (exitCode != 0)
                throw new InvalidOperationException($"yt-dlp failed (exit {exitCode}): {string.Join(" | ", errLines.TakeLast(3))}");

            var firstFile = Directory.GetFiles(job.StagingPath)
                .FirstOrDefault(DownloadSecurityValidator.IsAllowedVideo);
            var size = firstFile is not null ? new FileInfo(firstFile).Length : state.Snapshot.DownloadedBytes;

            state.Snapshot = new DownloadProgressSnapshot(
                DownloadStatus.PostProcessing, 100, size, size, 0, 0, 0, 0, 0, 0, 0,
                ResolvedName: firstFile is not null ? Path.GetFileNameWithoutExtension(firstFile) : null);
        }
        catch (OperationCanceledException)
        {
            state.Snapshot = state.Snapshot with { Status = DownloadStatus.Paused, DownloadSpeedBytesPerSec = 0 };
        }
        catch (Exception ex)
        {
            _logger.LogWarning("yt-dlp download failed: {Msg}", ex.Message);
            state.Snapshot = state.Snapshot with { Status = DownloadStatus.Failed, DownloadSpeedBytesPerSec = 0, ErrorMessage = ex.Message };
        }
    }

    public Task PauseAsync(DownloadJob job, CancellationToken ct)
    {
        if (_active.TryGetValue(job.Id, out var state)) state.Cts.Cancel();
        return Task.CompletedTask;
    }

    public Task ResumeAsync(DownloadJob job, DownloadPolicyDto policy, IPAddress? vpnBindIp, CancellationToken ct) =>
        StartAsync(job, policy, vpnBindIp, ct);

    public Task CancelAsync(DownloadJob job, bool deleteFiles, CancellationToken ct)
    {
        if (_active.TryRemove(job.Id, out var state))
        {
            state.Cts.Cancel();
            state.Cts.Dispose();
        }
        if (deleteFiles && Directory.Exists(job.StagingPath))
        {
            try { Directory.Delete(job.StagingPath, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    }

    public Task<DownloadProgressSnapshot?> PollProgressAsync(DownloadJob job, CancellationToken ct) =>
        Task.FromResult(_active.TryGetValue(job.Id, out var state) ? state.Snapshot : null);

    public Task<List<DownloadFileEntryDto>> GetFilesAsync(DownloadJob job, CancellationToken ct) =>
        Task.FromResult(new List<DownloadFileEntryDto>());

    public Task SetSelectedFilesAsync(DownloadJob job, List<int> selectedIndices, bool blockDangerous, CancellationToken ct) =>
        Task.CompletedTask;

    public Task ApplySpeedLimitsAsync(int maxDownloadKbps, int maxUploadKbps, CancellationToken ct) =>
        Task.CompletedTask;

    [GeneratedRegex(@"(\d+(?:\.\d+)?)%")]
    private static partial Regex PercentRegex();
}
