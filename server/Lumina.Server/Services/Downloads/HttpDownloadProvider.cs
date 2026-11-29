using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Lumina.Server.DTOs;
using Lumina.Server.Models;

namespace Lumina.Server.Services.Downloads;

public class HttpDownloadProvider : IDownloadProvider
{
    private readonly HttpClient _http;
    private readonly ILogger<HttpDownloadProvider> _logger;
    private readonly ConcurrentDictionary<Guid, ActiveHttpJob> _active = new();
    private volatile int _maxDownloadKbps;

    public bool AllowLoopbackForTests { get; set; }
    public DownloadMethod Method => DownloadMethod.DirectHttp;

    public HttpDownloadProvider(HttpClient http, ILogger<HttpDownloadProvider> logger)
    {
        _http = http;
        _http.Timeout = Timeout.InfiniteTimeSpan;
        _logger = logger;
    }

    private sealed class ActiveHttpJob
    {
        public CancellationTokenSource Cts { get; } = new();
        public DownloadProgressSnapshot Snapshot { get; set; } = new(DownloadStatus.Downloading, 0, 0, 0, 0, 0, 0, 0, 0, null, 0);
        public string? OutputFilePath { get; set; }
    }

    public async Task StartAsync(DownloadJob job, DownloadPolicyDto policy, IPAddress? vpnBindIp, CancellationToken ct)
    {
        var (valid, err, uri) = await DownloadSecurityValidator.ValidateExternalHttpUrlAsync(job.SourceUri, AllowLoopbackForTests, ct);
        if (!valid || uri is null)
            throw new InvalidOperationException(err ?? "Invalid download URL.");

        _maxDownloadKbps = policy.MaxDownloadSpeedKbps;
        Directory.CreateDirectory(job.StagingPath);

        if (_active.TryRemove(job.Id, out var old))
        {
            old.Cts.Cancel();
            old.Cts.Dispose();
        }

        var state = new ActiveHttpJob();
        _active[job.Id] = state;

        _ = Task.Run(() => RunDownloadAsync(job, uri, policy.BlockDangerousExtensions, state), CancellationToken.None);
    }

    private async Task RunDownloadAsync(DownloadJob job, Uri uri, bool blockDangerous, ActiveHttpJob state)
    {
        var ct = state.Cts.Token;
        try
        {
            var fileName = DownloadSecurityValidator.SanitizeFileName(
                string.IsNullOrWhiteSpace(job.Name) ? Path.GetFileName(uri.LocalPath) : job.Name);
            if (string.IsNullOrWhiteSpace(Path.GetExtension(fileName)))
            {
                var fromUrl = Path.GetFileName(uri.LocalPath);
                if (!string.IsNullOrWhiteSpace(Path.GetExtension(fromUrl)))
                    fileName = DownloadSecurityValidator.SanitizeFileName(fromUrl);
            }

            if (blockDangerous && DownloadSecurityValidator.IsBlockedDangerousFile(fileName))
                throw new InvalidOperationException($"Blocked dangerous file type: {Path.GetExtension(fileName)}");

            var destPath = DownloadSecurityValidator.ValidateSafeChildPath(job.StagingPath, fileName);
            var partPath = destPath + ".part";
            long existingBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd("LuminaMediaServer/2.0");
            if (existingBytes > 0)
                req.Headers.Range = new RangeHeaderValue(existingBytes, null);

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existingBytes > 0)
            {
                File.Move(partPath, destPath, overwrite: true);
                state.OutputFilePath = destPath;
                state.Snapshot = new DownloadProgressSnapshot(DownloadStatus.PostProcessing, 100, existingBytes, existingBytes, 0, 0, 0, 0, 0, 0, 0);
                return;
            }

            resp.EnsureSuccessStatusCode();

            // Check Content-Disposition filename if available
            var cdName = resp.Content.Headers.ContentDisposition?.FileNameStar ?? resp.Content.Headers.ContentDisposition?.FileName;
            if (!string.IsNullOrWhiteSpace(cdName))
            {
                cdName = DownloadSecurityValidator.SanitizeFileName(cdName.Trim('"'));
                if (blockDangerous && DownloadSecurityValidator.IsBlockedDangerousFile(cdName))
                    throw new InvalidOperationException($"Blocked dangerous file type from server: {Path.GetExtension(cdName)}");
                if (existingBytes == 0)
                {
                    destPath = DownloadSecurityValidator.ValidateSafeChildPath(job.StagingPath, cdName);
                    partPath = destPath + ".part";
                }
            }

            var isPartial = resp.StatusCode == HttpStatusCode.PartialContent;
            if (!isPartial) existingBytes = 0;

            var contentLen = resp.Content.Headers.ContentLength ?? 0;
            var totalBytes = isPartial ? existingBytes + contentLen : contentLen;

            await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(partPath, isPartial ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 65536, useAsync: true);

            var buffer = new byte[65536];
            long downloaded = existingBytes;
            long windowBytes = 0;
            var sw = Stopwatch.StartNew();
            var windowSw = Stopwatch.StartNew();
            long lastSpeed = 0;

            while (true)
            {
                var read = await netStream.ReadAsync(buffer, ct);
                if (read <= 0) break;

                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                downloaded += read;
                windowBytes += read;

                // Token-bucket speed throttling
                var capKbps = _maxDownloadKbps;
                if (capKbps > 0)
                {
                    var expectedMs = (windowBytes / (capKbps * 1024.0)) * 1000.0;
                    var actualMs = windowSw.Elapsed.TotalMilliseconds;
                    if (expectedMs > actualMs + 10)
                    {
                        await Task.Delay((int)Math.Min(500, expectedMs - actualMs), ct);
                    }
                }

                if (windowSw.ElapsedMilliseconds >= 500)
                {
                    lastSpeed = (long)(windowBytes / Math.Max(0.05, windowSw.Elapsed.TotalSeconds));
                    windowBytes = 0;
                    windowSw.Restart();

                    var pct = totalBytes > 0 ? Math.Clamp((downloaded / (double)totalBytes) * 100.0, 0, 99.9) : 0;
                    double? eta = lastSpeed > 0 && totalBytes > downloaded ? (totalBytes - downloaded) / (double)lastSpeed : null;
                    state.Snapshot = new DownloadProgressSnapshot(
                        DownloadStatus.Downloading, Math.Round(pct, 2), downloaded, totalBytes, 0, lastSpeed, 0, 0, 0, eta, 0,
                        ResolvedName: Path.GetFileName(destPath));
                }
            }

            await fileStream.FlushAsync(ct);
            fileStream.Close();

            File.Move(partPath, destPath, overwrite: true);
            state.OutputFilePath = destPath;
            state.Snapshot = new DownloadProgressSnapshot(
                DownloadStatus.PostProcessing, 100, downloaded, Math.Max(totalBytes, downloaded), 0, 0, 0, 0, 0, 0, 0,
                ResolvedName: Path.GetFileName(destPath));
        }
        catch (OperationCanceledException)
        {
            if (state.Snapshot.Status == DownloadStatus.Downloading)
            {
                state.Snapshot = state.Snapshot with { Status = DownloadStatus.Paused, DownloadSpeedBytesPerSec = 0 };
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("HTTP download failed ({Url}): {Msg}", DownloadSecurityValidator.RedactSensitiveUri(job.SourceUri), ex.Message);
            state.Snapshot = state.Snapshot with
            {
                Status = DownloadStatus.Failed,
                DownloadSpeedBytesPerSec = 0,
                ErrorMessage = ex.Message
            };
        }
    }

    public Task PauseAsync(DownloadJob job, CancellationToken ct)
    {
        if (_active.TryGetValue(job.Id, out var state))
            state.Cts.Cancel();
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

    public Task ApplySpeedLimitsAsync(int maxDownloadKbps, int maxUploadKbps, CancellationToken ct)
    {
        _maxDownloadKbps = Math.Max(0, maxDownloadKbps);
        return Task.CompletedTask;
    }
}
