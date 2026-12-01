using System.Collections.Concurrent;
using System.Text.Json;
using Lumina.Compute.Core;
using Lumina.Server.Data;
using Lumina.Server.Hubs;
using Lumina.Server.Models;
using Lumina.Server.Services.Compute;
using Lumina.Server.Services.Storage;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Services.Upscaling;

public class UpscaleWorkerService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IEnumerable<IUpscaleEngine> _engines;
    private readonly FfprobeService _ffprobe;
    private readonly SettingsService _settings;
    private readonly ComputeNodeRegistry _computeRegistry;
    private readonly RemoteComputeClient _remoteCompute;
    private readonly StorageAccessService _storageAccess;
    private readonly IHubContext<EventsHub> _hub;
    private readonly ILogger<UpscaleWorkerService> _logger;

    private readonly SemaphoreSlim _signal = new(0);
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeJobTokens = new();

    private volatile bool _isPaused;
    private volatile bool _scheduleEnabled;
    private string _scheduleStart = "01:00";
    private string _scheduleEnd = "07:00";
    private volatile bool _pauseWhenGpuBusy;
    private int _gpuBusyThreshold = 45;

    public bool IsPaused => _isPaused;

    public async Task<DTOs.UpscaleQueueStatusDto> GetQueueStatusAsync()
    {
        var gpuUtil = await ProbeGpuUtilizationAsync();
        var (canRun, reason) = EvaluateCanRun(gpuUtil);
        return new DTOs.UpscaleQueueStatusDto(
            IsPaused: _isPaused,
            ScheduleEnabled: _scheduleEnabled,
            ScheduleStart: _scheduleStart,
            ScheduleEnd: _scheduleEnd,
            PauseWhenGpuBusy: _pauseWhenGpuBusy,
            GpuBusyThresholdPercent: _gpuBusyThreshold,
            CurrentGpuUtilization: gpuUtil,
            ActiveStateReason: canRun ? "Active" : reason);
    }

    public async Task<DTOs.UpscaleQueueStatusDto> UpdateQueuePolicyAsync(DTOs.UpdateUpscaleQueuePolicyRequest req)
    {
        if (req.IsPaused.HasValue) _isPaused = req.IsPaused.Value;
        if (req.ScheduleEnabled.HasValue) _scheduleEnabled = req.ScheduleEnabled.Value;
        if (!string.IsNullOrWhiteSpace(req.ScheduleStart)) _scheduleStart = req.ScheduleStart.Trim();
        if (!string.IsNullOrWhiteSpace(req.ScheduleEnd)) _scheduleEnd = req.ScheduleEnd.Trim();
        if (req.PauseWhenGpuBusy.HasValue) _pauseWhenGpuBusy = req.PauseWhenGpuBusy.Value;
        if (req.GpuBusyThresholdPercent.HasValue) _gpuBusyThreshold = Math.Clamp(req.GpuBusyThresholdPercent.Value, 10, 95);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        async Task SaveSetting(string k, string v)
        {
            var e = await db.AppSettings.FindAsync(k);
            if (e is null) db.AppSettings.Add(new AppSetting { Key = k, Value = v });
            else e.Value = v;
        }
        await SaveSetting("UpscaleIsPaused", _isPaused.ToString());
        await SaveSetting("UpscaleScheduleEnabled", _scheduleEnabled.ToString());
        await SaveSetting("UpscaleScheduleStart", _scheduleStart);
        await SaveSetting("UpscaleScheduleEnd", _scheduleEnd);
        await SaveSetting("UpscalePauseWhenGpuBusy", _pauseWhenGpuBusy.ToString());
        await SaveSetting("UpscaleGpuBusyThreshold", _gpuBusyThreshold.ToString());
        await db.SaveChangesAsync();

        if (!_isPaused) NotifyNewJob();
        return await GetQueueStatusAsync();
    }

    public static bool IsWithinScheduleWindow(TimeOnly now, string startStr, string endStr)
    {
        if (!TimeOnly.TryParse(startStr, out var start) || !TimeOnly.TryParse(endStr, out var end))
            return true;
        return start <= end
            ? now >= start && now <= end
            : now >= start || now <= end; // Overnight window e.g. 23:00 -> 07:00
    }

    private (bool CanRun, string Reason) EvaluateCanRun(int? gpuUtil)
    {
        if (_isPaused) return (false, "Paused by user");
        if (_scheduleEnabled && !IsWithinScheduleWindow(TimeOnly.FromDateTime(DateTime.Now), _scheduleStart, _scheduleEnd))
            return (false, $"Waiting for Quiet Hours ({_scheduleStart}–{_scheduleEnd})");
        if (_pauseWhenGpuBusy && gpuUtil.HasValue && gpuUtil.Value >= _gpuBusyThreshold)
            return (false, $"GPU busy ({gpuUtil.Value}% ≥ {_gpuBusyThreshold}%)");
        return (true, "Active");
    }

    private static async Task<int?> ProbeGpuUtilizationAsync()
    {
        try
        {
            var res = await ProcessRunner.RunCaptureAsync("nvidia-smi", "--query-gpu=utilization.gpu --format=csv,noheader,nounits", TimeSpan.FromSeconds(3));
            if (res.ExitCode == 0 && int.TryParse(res.StdOut.Trim().Split('\n').FirstOrDefault()?.Trim(), out var pct))
                return pct;
        }
        catch { }
        return null;
    }

    public UpscaleWorkerService(
        IServiceScopeFactory scopeFactory,
        IEnumerable<IUpscaleEngine> engines,
        FfprobeService ffprobe,
        SettingsService settings,
        ComputeNodeRegistry computeRegistry,
        RemoteComputeClient remoteCompute,
        StorageAccessService storageAccess,
        IHubContext<EventsHub> hub,
        ILogger<UpscaleWorkerService> logger)
    {
        _scopeFactory = scopeFactory;
        _engines = engines;
        _ffprobe = ffprobe;
        _settings = settings;
        _computeRegistry = computeRegistry;
        _remoteCompute = remoteCompute;
        _storageAccess = storageAccess;
        _hub = hub;
        _logger = logger;
    }

    public void NotifyNewJob()
    {
        if (_signal.CurrentCount == 0) _signal.Release();
    }

    private async Task<bool> HasQueuedJobsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        return await db.UpscaleJobs.AnyAsync(j => j.Status == UpscaleJobStatus.Queued, ct);
    }

    public bool CancelRunningJob(Guid jobId)
    {
        if (_activeJobTokens.TryGetValue(jobId, out var cts))
        {
            cts.Cancel();
            return true;
        }
        return false;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Load persisted queue policy & recover any jobs left in Running state from an unexpected shutdown
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var settingsMap = await db.AppSettings.ToDictionaryAsync(s => s.Key, s => s.Value, stoppingToken);
            if (settingsMap.TryGetValue("UpscaleIsPaused", out var p) && bool.TryParse(p, out var pb)) _isPaused = pb;
            if (settingsMap.TryGetValue("UpscaleScheduleEnabled", out var se) && bool.TryParse(se, out var seb)) _scheduleEnabled = seb;
            if (settingsMap.TryGetValue("UpscaleScheduleStart", out var ss) && !string.IsNullOrWhiteSpace(ss)) _scheduleStart = ss;
            if (settingsMap.TryGetValue("UpscaleScheduleEnd", out var send) && !string.IsNullOrWhiteSpace(send)) _scheduleEnd = send;
            if (settingsMap.TryGetValue("UpscalePauseWhenGpuBusy", out var gb) && bool.TryParse(gb, out var gbb)) _pauseWhenGpuBusy = gbb;
            if (settingsMap.TryGetValue("UpscaleGpuBusyThreshold", out var gt) && int.TryParse(gt, out var gti)) _gpuBusyThreshold = gti;

            var stuck = await db.UpscaleJobs.Where(j => j.Status == UpscaleJobStatus.Running).ToListAsync(stoppingToken);
            foreach (var j in stuck)
            {
                j.Status = UpscaleJobStatus.Queued;
                j.CurrentStage = "Re-queued after server restart";
            }
            if (stuck.Count > 0) await db.SaveChangesAsync(stoppingToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recovering stale upscale jobs");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            if (_isPaused || !await HasQueuedJobsAsync(stoppingToken))
            {
                try
                {
                    await _signal.WaitAsync(TimeSpan.FromSeconds(60), stoppingToken);
                }
                catch (OperationCanceledException) { break; }
                continue;
            }

            var hasRemoteGpu = await _computeRegistry.SelectNodeForWorkloadAsync(ComputeWorkloadType.Upscaling, ct: stoppingToken) is not null;
            var gpuUtil = (_pauseWhenGpuBusy && !hasRemoteGpu) ? await ProbeGpuUtilizationAsync() : null;
            var (localCanRun, _) = EvaluateCanRun(gpuUtil);
            var canRun = hasRemoteGpu || localCanRun;
            var processed = canRun && await ProcessNextJobAsync(stoppingToken);
            if (!processed)
            {
                try
                {
                    await _signal.WaitAsync(TimeSpan.FromSeconds(5), stoppingToken);
                }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task<bool> ProcessNextJobAsync(CancellationToken stoppingToken)
    {
        Guid jobId;
        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var next = await db.UpscaleJobs
                .Where(j => j.Status == UpscaleJobStatus.Queued)
                .OrderBy(j => j.CreatedAt)
                .FirstOrDefaultAsync(stoppingToken);

            if (next == null) return false;
            jobId = next.Id;
        }

        await ExecuteJobAsync(jobId, stoppingToken);
        return true;
    }

    public async Task ExecuteJobAsync(Guid jobId, CancellationToken stoppingToken)
    {
        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        _activeJobTokens[jobId] = jobCts;

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var job = await db.UpscaleJobs
                .Include(j => j.MediaItem)
                .FirstOrDefaultAsync(j => j.Id == jobId, stoppingToken);
            if (job == null || job.Status == UpscaleJobStatus.Cancelled) return;

            var sourceVersion = await db.MediaVersions.FindAsync([job.SourceVersionId], stoppingToken);
            if (sourceVersion == null || !await _storageAccess.ExistsAsync(sourceVersion.StorageNodeId, sourceVersion.FilePath, stoppingToken))
            {
                job.Status = UpscaleJobStatus.Failed;
                job.ErrorMessage = "Source video file not found.";
                job.CompletedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(stoppingToken);
                await BroadcastJobAsync(job);
                return;
            }

            var preset = UpscalePresetCatalog.GetById(job.PresetId);
            if (preset == null)
            {
                job.Status = UpscaleJobStatus.Failed;
                job.ErrorMessage = $"Unknown preset '{job.PresetId}'.";
                job.CompletedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(stoppingToken);
                await BroadcastJobAsync(job);
                return;
            }

            var coreEngine = preset.Engine == UpscaleEngineType.RealEsrganVulkan
                ? ComputeEngineType.RealEsrganVulkan
                : ComputeEngineType.FfmpegNvenc;
            var remoteNode = await _computeRegistry.SelectNodeForWorkloadAsync(ComputeWorkloadType.Upscaling, coreEngine, stoppingToken);

            var target = await _storageAccess.ResolveUpscaleOutputTargetAsync(
                sourceVersion.StorageNodeId, job.MediaItemId, preset.Id, job.Id, stoppingToken);

            IUpscaleEngine? localEngine = null;
            if (remoteNode is null)
            {
                var allowFallback = await _computeRegistry.GetAllowLocalFallbackAsync(stoppingToken);
                if (!allowFallback)
                {
                    job.CurrentStage = "Waiting for an online remote GPU node...";
                    await db.SaveChangesAsync(stoppingToken);
                    await BroadcastJobAsync(job);
                    return;
                }

                localEngine = _engines.FirstOrDefault(e => e.EngineType == preset.Engine);
                if (localEngine == null)
                {
                    job.Status = UpscaleJobStatus.Failed;
                    job.ErrorMessage = $"No upscale engine registered for {preset.Engine}.";
                    job.CompletedAt = DateTime.UtcNow;
                    await db.SaveChangesAsync(stoppingToken);
                    await BroadcastJobAsync(job);
                    return;
                }
            }

            job.Status = UpscaleJobStatus.Running;
            job.StartedAt = DateTime.UtcNow;
            job.ProgressPercent = 0;
            job.AssignedNodeName = remoteNode?.Name ?? "Local";
            job.CurrentStage = remoteNode is not null ? $"Dispatching to {remoteNode.Name}..." : "Starting...";
            job.ErrorMessage = null;
            await db.SaveChangesAsync(stoppingToken);
            await BroadcastJobAsync(job);

            var lastPersist = DateTime.MinValue;
            void HandleProgress(UpscaleProgressUpdate update)
            {
                job.ProgressPercent = update.ProgressPercent;
                job.CurrentStage = update.Stage;
                job.CurrentFps = update.Fps;
                job.EtaSeconds = update.EtaSeconds;

                if ((DateTime.UtcNow - lastPersist) >= TimeSpan.FromMilliseconds(750) || update.ProgressPercent >= 100)
                {
                    lastPersist = DateTime.UtcNow;
                    _ = PersistAndBroadcastProgressAsync(job.Id, update);
                }
            }

            string finalOutputPath;
            if (remoteNode is not null)
            {
                string? directSourceUrl = sourceVersion.StorageNodeId.HasValue
                    ? await _storageAccess.BuildSignedReadUrlAsync(sourceVersion.StorageNodeId.Value, sourceVersion.FilePath, TimeSpan.FromHours(6), jobCts.Token)
                    : null;

                finalOutputPath = await _remoteCompute.RunRemoteUpscaleAsync(
                    remoteNode,
                    job.Id,
                    sourceVersion.Id,
                    sourceVersion.FilePath,
                    preset.Id,
                    target.TargetFilePath,
                    job.MediaItem.DurationSeconds > 0 ? job.MediaItem.DurationSeconds : 10,
                    sourceVersion.Width,
                    sourceVersion.Height,
                    sourceVersion.FrameRate,
                    p => HandleProgress(new UpscaleProgressUpdate(p.ProgressPercent, p.Stage, p.Fps, p.EtaSeconds)),
                    jobCts.Token,
                    directSourceUrl,
                    target.SignedWriteUrl);
            }
            else
            {
                var localInput = sourceVersion.StorageNodeId.HasValue
                    ? await _storageAccess.BuildSignedReadUrlAsync(sourceVersion.StorageNodeId.Value, sourceVersion.FilePath, TimeSpan.FromHours(6), jobCts.Token)
                    : sourceVersion.FilePath;
                var localTempOut = target.TargetNodeId.HasValue
                    ? Path.Combine(Path.GetTempPath(), $"lumina_up_{job.Id:N}.mp4")
                    : target.TargetFilePath;

                try
                {
                    var req = new UpscaleRequest(
                        JobId: job.Id,
                        SourceFilePath: localInput,
                        OutputFilePath: localTempOut,
                        DurationSeconds: job.MediaItem.DurationSeconds > 0 ? job.MediaItem.DurationSeconds : 10,
                        SourceWidth: sourceVersion.Width,
                        SourceHeight: sourceVersion.Height,
                        FrameRate: sourceVersion.FrameRate,
                        Preset: preset);

                    var progress = new Progress<UpscaleProgressUpdate>(HandleProgress);
                    var result = await localEngine!.UpscaleAsync(req, progress, jobCts.Token);

                    if (target.TargetNodeId.HasValue)
                    {
                        await _storageAccess.UploadFileToNodeAsync(target.TargetNodeId.Value, target.TargetFilePath, result.OutputFilePath, jobCts.Token);
                        finalOutputPath = target.TargetFilePath;
                    }
                    else
                    {
                        finalOutputPath = result.OutputFilePath;
                    }
                }
                finally
                {
                    if (target.TargetNodeId.HasValue)
                    {
                        try { if (File.Exists(localTempOut)) File.Delete(localTempOut); } catch { }
                    }
                }
            }

            // Probe resulting upscaled file & register as a new MediaVersion
            var probed = await _storageAccess.ProbeAsync(target.TargetNodeId, finalOutputPath, _ffprobe, stoppingToken);
            var heightLabel = probed.Height > 0 ? $"{probed.Height}p" : $"{job.TargetHeight}p";
            var newVersion = new MediaVersion
            {
                MediaItemId = job.MediaItemId,
                Label = $"Upscaled {heightLabel} ({preset.Badge})",
                FilePath = finalOutputPath,
                StorageNodeId = target.TargetNodeId,
                IsOriginal = false,
                UpscalePreset = preset.Id,
                Width = probed.Width,
                Height = probed.Height,
                FrameRate = probed.FrameRate,
                VideoCodec = probed.VideoCodec,
                AudioCodec = probed.AudioCodec,
                Bitrate = probed.Bitrate,
                FileSizeBytes = probed.FileSizeBytes,
                // Inherit subtitles & chapters from source version so player keeps them when switching!
                SubtitlesJson = sourceVersion.SubtitlesJson,
                AudioTracksJson = JsonSerializer.Serialize(probed.AudioTracks),
                ChaptersJson = sourceVersion.ChaptersJson
            };

            db.MediaVersions.Add(newVersion);
            job.ResultVersionId = newVersion.Id;
            job.Status = UpscaleJobStatus.Completed;
            job.ProgressPercent = 100;
            job.CurrentStage = "Completed";
            job.EtaSeconds = 0;
            job.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(stoppingToken);

            await BroadcastJobAsync(job);
            await _hub.Clients.All.SendAsync("UpscaleCompleted", new
            {
                jobId = job.Id,
                mediaItemId = job.MediaItemId,
                versionId = newVersion.Id,
                label = newVersion.Label
            }, stoppingToken);
        }
        catch (ComputeNodeOfflineException offEx)
        {
            _logger.LogWarning("Remote compute node went offline mid-job {JobId}; re-queueing: {Msg}", jobId, offEx.Message);
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var job = await db.UpscaleJobs.FindAsync([jobId]);
            if (job != null && job.Status != UpscaleJobStatus.Cancelled)
            {
                job.Status = UpscaleJobStatus.Queued;
                job.CurrentStage = offEx.Message;
                job.CurrentFps = 0;
                job.EtaSeconds = null;
                job.AssignedNodeName = null;
                await db.SaveChangesAsync();
                await BroadcastJobAsync(job);
            }
        }
        catch (OperationCanceledException)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var job = await db.UpscaleJobs.FindAsync([jobId]);
            if (job != null)
            {
                job.Status = UpscaleJobStatus.Cancelled;
                job.CurrentStage = "Cancelled";
                job.CompletedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
                await BroadcastJobAsync(job);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Upscale job {JobId} failed", jobId);
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var job = await db.UpscaleJobs.FindAsync([jobId]);
            if (job != null)
            {
                job.Status = UpscaleJobStatus.Failed;
                job.CurrentStage = "Failed";
                job.ErrorMessage = ex.Message;
                job.CompletedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
                await BroadcastJobAsync(job);
            }
        }
        finally
        {
            _activeJobTokens.TryRemove(jobId, out _);
        }
    }

    private async Task PersistAndBroadcastProgressAsync(Guid jobId, UpscaleProgressUpdate update)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var job = await db.UpscaleJobs.FindAsync([jobId]);
            if (job == null || job.Status != UpscaleJobStatus.Running) return;

            job.ProgressPercent = update.ProgressPercent;
            job.CurrentStage = update.Stage;
            job.CurrentFps = update.Fps;
            job.EtaSeconds = update.EtaSeconds;
            await db.SaveChangesAsync();

            await BroadcastJobAsync(job);
        }
        catch { }
    }

    private Task BroadcastJobAsync(UpscaleJob job)
    {
        return _hub.Clients.All.SendAsync("UpscaleProgress", new
        {
            id = job.Id,
            mediaItemId = job.MediaItemId,
            status = job.Status,
            progressPercent = job.ProgressPercent,
            currentStage = job.CurrentStage,
            currentFps = job.CurrentFps,
            etaSeconds = job.EtaSeconds,
            errorMessage = job.ErrorMessage,
            resultVersionId = job.ResultVersionId,
            assignedNodeName = job.AssignedNodeName
        });
    }
}
