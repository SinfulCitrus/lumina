using System.Collections.Concurrent;
using System.Text.Json;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Hubs;
using Lumina.Server.Models;
using Lumina.Server.Services.Upscaling;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Services.Downloads;

public class DownloadManagerService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly DownloadPolicyService _policyService;
    private readonly VpnGuardService _vpnGuard;
    private readonly DownloadPostProcessor _postProcessor;
    private readonly Dictionary<DownloadMethod, IDownloadProvider> _providers;
    private readonly MonoTorrentProvider _monoTorrent;
    private readonly IHubContext<EventsHub> _hub;
    private readonly ILogger<DownloadManagerService> _logger;

    private readonly ConcurrentDictionary<Guid, bool> _postProcessingLock = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private DateTime _lastDbPersist = DateTime.MinValue;
    private bool? _lastVpnProtected;
    private int _lastAppliedDlCap = -1;
    private int _lastAppliedUlCap = -1;

    public void NotifyWork()
    {
        try { if (_signal.CurrentCount == 0) _signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    public DownloadManagerService(
        IServiceScopeFactory scopeFactory,
        DownloadPolicyService policyService,
        VpnGuardService vpnGuard,
        DownloadPostProcessor postProcessor,
        IEnumerable<IDownloadProvider> providers,
        MonoTorrentProvider monoTorrent,
        IHubContext<EventsHub> hub,
        ILogger<DownloadManagerService> logger)
    {
        _scopeFactory = scopeFactory;
        _policyService = policyService;
        _vpnGuard = vpnGuard;
        _postProcessor = postProcessor;
        _providers = providers.ToDictionary(p => p.Method);
        _monoTorrent = monoTorrent;
        _hub = hub;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Recover interrupted jobs on startup
        await RecoverOnStartupAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var hasActiveJobs = false;
            try
            {
                hasActiveJobs = await TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "DownloadManager tick error");
            }

            try
            {
                await _signal.WaitAsync(hasActiveJobs ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(60), stoppingToken);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RecoverOnStartupAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var active = await db.DownloadJobs
                .Where(j => j.Status == DownloadStatus.Downloading || j.Status == DownloadStatus.ResolvingMetadata || j.Status == DownloadStatus.PostProcessing)
                .ToListAsync(ct);

            foreach (var job in active)
            {
                job.Status = DownloadStatus.Queued;
                job.DownloadSpeedBytesPerSec = 0;
                job.UploadSpeedBytesPerSec = 0;
            }
            if (active.Count > 0) await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Startup download recovery skipped: {Msg}", ex.Message);
        }
    }

    private async Task<bool> TickAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var jobs = await db.DownloadJobs
            .Where(j => j.Status != DownloadStatus.Completed && j.Status != DownloadStatus.Cancelled && j.Status != DownloadStatus.Failed)
            .OrderBy(j => j.CreatedAt)
            .ToListAsync(ct);

        if (jobs.Count == 0) return false;

        var policy = await _policyService.GetPolicyAsync(ct);
        var homeHash = await _policyService.GetHomeIpHashAsync(ct);
        var vpnStatus = await _vpnGuard.GetStatusAsync(policy, homeHash, ct: ct);

        if (_lastVpnProtected != vpnStatus.Protected)
        {
            _lastVpnProtected = vpnStatus.Protected;
            await _hub.Clients.All.SendAsync("VpnStatusChanged", vpnStatus, ct);
        }

        var (vpnAllowed, vpnReason, vpnBindIp) = await _vpnGuard.EvaluateTorrentAllowedAsync(policy, homeHash, ct);
        var (dlCapKbps, ulCapKbps, queueReason) = EvaluateScheduleAndLimits(policy);
        var freeDiskBytes = GetFreeDiskBytes(policy.StagingDir);
        var diskLow = freeDiskBytes > 0 && freeDiskBytes < policy.MinFreeDiskGb * 1024L * 1024L * 1024L;

        // Apply live speed caps if changed
        if (dlCapKbps != _lastAppliedDlCap || ulCapKbps != _lastAppliedUlCap)
        {
            _lastAppliedDlCap = dlCapKbps;
            _lastAppliedUlCap = ulCapKbps;
            foreach (var p in _providers.Values)
            {
                try { await p.ApplySpeedLimitsAsync(dlCapKbps, ulCapKbps, ct); } catch { }
            }
        }

        // 1. FAIL-CLOSED VPN KILL-SWITCH (Priority #1)
        if (!vpnAllowed)
        {
            var runningTorrents = jobs.Where(j =>
                IsTorrentMethod(j.Method) &&
                j.Status is DownloadStatus.Downloading or DownloadStatus.ResolvingMetadata or DownloadStatus.Seeding).ToList();

            if (runningTorrents.Count > 0)
            {
                await _monoTorrent.StopAllForVpnKillSwitchAsync();
                foreach (var t in runningTorrents)
                {
                    if (t.Method == DownloadMethod.TorrentQBittorrent && _providers.TryGetValue(t.Method, out var qb))
                    {
                        try { await qb.PauseAsync(t, ct); } catch { }
                    }
                    t.Status = DownloadStatus.PausedVpn;
                    t.DownloadSpeedBytesPerSec = 0;
                    t.UploadSpeedBytesPerSec = 0;
                    t.StatusMessage = $"Kill-Switch: {vpnReason}";
                }
                await db.SaveChangesAsync(ct);
                await BroadcastUpdatesAsync(runningTorrents, ct);
            }
        }
        else
        {
            // Auto-resume PausedVpn jobs once VPN is back up (if queue not paused and disk ok)
            if (!policy.IsQueuePaused && !diskLow && queueReason == "Active")
            {
                var vpnPaused = jobs.Where(j => j.Status == DownloadStatus.PausedVpn).ToList();
                foreach (var t in vpnPaused)
                {
                    t.Status = DownloadStatus.Queued;
                    t.StatusMessage = "VPN restored — resuming";
                }
            }
        }

        // 2. Disk Space Guard
        if (diskLow)
        {
            foreach (var j in jobs.Where(j => j.Status is DownloadStatus.Downloading or DownloadStatus.ResolvingMetadata))
            {
                if (_providers.TryGetValue(j.Method, out var prov))
                    try { await prov.PauseAsync(j, ct); } catch { }
                j.Status = DownloadStatus.Paused;
                j.DownloadSpeedBytesPerSec = 0;
                j.StatusMessage = $"Paused: low disk space (< {policy.MinFreeDiskGb} GB free)";
            }
        }

        // 3. Poll active/seeding jobs
        bool anyTransition = false;
        var activeCount = 0;
        var changedJobs = new List<DownloadJob>();

        foreach (var job in jobs)
        {
            if (job.Status is DownloadStatus.Downloading or DownloadStatus.ResolvingMetadata or DownloadStatus.Seeding)
            {
                if (job.Status is DownloadStatus.Downloading or DownloadStatus.ResolvingMetadata)
                    activeCount++;

                if (!_providers.TryGetValue(job.Method, out var prov)) continue;
                var snap = await prov.PollProgressAsync(job, ct);
                if (snap is null) continue;

                var prevStatus = job.Status;
                job.ProgressPercent = snap.ProgressPercent;
                job.DownloadedBytes = snap.DownloadedBytes;
                job.TotalBytes = Math.Max(job.TotalBytes, snap.TotalBytes);
                job.UploadedBytes = snap.UploadedBytes;
                job.DownloadSpeedBytesPerSec = snap.DownloadSpeedBytesPerSec;
                job.UploadSpeedBytesPerSec = snap.UploadSpeedBytesPerSec;
                job.Seeders = snap.Seeders;
                job.Leechers = snap.Leechers;
                job.EtaSeconds = snap.EtaSeconds;
                job.Ratio = snap.Ratio;
                if (!string.IsNullOrWhiteSpace(snap.ResolvedName) && (string.IsNullOrWhiteSpace(job.Name) || job.Name.StartsWith("Magnet", StringComparison.OrdinalIgnoreCase)))
                    job.Name = snap.ResolvedName;
                if (!string.IsNullOrWhiteSpace(snap.ResolvedInfoHash))
                    job.InfoHash = snap.ResolvedInfoHash;
                if (!string.IsNullOrWhiteSpace(snap.StatusMessage))
                    job.StatusMessage = snap.StatusMessage;

                if (snap.Status == DownloadStatus.Failed)
                {
                    job.Status = DownloadStatus.Failed;
                    job.ErrorMessage = snap.ErrorMessage ?? "Download failed";
                    anyTransition = true;
                }
                else if (snap.Status == DownloadStatus.PostProcessing ||
                         (snap.Status == DownloadStatus.Seeding && job.DownloadCompletedAt is null))
                {
                    job.DownloadCompletedAt ??= DateTime.UtcNow;
                    job.ProgressPercent = 100;
                    job.DownloadSpeedBytesPerSec = 0;
                    anyTransition = true;

                    var isTorrent = IsTorrentMethod(job.Method);
                    var shouldSeed = isTorrent && ShouldContinueSeeding(job, policy);

                    if (!shouldSeed && isTorrent)
                    {
                        try { await prov.PauseAsync(job, ct); } catch { }
                    }

                    var autoImport = job.AutoImportOverride ?? policy.AutoImportOnComplete;
                    if (autoImport && job.ImportedAt is null)
                    {
                        job.Status = DownloadStatus.PostProcessing;
                        job.StatusMessage = "Importing to library...";
                        _ = RunPostProcessInBackgroundAsync(job.Id, shouldSeed);
                    }
                    else if (!autoImport && job.ImportedAt is null)
                    {
                        job.Status = DownloadStatus.AwaitingImport;
                        job.StatusMessage = "Ready in staging — click Import to add to library";
                    }
                    else if (shouldSeed)
                    {
                        job.Status = DownloadStatus.Seeding;
                        job.StatusMessage = "Seeding";
                    }
                    else
                    {
                        job.Status = DownloadStatus.Completed;
                        job.CompletedAt = DateTime.UtcNow;
                        job.StatusMessage = "Completed";
                    }
                }
                else if (job.Status == DownloadStatus.Seeding)
                {
                    // Check seeding caps
                    if (!ShouldContinueSeeding(job, policy))
                    {
                        try { await prov.CancelAsync(job, deleteFiles: policy.AutoDeleteStagingAfterSeed && job.ImportedAt is not null, ct); } catch { }
                        job.UploadSpeedBytesPerSec = 0;
                        job.Status = job.ImportedAt is not null ? DownloadStatus.Completed : DownloadStatus.AwaitingImport;
                        job.CompletedAt = job.Status == DownloadStatus.Completed ? DateTime.UtcNow : null;
                        job.StatusMessage = "Seeding cap reached";
                        anyTransition = true;
                    }
                }
                else if (snap.Status != prevStatus && job.Status != DownloadStatus.PostProcessing)
                {
                    job.Status = snap.Status;
                    anyTransition = true;
                }

                changedJobs.Add(job);
            }
        }

        // 4. Start queued jobs up to MaxConcurrentDownloads
        if (!policy.IsQueuePaused && !diskLow && queueReason == "Active")
        {
            foreach (var job in jobs.Where(j => j.Status == DownloadStatus.Queued))
            {
                if (activeCount >= policy.MaxConcurrentDownloads) break;

                if (IsTorrentMethod(job.Method) && !vpnAllowed)
                {
                    job.Status = DownloadStatus.PausedVpn;
                    job.StatusMessage = $"Blocked: {vpnReason}";
                    anyTransition = true;
                    changedJobs.Add(job);
                    continue;
                }

                if (!_providers.TryGetValue(job.Method, out var prov)) continue;
                try
                {
                    job.StartedAt ??= DateTime.UtcNow;
                    job.Status = IsTorrentMethod(job.Method) ? DownloadStatus.ResolvingMetadata : DownloadStatus.Downloading;
                    job.ErrorMessage = null;
                    job.StatusMessage = "Starting...";
                    await prov.StartAsync(job, policy, vpnBindIp, ct);
                    activeCount++;
                    anyTransition = true;
                    changedJobs.Add(job);
                }
                catch (Exception ex)
                {
                    job.Status = DownloadStatus.Failed;
                    job.ErrorMessage = ex.Message;
                    anyTransition = true;
                    changedJobs.Add(job);
                }
            }
        }

        // Persist to SQLite on state transitions or every 4s
        if (anyTransition || DateTime.UtcNow - _lastDbPersist >= TimeSpan.FromSeconds(4))
        {
            await db.SaveChangesAsync(ct);
            _lastDbPersist = DateTime.UtcNow;
        }

        if (changedJobs.Count > 0)
            await BroadcastUpdatesAsync(changedJobs, ct);
        return true;
    }

    private async Task RunPostProcessInBackgroundAsync(Guid jobId, bool keepSeeding)
    {
        if (!_postProcessingLock.TryAdd(jobId, true)) return;
        try
        {
            var policy = await _policyService.GetPolicyAsync();
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var job = await db.DownloadJobs.FindAsync(jobId);
            if (job is null) return;

            var result = await _postProcessor.ProcessAsync(job, policy, keepSeeding);
            if (result.Success)
            {
                job.ImportedAt = DateTime.UtcNow;
                job.ImportedPathsJson = JsonSerializer.Serialize(result.ImportedPaths);
                job.StatusMessage = result.Message;
                job.ErrorMessage = null;

                if (keepSeeding)
                {
                    job.Status = DownloadStatus.Seeding;
                }
                else
                {
                    job.Status = DownloadStatus.Completed;
                    job.CompletedAt = DateTime.UtcNow;

                    // Zero-History / Ephemeral Mode: scrub magnet/torrent history immediately after import
                    if (policy.ZeroHistoryMode)
                    {
                        if (!string.IsNullOrWhiteSpace(job.TorrentFilePath) && File.Exists(job.TorrentFilePath))
                            try { File.Delete(job.TorrentFilePath); } catch { }
                        db.DownloadJobs.Remove(job);
                    }
                }
            }
            else
            {
                job.Status = result.ThreatDetected ? DownloadStatus.Failed : DownloadStatus.AwaitingImport;
                job.ErrorMessage = result.Message;
                job.StatusMessage = result.Message;
            }

            await db.SaveChangesAsync();
            await _hub.Clients.All.SendAsync("DownloadUpdated", new { id = jobId, status = job.Status.ToString() });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Post-processing failed for download {Id}", jobId);
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var job = await db.DownloadJobs.FindAsync(jobId);
            if (job is not null)
            {
                job.Status = DownloadStatus.AwaitingImport;
                job.ErrorMessage = ex.Message;
                await db.SaveChangesAsync();
            }
        }
        finally
        {
            _postProcessingLock.TryRemove(jobId, out _);
        }
    }

    public async Task<PostProcessResult> TriggerManualImportAsync(Guid jobId, ManualImportRequest req, CancellationToken ct)
    {
        var policy = await _policyService.GetPolicyAsync(ct);
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var job = await db.DownloadJobs.FindAsync([jobId], ct)
            ?? throw new KeyNotFoundException("Download job not found.");

        if (req.TargetLibraryId.HasValue) job.TargetLibraryId = req.TargetLibraryId;
        if (req.TargetSubfolder is not null) job.TargetSubfolder = req.TargetSubfolder.Trim();
        if (req.TransferMode.HasValue) job.TransferModeOverride = req.TransferMode;
        if (req.AutoScan.HasValue) job.AutoScanOverride = req.AutoScan;
        if (req.AutoAiClassify.HasValue) job.AutoAiClassifyOverride = req.AutoAiClassify;
        if (req.AutoUpscalePresetId is not null) job.AutoUpscalePresetOverride = req.AutoUpscalePresetId;

        var isSeeding = job.Status == DownloadStatus.Seeding;
        var res = await _postProcessor.ProcessAsync(job, policy, isSeeding, ct);
        if (res.Success)
        {
            job.ImportedAt = DateTime.UtcNow;
            job.ImportedPathsJson = JsonSerializer.Serialize(res.ImportedPaths);
            job.StatusMessage = res.Message;
            job.ErrorMessage = null;
            if (!isSeeding)
            {
                job.Status = DownloadStatus.Completed;
                job.CompletedAt = DateTime.UtcNow;
            }
        }
        else
        {
            job.ErrorMessage = res.Message;
        }

        await db.SaveChangesAsync(ct);
        await _hub.Clients.All.SendAsync("DownloadUpdated", new { id = jobId, status = job.Status.ToString() }, ct);
        NotifyWork();
        return res;
    }

    public async Task PauseJobAsync(Guid jobId, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var job = await db.DownloadJobs.FindAsync([jobId], ct) ?? throw new KeyNotFoundException();
        if (_providers.TryGetValue(job.Method, out var prov))
            await prov.PauseAsync(job, ct);
        job.Status = DownloadStatus.Paused;
        job.DownloadSpeedBytesPerSec = 0;
        job.UploadSpeedBytesPerSec = 0;
        job.StatusMessage = "Paused";
        await db.SaveChangesAsync(ct);
        await _hub.Clients.All.SendAsync("DownloadUpdated", new { id = jobId, status = "Paused" }, ct);
        NotifyWork();
    }

    public async Task ResumeJobAsync(Guid jobId, CancellationToken ct)
    {
        var policy = await _policyService.GetPolicyAsync(ct);
        var homeHash = await _policyService.GetHomeIpHashAsync(ct);
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var job = await db.DownloadJobs.FindAsync([jobId], ct) ?? throw new KeyNotFoundException();

        if (IsTorrentMethod(job.Method))
        {
            var (allowed, reason, _) = await _vpnGuard.EvaluateTorrentAllowedAsync(policy, homeHash, ct);
            if (!allowed) throw new InvalidOperationException(reason);
        }

        job.Status = DownloadStatus.Queued;
        job.ErrorMessage = null;
        job.StatusMessage = "Queued";
        await db.SaveChangesAsync(ct);
        await _hub.Clients.All.SendAsync("DownloadUpdated", new { id = jobId, status = "Queued" }, ct);
        NotifyWork();
    }

    public async Task DeleteJobAsync(Guid jobId, bool deleteFiles, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var job = await db.DownloadJobs.FindAsync([jobId], ct);
        if (job is null) return;

        if (_providers.TryGetValue(job.Method, out var prov))
            try { await prov.CancelAsync(job, deleteFiles, ct); } catch { }

        if (deleteFiles && !string.IsNullOrWhiteSpace(job.StagingPath) && Directory.Exists(job.StagingPath))
            try { Directory.Delete(job.StagingPath, recursive: true); } catch { }

        if (!string.IsNullOrWhiteSpace(job.TorrentFilePath) && File.Exists(job.TorrentFilePath))
            try { File.Delete(job.TorrentFilePath); } catch { }

        db.DownloadJobs.Remove(job);
        await db.SaveChangesAsync(ct);
        await _hub.Clients.All.SendAsync("DownloadUpdated", new { id = jobId, status = "Deleted" }, ct);
    }

    public async Task<List<DownloadFileEntryDto>> GetJobFilesAsync(Guid jobId, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var job = await db.DownloadJobs.FindAsync([jobId], ct) ?? throw new KeyNotFoundException();
        return _providers.TryGetValue(job.Method, out var prov)
            ? await prov.GetFilesAsync(job, ct)
            : [];
    }

    public async Task SetJobFilesAsync(Guid jobId, List<int> selectedIndices, CancellationToken ct)
    {
        var policy = await _policyService.GetPolicyAsync(ct);
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var job = await db.DownloadJobs.FindAsync([jobId], ct) ?? throw new KeyNotFoundException();
        job.SelectedFilesJson = JsonSerializer.Serialize(selectedIndices);
        await db.SaveChangesAsync(ct);
        if (_providers.TryGetValue(job.Method, out var prov))
            await prov.SetSelectedFilesAsync(job, selectedIndices, policy.BlockDangerousExtensions, ct);
        NotifyWork();
    }

    private async Task BroadcastUpdatesAsync(List<DownloadJob> jobs, CancellationToken ct)
    {
        foreach (var j in jobs)
        {
            await _hub.Clients.All.SendAsync("DownloadProgress", new
            {
                id = j.Id,
                name = j.Name,
                status = j.Status.ToString(),
                progressPercent = j.ProgressPercent,
                downloadedBytes = j.DownloadedBytes,
                totalBytes = j.TotalBytes,
                uploadedBytes = j.UploadedBytes,
                downloadSpeedBytesPerSec = j.DownloadSpeedBytesPerSec,
                uploadSpeedBytesPerSec = j.UploadSpeedBytesPerSec,
                seeders = j.Seeders,
                leechers = j.Leechers,
                etaSeconds = j.EtaSeconds,
                ratio = j.Ratio,
                statusMessage = j.StatusMessage,
                errorMessage = j.ErrorMessage
            }, ct);
        }
    }

    public static (int DlKbps, int UlKbps, string Reason) EvaluateScheduleAndLimits(DownloadPolicyDto policy)
    {
        if (policy.IsQueuePaused)
            return (0, 0, "Paused by user");

        if (policy.ScheduleEnabled)
        {
            var inWindow = UpscaleWorkerService.IsWithinScheduleWindow(
                TimeOnly.FromDateTime(DateTime.Now), policy.ScheduleStart, policy.ScheduleEnd);
            if (!inWindow)
            {
                if (policy.DaytimeThrottleKbps > 0)
                    return (policy.DaytimeThrottleKbps, policy.MaxUploadSpeedKbps, $"Daytime throttle ({policy.DaytimeThrottleKbps} KB/s)");
                return (0, 0, $"Waiting for Quiet Hours ({policy.ScheduleStart}–{policy.ScheduleEnd})");
            }
        }

        return (policy.MaxDownloadSpeedKbps, policy.MaxUploadSpeedKbps, "Active");
    }

    public static bool ShouldContinueSeeding(DownloadJob job, DownloadPolicyDto policy)
    {
        var maxRatio = job.MaxSeedRatioOverride ?? policy.MaxSeedRatio;
        var maxMins = job.MaxSeedMinutesOverride ?? policy.MaxSeedMinutes;

        if (maxRatio == 0 && maxMins == 0) return false;
        if (maxRatio >= 0 && job.Ratio >= maxRatio) return false;
        if (maxMins >= 0 && job.DownloadCompletedAt.HasValue &&
            (DateTime.UtcNow - job.DownloadCompletedAt.Value).TotalMinutes >= maxMins)
            return false;

        return true;
    }

    public static bool IsTorrentMethod(DownloadMethod m) =>
        m is DownloadMethod.TorrentBuiltIn or DownloadMethod.TorrentQBittorrent;

    public static long GetFreeDiskBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(root)) return 0;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return 0; }
    }
}
