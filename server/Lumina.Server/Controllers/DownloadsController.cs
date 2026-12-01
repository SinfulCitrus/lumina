using System.Security.Claims;
using System.Text.Json;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services.Downloads;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Controllers;

[ApiController]
[Route("api/v1/downloads")]
[Authorize(Roles = "Admin")]
public class DownloadsController : ControllerBase
{
    private readonly LuminaDbContext _db;
    private readonly DownloadPolicyService _policyService;
    private readonly VpnGuardService _vpnGuard;
    private readonly DownloadManagerService _manager;
    private readonly QBittorrentProvider _qbit;
    private readonly YtDlpDownloadProvider _ytDlp;

    public DownloadsController(
        LuminaDbContext db,
        DownloadPolicyService policyService,
        VpnGuardService vpnGuard,
        DownloadManagerService manager,
        QBittorrentProvider qbit,
        YtDlpDownloadProvider ytDlp)
    {
        _db = db;
        _policyService = policyService;
        _vpnGuard = vpnGuard;
        _manager = manager;
        _qbit = qbit;
        _ytDlp = ytDlp;
    }

    private bool IsAdmin => User.IsInRole("Admin");

    private IActionResult? RequireAdmin() => IsAdmin ? null : Forbid();

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;

        var policy = await _policyService.GetPolicyAsync(ct);
        var homeHash = await _policyService.GetHomeIpHashAsync(ct);
        var vpn = await _vpnGuard.GetStatusAsync(policy, homeHash, ct: ct);

        var libraries = await _db.Libraries.ToDictionaryAsync(l => l.Id, l => l.Name, ct);
        var jobs = await _db.DownloadJobs.OrderByDescending(j => j.CreatedAt).Take(200).ToListAsync(ct);

        var dtos = jobs.Select(j => ToDto(j, libraries)).ToList();
        var (_, _, queueReason) = DownloadManagerService.EvaluateScheduleAndLimits(policy);
        var freeBytes = DownloadManagerService.GetFreeDiskBytes(policy.StagingDir);
        var diskLow = freeBytes > 0 && freeBytes < policy.MinFreeDiskGb * 1024L * 1024L * 1024L;

        return Ok(new DownloadsOverviewDto(
            Jobs: dtos,
            TotalDownloadSpeedBytesPerSec: jobs.Sum(j => j.DownloadSpeedBytesPerSec),
            TotalUploadSpeedBytesPerSec: jobs.Sum(j => j.UploadSpeedBytesPerSec),
            ActiveCount: jobs.Count(j => j.Status is DownloadStatus.Downloading or DownloadStatus.ResolvingMetadata or DownloadStatus.Queued),
            SeedingCount: jobs.Count(j => j.Status == DownloadStatus.Seeding),
            AwaitingImportCount: jobs.Count(j => j.Status == DownloadStatus.AwaitingImport),
            FreeDiskBytes: freeBytes,
            MinFreeDiskGb: policy.MinFreeDiskGb,
            DiskLowWarning: diskLow,
            IsQueuePaused: policy.IsQueuePaused,
            QueueStateReason: diskLow ? $"Low disk space (< {policy.MinFreeDiskGb} GB)" : queueReason,
            Vpn: vpn));
    }

    // ── VPN & Privacy Endpoints ──

    [HttpGet("vpn/status")]
    public async Task<IActionResult> GetVpnStatus([FromQuery] bool refresh = false, CancellationToken ct = default)
    {
        if (RequireAdmin() is { } f) return f;
        var policy = await _policyService.GetPolicyAsync(ct);
        var homeHash = await _policyService.GetHomeIpHashAsync(ct);
        return Ok(await _vpnGuard.GetStatusAsync(policy, homeHash, forceRefreshIp: refresh, ct));
    }

    [HttpGet("vpn/interfaces")]
    public IActionResult GetNetworkInterfaces()
    {
        if (RequireAdmin() is { } f) return f;
        return Ok(_vpnGuard.GetNetworkInterfaces());
    }

    [HttpPost("vpn/home-ip")]
    public async Task<IActionResult> RememberHomeIp([FromQuery] bool clear = false, CancellationToken ct = default)
    {
        if (RequireAdmin() is { } f) return f;
        if (clear)
        {
            await _policyService.SetHomeIpHashAsync(null, ct);
            return Ok(new { message = "Home IP guard cleared." });
        }

        var ip = await _vpnGuard.GetExternalIpAsync(forceRefresh: true, ct);
        if (string.IsNullOrWhiteSpace(ip))
            return BadRequest(new { error = "Could not detect current public IP." });

        await _policyService.SetHomeIpHashAsync(ip, ct);
        return Ok(new { message = "Current public IP saved (hashed) as your Home ISP IP guard." });
    }

    // ── Policy Endpoints ──

    [HttpGet("policy")]
    public async Task<IActionResult> GetPolicy(CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        return Ok(await _policyService.GetPolicyAsync(ct));
    }

    [HttpPut("policy")]
    public async Task<IActionResult> UpdatePolicy([FromBody] UpdateDownloadPolicyRequest req, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        var updated = await _policyService.UpdatePolicyAsync(req, ct);
        _manager.NotifyWork();
        return Ok(updated);
    }

    [HttpPost("qbittorrent/test")]
    public async Task<IActionResult> TestQBittorrent(CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        return Ok(await _qbit.TestConnectionAsync(ct));
    }

    // ── Add Downloads (Torrent / HTTP / yt-dlp / LAN Upload) ──

    [HttpPost("torrent/magnet")]
    public async Task<IActionResult> AddMagnet([FromBody] AddMagnetRequest req, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        if (string.IsNullOrWhiteSpace(req.MagnetUri) || !req.MagnetUri.Trim().StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Please provide a valid magnet: URI." });

        var policy = await _policyService.GetPolicyAsync(ct);
        var homeHash = await _policyService.GetHomeIpHashAsync(ct);
        var (allowed, reason, _) = await _vpnGuard.EvaluateTorrentAllowedAsync(policy, homeHash, ct);
        if (!allowed)
            return StatusCode(423, new { error = $"Blocked by VPN Kill-Switch: {reason}" });

        var backend = req.Backend ?? policy.DefaultTorrentBackend;
        var method = backend.Equals("QBittorrent", StringComparison.OrdinalIgnoreCase)
            ? DownloadMethod.TorrentQBittorrent
            : DownloadMethod.TorrentBuiltIn;

        var jobId = Guid.NewGuid();
        var magnet = MonoTorrent.MagnetLink.Parse(req.MagnetUri.Trim());
        var job = BuildJob(jobId, magnet.Name ?? $"Magnet ({magnet.InfoHashes.V1OrV2.ToHex()[..8]})", method, req.MagnetUri.Trim(), policy, req.Overrides);
        job.InfoHash = magnet.InfoHashes.V1OrV2.ToHex();

        _db.DownloadJobs.Add(job);
        await _db.SaveChangesAsync(ct);
        _manager.NotifyWork();
        _manager.NotifyWork();
        return Ok(ToDto(job, new()));
    }

    [HttpPost("torrent/inspect")]
    public async Task<IActionResult> InspectTorrent(IFormFile file, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        if (file is null || file.Length == 0 || file.Length > 20 * 1024 * 1024)
            return BadRequest(new { error = "Invalid .torrent file." });

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var policy = await _policyService.GetPolicyAsync(ct);
        try
        {
            return Ok(MonoTorrentProvider.InspectTorrentBytes(ms.ToArray(), policy.BlockDangerousExtensions));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = $"Could not parse .torrent file: {ex.Message}" });
        }
    }

    [HttpPost("torrent/file")]
    public async Task<IActionResult> AddTorrentFile(
        [FromForm] IFormFile file,
        [FromForm] string? backend,
        [FromForm] string? overridesJson,
        CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        if (file is null || file.Length == 0 || file.Length > 20 * 1024 * 1024)
            return BadRequest(new { error = "Invalid .torrent file." });

        var policy = await _policyService.GetPolicyAsync(ct);
        var homeHash = await _policyService.GetHomeIpHashAsync(ct);
        var (allowed, reason, _) = await _vpnGuard.EvaluateTorrentAllowedAsync(policy, homeHash, ct);
        if (!allowed)
            return StatusCode(423, new { error = $"Blocked by VPN Kill-Switch: {reason}" });

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        var inspected = MonoTorrentProvider.InspectTorrentBytes(bytes, policy.BlockDangerousExtensions);

        DownloadOverridesDto? overrides = null;
        if (!string.IsNullOrWhiteSpace(overridesJson))
            overrides = JsonSerializer.Deserialize<DownloadOverridesDto>(overridesJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        var effectiveBackend = backend ?? policy.DefaultTorrentBackend;
        var method = effectiveBackend.Equals("QBittorrent", StringComparison.OrdinalIgnoreCase)
            ? DownloadMethod.TorrentQBittorrent
            : DownloadMethod.TorrentBuiltIn;

        var jobId = Guid.NewGuid();
        var metaPath = Path.Combine(_policyService.TorrentsMetaDir, $"{jobId:N}.torrent");
        await System.IO.File.WriteAllBytesAsync(metaPath, bytes, ct);

        var job = BuildJob(jobId, inspected.Name, method, file.FileName, policy, overrides);
        job.InfoHash = inspected.InfoHash;
        job.TotalBytes = inspected.TotalBytes;
        job.TorrentFilePath = metaPath;

        _db.DownloadJobs.Add(job);
        await _db.SaveChangesAsync(ct);
        _manager.NotifyWork();
        _manager.NotifyWork();
        return Ok(ToDto(job, new()));
    }

    [HttpPost("http")]
    public async Task<IActionResult> AddHttpDownload([FromBody] AddHttpDownloadRequest req, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        var (valid, err, uri) = await DownloadSecurityValidator.ValidateExternalHttpUrlAsync(req.Url, ct: ct);
        if (!valid || uri is null)
            return BadRequest(new { error = err ?? "Invalid URL." });

        var policy = await _policyService.GetPolicyAsync(ct);
        var name = !string.IsNullOrWhiteSpace(req.CustomFileName)
            ? DownloadSecurityValidator.SanitizeFileName(req.CustomFileName)
            : DownloadSecurityValidator.SanitizeFileName(Path.GetFileName(uri.LocalPath));

        if (policy.BlockDangerousExtensions && DownloadSecurityValidator.IsBlockedDangerousFile(name))
            return BadRequest(new { error = $"Blocked dangerous file extension: {Path.GetExtension(name)}" });

        var jobId = Guid.NewGuid();
        var job = BuildJob(jobId, name, DownloadMethod.DirectHttp, uri.AbsoluteUri, policy, req.Overrides);
        _db.DownloadJobs.Add(job);
        await _db.SaveChangesAsync(ct);
        _manager.NotifyWork();
        _manager.NotifyWork();
        return Ok(ToDto(job, new()));
    }

    [HttpPost("ytdlp/probe")]
    public async Task<IActionResult> ProbeYtDlp([FromBody] AddYtDlpDownloadRequest req, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        try
        {
            return Ok(await _ytDlp.ProbeUrlAsync(req.Url, ct));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("ytdlp")]
    public async Task<IActionResult> AddYtDlp([FromBody] AddYtDlpDownloadRequest req, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        var (valid, err, uri) = await DownloadSecurityValidator.ValidateExternalHttpUrlAsync(req.Url, ct: ct);
        if (!valid || uri is null)
            return BadRequest(new { error = err ?? "Invalid URL." });

        var policy = await _policyService.GetPolicyAsync(ct);
        if (!policy.YtDlpAvailable)
            return BadRequest(new { error = "yt-dlp.exe is not installed yet. Click 'Install yt-dlp' first." });

        var jobId = Guid.NewGuid();
        var job = BuildJob(jobId, uri.Host + uri.AbsolutePath, DownloadMethod.YtDlp, uri.AbsoluteUri, policy, req.Overrides);
        job.YtDlpQuality = req.Quality ?? policy.YtDlpDefaultQuality;
        job.YtDlpContainer = req.Container ?? policy.YtDlpPreferredContainer;

        _db.DownloadJobs.Add(job);
        await _db.SaveChangesAsync(ct);
        _manager.NotifyWork();
        _manager.NotifyWork();
        return Ok(ToDto(job, new()));
    }

    [HttpPost("tools/install-ytdlp")]
    public async Task<IActionResult> InstallYtDlp(CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        try
        {
            var path = await _ytDlp.InstallYtDlpAsync(ct);
            return Ok(new { installed = true, path });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = $"Failed to install yt-dlp: {ex.Message}" });
        }
    }

    [HttpPost("upload")]
    [DisableRequestSizeLimit]
    [RequestFormLimits(MultipartBodyLengthLimit = long.MaxValue)]
    public async Task<IActionResult> UploadFromLan(
        [FromForm] IFormFile file,
        [FromForm] string? overridesJson,
        CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "No file uploaded." });

        var policy = await _policyService.GetPolicyAsync(ct);
        var cleanName = DownloadSecurityValidator.SanitizeFileName(Path.GetFileName(file.FileName));
        if (policy.BlockDangerousExtensions && DownloadSecurityValidator.IsBlockedDangerousFile(cleanName))
            return BadRequest(new { error = $"Blocked dangerous file extension: {Path.GetExtension(cleanName)}" });
        if (!DownloadSecurityValidator.IsAllowedMediaOrSubtitle(cleanName) && !cleanName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Only video, subtitle, or .zip files are allowed for LAN upload." });

        DownloadOverridesDto? overrides = null;
        if (!string.IsNullOrWhiteSpace(overridesJson))
            overrides = JsonSerializer.Deserialize<DownloadOverridesDto>(overridesJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        var jobId = Guid.NewGuid();
        var job = BuildJob(jobId, Path.GetFileNameWithoutExtension(cleanName), DownloadMethod.LanUpload, cleanName, policy, overrides);
        Directory.CreateDirectory(job.StagingPath);
        var destPath = DownloadSecurityValidator.ValidateSafeChildPath(job.StagingPath, cleanName);

        await using (var fs = System.IO.File.Create(destPath))
        {
            await file.CopyToAsync(fs, ct);
        }

        job.DownloadedBytes = file.Length;
        job.TotalBytes = file.Length;
        job.ProgressPercent = 100;
        job.DownloadCompletedAt = DateTime.UtcNow;
        job.Status = DownloadStatus.AwaitingImport;
        job.StatusMessage = "Uploaded to staging";
        _db.DownloadJobs.Add(job);
        await _db.SaveChangesAsync(ct);
        _manager.NotifyWork();

        var autoImport = job.AutoImportOverride ?? policy.AutoImportOnComplete;
        if (autoImport && (job.TargetLibraryId ?? policy.DefaultTargetLibraryId).HasValue)
        {
            await _manager.TriggerManualImportAsync(job.Id, new ManualImportRequest(), ct);
            var refreshed = await _db.DownloadJobs.FindAsync([job.Id], ct);
            return Ok(ToDto(refreshed ?? job, new()));
        }

        return Ok(ToDto(job, new()));
    }

    // ── Job Controls ──

    [HttpGet("{id:guid}/files")]
    public async Task<IActionResult> GetFiles(Guid id, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        return Ok(await _manager.GetJobFilesAsync(id, ct));
    }

    [HttpPut("{id:guid}/files")]
    public async Task<IActionResult> SetFiles(Guid id, [FromBody] List<int> selectedIndices, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        await _manager.SetJobFilesAsync(id, selectedIndices, ct);
        return Ok(new { updated = true });
    }

    [HttpPost("{id:guid}/pause")]
    public async Task<IActionResult> Pause(Guid id, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        await _manager.PauseJobAsync(id, ct);
        return Ok(new { paused = true });
    }

    [HttpPost("{id:guid}/resume")]
    public async Task<IActionResult> Resume(Guid id, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        try
        {
            await _manager.ResumeJobAsync(id, ct);
            return Ok(new { resumed = true });
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(423, new { error = ex.Message });
        }
    }

    [HttpPost("{id:guid}/import")]
    public async Task<IActionResult> ManualImport(Guid id, [FromBody] ManualImportRequest req, CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        var res = await _manager.TriggerManualImportAsync(id, req ?? new ManualImportRequest(), ct);
        return res.Success ? Ok(res) : BadRequest(new { error = res.Message });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, [FromQuery] bool deleteFiles = false, CancellationToken ct = default)
    {
        if (RequireAdmin() is { } f) return f;
        await _manager.DeleteJobAsync(id, deleteFiles, ct);
        return Ok(new { deleted = true });
    }

    [HttpPost("clear-completed")]
    public async Task<IActionResult> ClearCompleted(CancellationToken ct)
    {
        if (RequireAdmin() is { } f) return f;
        var done = await _db.DownloadJobs
            .Where(j => j.Status == DownloadStatus.Completed || j.Status == DownloadStatus.Cancelled || j.Status == DownloadStatus.Failed)
            .ToListAsync(ct);
        _db.DownloadJobs.RemoveRange(done);
        await _db.SaveChangesAsync(ct);
        return Ok(new { removed = done.Count });
    }

    private static DownloadJob BuildJob(
        Guid id,
        string name,
        DownloadMethod method,
        string sourceUri,
        DownloadPolicyDto policy,
        DownloadOverridesDto? o)
    {
        return new DownloadJob
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? "Download" : name[..Math.Min(name.Length, 250)],
            Method = method,
            SourceUri = sourceUri,
            TargetLibraryId = o?.TargetLibraryId ?? policy.DefaultTargetLibraryId,
            TargetSubfolder = string.IsNullOrWhiteSpace(o?.TargetSubfolder) ? null : o!.TargetSubfolder.Trim(),
            AutoImportOverride = o?.AutoImportOverride,
            TransferModeOverride = o?.TransferModeOverride,
            AutoScanOverride = o?.AutoScanOverride,
            AutoAiClassifyOverride = o?.AutoAiClassifyOverride,
            AutoUpscalePresetOverride = string.IsNullOrWhiteSpace(o?.AutoUpscalePresetOverride) ? null : o!.AutoUpscalePresetOverride,
            AutoUpscaleMaxHeightOverride = o?.AutoUpscaleMaxHeightOverride,
            MaxSeedRatioOverride = o?.MaxSeedRatioOverride,
            MaxSeedMinutesOverride = o?.MaxSeedMinutesOverride,
            SequentialDownload = o?.SequentialDownload ?? policy.SequentialByDefault,
            SelectedFilesJson = o?.SelectedFileIndices is { Count: > 0 } ? JsonSerializer.Serialize(o.SelectedFileIndices) : "[]",
            StagingPath = Path.Combine(policy.StagingDir, id.ToString("N")),
            Status = DownloadStatus.Queued,
            StatusMessage = "Queued"
        };
    }

    private static DownloadJobDto ToDto(DownloadJob j, Dictionary<Guid, string> libs)
    {
        List<string> imported = [];
        try { imported = JsonSerializer.Deserialize<List<string>>(j.ImportedPathsJson) ?? []; } catch { }

        return new DownloadJobDto(
            j.Id, j.Name, j.Method, j.InfoHash,
            j.TargetLibraryId,
            j.TargetLibraryId.HasValue && libs.TryGetValue(j.TargetLibraryId.Value, out var ln) ? ln : null,
            j.TargetSubfolder,
            j.Status, j.ProgressPercent, j.DownloadedBytes, j.TotalBytes, j.UploadedBytes,
            j.DownloadSpeedBytesPerSec, j.UploadSpeedBytesPerSec, j.Seeders, j.Leechers,
            j.EtaSeconds, j.Ratio, j.StatusMessage, j.ErrorMessage, imported,
            j.SequentialDownload, j.AutoImportOverride, j.TransferModeOverride, j.AutoUpscalePresetOverride,
            j.CreatedAt, j.StartedAt, j.DownloadCompletedAt, j.ImportedAt, j.CompletedAt);
    }
}
