using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Lumina.Compute.Core;
using Lumina.Compute.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace Lumina.Compute.Services;

public sealed class TrackedComputeJob
{
    public Guid JobId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string PresetId { get; init; } = string.Empty;
    public bool IsStandalone { get; init; }
    public ComputeUpscaleProgressDto Latest { get; set; }
    public string? OutputFilePath { get; set; }
    public CancellationTokenSource Cts { get; } = new();
    public DateTime? CompletedAtUtc { get; set; }

    public TrackedComputeJob(Guid jobId, string title, string presetId, bool isStandalone)
    {
        JobId = jobId;
        Title = title;
        PresetId = presetId;
        IsStandalone = isStandalone;
        Latest = new ComputeUpscaleProgressDto(jobId, "Queued", 0, "Queued", 0, null);
    }
}

public class ComputeJobRunner(
    NodeConfigService config,
    GpuVramCoordinator vram,
    HttpClient http,
    IHubContext<ComputeHub> hub,
    ILogger<ComputeJobRunner> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, TrackedComputeJob> _jobs = new();
    private readonly ConcurrentQueue<Func<Task>> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);

    public int ActiveJobCount => _jobs.Values.Count(j => j.Latest.Status == "Running");

    public IReadOnlyList<object> ListJobsForDashboard() =>
        _jobs.Values
            .OrderByDescending(j => j.Latest.Status == "Running")
            .ThenBy(j => j.Title)
            .Select(j => new
            {
                j.JobId,
                j.Title,
                j.PresetId,
                j.IsStandalone,
                status = j.Latest.Status,
                progressPercent = j.Latest.ProgressPercent,
                stage = j.Latest.Stage,
                fps = j.Latest.Fps,
                etaSeconds = j.Latest.EtaSeconds,
                errorMessage = j.Latest.ErrorMessage,
                downloadUrl = j.IsStandalone && j.Latest.Status == "Completed" ? $"/api/v1/dashboard/standalone/download/{j.JobId}" : null
            })
            .Cast<object>()
            .ToList();

    public ComputeUpscaleProgressDto? GetJobStatus(Guid jobId) =>
        _jobs.TryGetValue(jobId, out var j) ? j.Latest : null;

    public string? GetStandaloneOutputPath(Guid jobId) =>
        _jobs.TryGetValue(jobId, out var j) && j.IsStandalone && j.Latest.Status == "Completed"
            ? j.OutputFilePath
            : null;

    public bool CancelJob(Guid jobId)
    {
        if (_jobs.TryGetValue(jobId, out var job))
        {
            try { job.Cts.Cancel(); }
            catch (ObjectDisposedException) { }
            job.Latest = job.Latest with { Status = "Cancelled", Stage = "Cancelled" };
            job.CompletedAtUtc ??= DateTime.UtcNow;
            return true;
        }
        return false;
    }

    private void PruneOldJobs()
    {
        var cutoff = DateTime.UtcNow.AddHours(-1);
        foreach (var kv in _jobs)
        {
            if (kv.Value.CompletedAtUtc is { } doneAt && doneAt < cutoff)
                _jobs.TryRemove(kv.Key, out _);
        }
    }

    public ComputeUpscaleProgressDto EnqueueRemoteJob(ComputeUpscaleJobRequest req)
    {
        PruneOldJobs();
        var tracked = new TrackedComputeJob(req.JobId, $"Remote Job {req.JobId.ToString("N")[..6]}", req.PresetId, isStandalone: false);
        _jobs[req.JobId] = tracked;

        _queue.Enqueue(() => ExecuteRemoteJobAsync(req, tracked));
        _signal.Release();
        return tracked.Latest;
    }

    public ComputeUpscaleProgressDto EnqueueStandaloneJob(Guid jobId, string title, string presetId, string localInputPath, double durationSec, int width, int height, double fps)
    {
        PruneOldJobs();
        var tracked = new TrackedComputeJob(jobId, title, presetId, isStandalone: true);
        _jobs[jobId] = tracked;

        _queue.Enqueue(() => ExecuteStandaloneJobAsync(tracked, localInputPath, durationSec, width, height, fps));
        _signal.Release();
        return tracked.Latest;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (_queue.TryDequeue(out var work))
            {
                try
                {
                    await work();
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Unhandled error in ComputeJobRunner");
                }
            }
            else
            {
                try { await _signal.WaitAsync(stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task ExecuteRemoteJobAsync(ComputeUpscaleJobRequest req, TrackedComputeJob tracked)
    {
        var ct = tracked.Cts.Token;
        var preset = ComputePresetCatalog.GetById(req.PresetId);
        if (preset is null)
        {
            await ReportFinalAsync(tracked, req.ProgressCallbackUrl, "Failed", 0, "Unknown preset", null, 0, $"Unknown preset '{req.PresetId}'.");
            return;
        }

        // Resolve source: prefer valid mapped SMB path if accessible, else signed HTTP pull URL
        var cfg = config.GetConfigSnapshot();
        var mappedSrc = !string.IsNullOrWhiteSpace(req.SourceMappedPath) && File.Exists(req.SourceMappedPath)
            ? req.SourceMappedPath
            : null;
        var source = mappedSrc ?? req.SourceUrl;
        if (string.IsNullOrWhiteSpace(source))
        {
            await ReportFinalAsync(tracked, req.ProgressCallbackUrl, "Failed", 0, "No source URL or mapped path", null, 0, "Source missing.");
            return;
        }

        var jobWorkDir = Path.Combine(config.WorkDir, req.JobId.ToString("N"));
        Directory.CreateDirectory(jobWorkDir);
        var outPath = !string.IsNullOrWhiteSpace(req.MappedOutputPath)
            ? req.MappedOutputPath
            : Path.Combine(jobWorkDir, $"{preset.Id}_{req.JobId.ToString("N")[..8]}.mp4");

        try
        {
            var gpu = await config.GetGpuTelemetryAsync(forceRefresh: true, ct);
            var tools = config.GetToolsConfig();
            DateTime lastCb = DateTime.MinValue;

            var progress = new Progress<ComputeProgressUpdate>(async u =>
            {
                tracked.Latest = new ComputeUpscaleProgressDto(req.JobId, "Running", u.ProgressPercent, u.Stage, u.Fps, u.EtaSeconds);
                await hub.Clients.All.SendAsync("JobProgress", tracked.Latest);
                if (!string.IsNullOrWhiteSpace(req.ProgressCallbackUrl) && DateTime.UtcNow - lastCb >= TimeSpan.FromMilliseconds(800))
                {
                    lastCb = DateTime.UtcNow;
                    _ = SendProgressCallbackAsync(req.ProgressCallbackUrl, tracked.Latest);
                }
            });

            tracked.Latest = new ComputeUpscaleProgressDto(req.JobId, "Running", 1, "Starting on GPU node...", 0, null);
            await hub.Clients.All.SendAsync("JobProgress", tracked.Latest, ct);

            IAsyncDisposable? heavyGuard = null;
            if (preset.Engine == ComputeEngineType.RealEsrganVulkan)
                heavyGuard = await vram.AcquireHeavyGpuAsync(ct);

            try
            {
                var coreReq = new ComputeUpscaleRequest(
                    req.JobId, req.PresetId, source, outPath,
                    req.DurationSeconds, req.SourceWidth, req.SourceHeight, req.FrameRate);

                if (preset.Engine == ComputeEngineType.FfmpegNvenc)
                    await ComputeUpscaleEngines.RunFfmpegUpscaleAsync(tools, gpu.NvencAvailable, preset, coreReq, progress, ct);
                else
                    await ComputeUpscaleEngines.RunRealEsrganUpscaleAsync(tools, gpu.NvencAvailable, preset, coreReq, progress, ct);
            }
            finally
            {
                if (heavyGuard is not null) await heavyGuard.DisposeAsync();
            }

            var sha256 = await ComputeUpscaleEngines.ComputeSha256HexAsync(outPath, ct);
            var sizeBytes = new FileInfo(outPath).Length;

            // Upload completed .mp4 back to Storage Server if UploadResultUrl is provided
            if (!string.IsNullOrWhiteSpace(req.UploadResultUrl))
            {
                tracked.Latest = new ComputeUpscaleProgressDto(req.JobId, "Running", 99, "Uploading result to Storage Server...", 0, 1);
                await hub.Clients.All.SendAsync("JobProgress", tracked.Latest, ct);
                await UploadResultFileAsync(req.UploadResultUrl, outPath, sha256, ct);
            }

            await ReportFinalAsync(tracked, req.ProgressCallbackUrl, "Completed", 100, "Completed", sha256, sizeBytes, null);
        }
        catch (OperationCanceledException)
        {
            await ReportFinalAsync(tracked, req.ProgressCallbackUrl, "Cancelled", tracked.Latest.ProgressPercent, "Cancelled", null, 0, "Cancelled");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Remote upscale job {JobId} failed", req.JobId);
            await ReportFinalAsync(tracked, req.ProgressCallbackUrl, "Failed", tracked.Latest.ProgressPercent, "Failed", null, 0, ex.Message);
        }
        finally
        {
            if (string.IsNullOrWhiteSpace(req.MappedOutputPath))
            {
                try { if (Directory.Exists(jobWorkDir)) Directory.Delete(jobWorkDir, recursive: true); } catch { }
            }
            tracked.CompletedAtUtc ??= DateTime.UtcNow;
            tracked.Cts.Dispose();
        }
    }

    private async Task ExecuteStandaloneJobAsync(TrackedComputeJob tracked, string inputPath, double durationSec, int width, int height, double fps)
    {
        var ct = tracked.Cts.Token;
        var preset = ComputePresetCatalog.GetById(tracked.PresetId);
        if (preset is null)
        {
            tracked.Latest = tracked.Latest with { Status = "Failed", Stage = "Failed", ErrorMessage = "Unknown preset" };
            tracked.CompletedAtUtc = DateTime.UtcNow;
            tracked.Cts.Dispose();
            return;
        }

        var outDir = Path.Combine(config.StandaloneOutDir, tracked.JobId.ToString("N"));
        Directory.CreateDirectory(outDir);
        var outFile = Path.Combine(outDir, $"{Path.GetFileNameWithoutExtension(tracked.Title)}_{preset.Id}.mp4");
        tracked.OutputFilePath = outFile;

        try
        {
            var gpu = await config.GetGpuTelemetryAsync(forceRefresh: true, ct);
            var tools = config.GetToolsConfig();
            var progress = new Progress<ComputeProgressUpdate>(async u =>
            {
                tracked.Latest = new ComputeUpscaleProgressDto(tracked.JobId, "Running", u.ProgressPercent, u.Stage, u.Fps, u.EtaSeconds);
                await hub.Clients.All.SendAsync("JobProgress", tracked.Latest);
            });

            IAsyncDisposable? heavyGuard = preset.Engine == ComputeEngineType.RealEsrganVulkan
                ? await vram.AcquireHeavyGpuAsync(ct)
                : null;
            try
            {
                var coreReq = new ComputeUpscaleRequest(tracked.JobId, preset.Id, inputPath, outFile, durationSec, width, height, fps);
                if (preset.Engine == ComputeEngineType.FfmpegNvenc)
                    await ComputeUpscaleEngines.RunFfmpegUpscaleAsync(tools, gpu.NvencAvailable, preset, coreReq, progress, ct);
                else
                    await ComputeUpscaleEngines.RunRealEsrganUpscaleAsync(tools, gpu.NvencAvailable, preset, coreReq, progress, ct);
            }
            finally
            {
                if (heavyGuard is not null) await heavyGuard.DisposeAsync();
            }

            var sha = await ComputeUpscaleEngines.ComputeSha256HexAsync(outFile, ct);
            var size = new FileInfo(outFile).Length;
            tracked.Latest = new ComputeUpscaleProgressDto(tracked.JobId, "Completed", 100, "Completed", 0, 0, OutputSha256: sha, OutputSizeBytes: size);
            await hub.Clients.All.SendAsync("JobProgress", tracked.Latest, ct);
        }
        catch (Exception ex)
        {
            tracked.Latest = tracked.Latest with { Status = "Failed", Stage = "Failed", ErrorMessage = ex.Message };
            await hub.Clients.All.SendAsync("JobProgress", tracked.Latest);
        }
        finally
        {
            try { if (File.Exists(inputPath)) File.Delete(inputPath); } catch { }
            tracked.CompletedAtUtc ??= DateTime.UtcNow;
            tracked.Cts.Dispose();
        }
    }

    private async Task UploadResultFileAsync(string uploadUrl, string filePath, string sha256, CancellationToken ct)
    {
        await using var fs = File.OpenRead(filePath);
        using var req = new HttpRequestMessage(HttpMethod.Put, uploadUrl)
        {
            Content = new StreamContent(fs)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        req.Headers.Add("X-Content-SHA256", sha256);

        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
    }

    private async Task ReportFinalAsync(
        TrackedComputeJob tracked,
        string? callbackUrl,
        string status,
        double pct,
        string stage,
        string? sha,
        long size,
        string? error)
    {
        tracked.Latest = new ComputeUpscaleProgressDto(tracked.JobId, status, pct, stage, 0, 0, error, sha, size);
        await hub.Clients.All.SendAsync("JobProgress", tracked.Latest);
        if (!string.IsNullOrWhiteSpace(callbackUrl))
            await SendProgressCallbackAsync(callbackUrl, tracked.Latest);
    }

    private async Task SendProgressCallbackAsync(string callbackUrl, ComputeUpscaleProgressDto dto)
    {
        try
        {
            await http.PostAsJsonAsync(callbackUrl, dto);
        }
        catch { /* storage server also polls /jobs/{id} cleanly */ }
    }
}
