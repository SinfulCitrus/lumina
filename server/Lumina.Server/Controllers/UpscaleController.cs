using Lumina.Compute.Core;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Extensions;
using Lumina.Server.Models;
using Lumina.Server.Services;
using Lumina.Server.Services.Compute;
using Lumina.Server.Services.Storage;
using Lumina.Server.Services.Upscaling;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/upscale")]
public class UpscaleController(
    LuminaDbContext db,
    SettingsService settings,
    UpscaleWorkerService worker,
    ComputeNodeRegistry computeRegistry,
    RemoteComputeClient remoteCompute,
    StorageAccessService storageAccess,
    IEnumerable<IUpscaleEngine> engines) : ControllerBase
{
    [HttpGet("presets")]
    public async Task<ActionResult<List<UpscalePresetDto>>> GetPresets(CancellationToken ct)
    {
        var dtos = UpscalePresetCatalog.ToDtos(await settings.GetToolStatusAsync());
        var updated = new List<UpscalePresetDto>(dtos.Count);
        foreach (var d in dtos)
        {
            if (d.IsAvailable)
            {
                updated.Add(d);
                continue;
            }
            var coreEngine = d.Engine == UpscaleEngineType.RealEsrganVulkan
                ? ComputeEngineType.RealEsrganVulkan
                : ComputeEngineType.FfmpegNvenc;
            var remoteAvail = await computeRegistry.IsAnyOnlineNodeSupportingAsync(coreEngine, d.ModelName, ct);
            updated.Add(remoteAvail ? d with { IsAvailable = true } : d);
        }
        return Ok(updated);
    }

    [HttpGet("queue/status")]
    public async Task<ActionResult<UpscaleQueueStatusDto>> GetQueueStatus() =>
        Ok(await worker.GetQueueStatusAsync());

    [Authorize(Roles = "Admin")]
    [HttpPut("queue/policy")]
    public async Task<ActionResult<UpscaleQueueStatusDto>> UpdateQueuePolicy([FromBody] UpdateUpscaleQueuePolicyRequest req) =>
        Ok(await worker.UpdateQueuePolicyAsync(req));

    /// <summary>
    /// Generates a quick 4–5 second Original vs Upscaled comparison clip at the chosen timestamp
    /// so users can visually compare presets before committing to a full-length upscale.
    /// </summary>
    [HttpPost("preview")]
    public async Task<ActionResult<UpscalePreviewResponse>> GeneratePreview([FromBody] UpscalePreviewRequest req, CancellationToken ct)
    {
        var preset = UpscalePresetCatalog.GetById(req.PresetId);
        if (preset is null) return BadRequest(new { error = $"Unknown preset '{req.PresetId}'." });

        var coreEngine = preset.Engine == UpscaleEngineType.RealEsrganVulkan
            ? ComputeEngineType.RealEsrganVulkan
            : ComputeEngineType.FfmpegNvenc;
        var remoteNode = await computeRegistry.SelectNodeForWorkloadAsync(ComputeWorkloadType.Upscaling, coreEngine, ct);
        var engine = engines.FirstOrDefault(e => e.EngineType == preset.Engine);
        if (remoteNode is null && engine is null)
            return BadRequest(new { error = "Upscale engine unavailable." });

        var item = await db.MediaItems.Include(m => m.Versions).FirstOrDefaultAsync(m => m.Id == req.MediaItemId, ct);
        var source = item?.Versions.FirstOrDefault(v => v.IsOriginal) ?? item?.Versions.FirstOrDefault();
        if (item is null || source is null || !await storageAccess.ExistsAsync(source.StorageNodeId, source.FilePath, ct))
            return NotFound(new { error = "Source media file not found." });

        var cfg = await settings.GetSettingsAsync();
        var previewsRoot = Path.Combine(settings.DataDir, "previews");
        if (Directory.Exists(previewsRoot))
        {
            var staleCutoff = DateTime.UtcNow.AddHours(-2);
            foreach (var dir in Directory.GetDirectories(previewsRoot))
            {
                try
                {
                    if (Directory.GetCreationTimeUtc(dir) < staleCutoff)
                        Directory.Delete(dir, recursive: true);
                }
                catch { }
            }
        }
        var previewId = Guid.NewGuid().ToString("N")[..12];
        var previewDir = Path.Combine(previewsRoot, previewId);
        Directory.CreateDirectory(previewDir);

        var dur = Math.Clamp(req.DurationSeconds, 1.5, 6);
        var start = Math.Clamp(req.StartSeconds, 0, Math.Max(0, item.DurationSeconds - dur));
        var origClip = Path.Combine(previewDir, "original.mp4");
        var upscaledClip = Path.Combine(previewDir, "upscaled.mp4");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var startStr = start.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        var durStr = dur.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);

        try
        {
            string? directSourceUrl = source.StorageNodeId.HasValue
                ? await storageAccess.BuildSignedReadUrlAsync(source.StorageNodeId.Value, source.FilePath, TimeSpan.FromMinutes(15), ct)
                : null;
            var extractInput = directSourceUrl ?? source.FilePath;

            // Extract clean MP4 sample clip for side-by-side Original view
            var extRes = await ProcessRunner.RunCaptureAsync(
                cfg.FfmpegPath,
                $"-y -ss {startStr} -t {durStr} -i \"{extractInput}\" -c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -c:a aac -movflags +faststart \"{origClip}\"",
                TimeSpan.FromSeconds(45),
                cancellationToken: ct);
            if (extRes.ExitCode != 0 || !System.IO.File.Exists(origClip))
                return StatusCode(500, new { error = "Failed to extract preview clip." });

            if (remoteNode is not null)
            {
                var reqBaseUrl = $"{Request.Scheme}://{Request.Host}";
                var remoteBytes = await remoteCompute.GenerateRemotePreviewAsync(
                    remoteNode, source.Id, source.FilePath, preset.Id,
                    start, dur, source.Width, source.Height, source.FrameRate, reqBaseUrl, ct, directSourceUrl);
                await System.IO.File.WriteAllBytesAsync(upscaledClip, remoteBytes, ct);
            }
            else
            {
                var upscaleReq = new UpscaleRequest(
                    JobId: Guid.NewGuid(),
                    SourceFilePath: origClip,
                    OutputFilePath: upscaledClip,
                    DurationSeconds: dur,
                    SourceWidth: source.Width,
                    SourceHeight: source.Height,
                    FrameRate: source.FrameRate,
                    Preset: preset);

                await engine!.UpscaleAsync(upscaleReq, new Progress<UpscaleProgressUpdate>(), ct);
            }
            sw.Stop();

            var token = Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase);
            var tokenQs = string.IsNullOrEmpty(token) ? "" : $"?token={Uri.EscapeDataString(token)}";
            return Ok(new UpscalePreviewResponse(
                PreviewId: previewId,
                OriginalClipUrl: $"/api/v1/upscale/preview/{previewId}/original.mp4{tokenQs}",
                UpscaledClipUrl: $"/api/v1/upscale/preview/{previewId}/upscaled.mp4{tokenQs}",
                PresetName: preset.Name,
                ElapsedSeconds: Math.Round(sw.Elapsed.TotalSeconds, 1)));
        }
        catch (OperationCanceledException)
        {
            return StatusCode(499);
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = ex.Message });
        }
    }

    [HttpGet("preview/{previewId}/{variant}.mp4")]
    public IActionResult GetPreviewClip(string previewId, string variant)
    {
        var safeId = Path.GetFileName(previewId);
        var safeVar = variant is "original" or "upscaled" ? variant : "original";
        var fullPath = Path.Combine(settings.DataDir, "previews", safeId, $"{safeVar}.mp4");
        if (!System.IO.File.Exists(fullPath)) return NotFound();
        return PhysicalFile(fullPath, "video/mp4", enableRangeProcessing: true);
    }

    /// <summary>
    /// Deletes upscaled versions for items already marked watched to reclaim disk space.
    /// </summary>
    [Authorize(Roles = "Admin")]
    [HttpPost("purge-watched")]
    public async Task<ActionResult<object>> PurgeWatchedUpscales()
    {
        var watchedItemIds = await db.WatchProgresses
            .Where(w => w.IsCompleted)
            .Select(w => w.MediaItemId)
            .Distinct()
            .ToListAsync();

        var upscaled = await db.MediaVersions
            .Where(v => !v.IsOriginal && watchedItemIds.Contains(v.MediaItemId))
            .ToListAsync();

        long freedBytes = 0;
        foreach (var v in upscaled)
        {
            freedBytes += v.FileSizeBytes;
            try { await storageAccess.DeleteFileAsync(v.StorageNodeId, v.FilePath); } catch { }
        }

        db.MediaVersions.RemoveRange(upscaled);
        await db.SaveChangesAsync();
        return Ok(new { removedCount = upscaled.Count, freedBytes });
    }

    [HttpGet("jobs")]
    public async Task<ActionResult<List<UpscaleJobDto>>> GetJobs()
    {
        var jobs = await db.UpscaleJobs
            .Include(j => j.MediaItem).ThenInclude(m => m.Series)
            .OrderByDescending(j => j.CreatedAt)
            .Take(100)
            .ToListAsync();

        return Ok(jobs.Select(j => j.ToDto()).ToList());
    }

    [HttpPost("jobs")]
    public async Task<ActionResult<UpscaleJobDto>> Enqueue([FromBody] EnqueueUpscaleRequest req)
    {
        var preset = UpscalePresetCatalog.GetById(req.PresetId);
        if (preset is null)
            return BadRequest(new { error = $"Unknown preset '{req.PresetId}'." });

        var item = await db.MediaItems
            .Include(m => m.Series).Include(m => m.Versions)
            .FirstOrDefaultAsync(m => m.Id == req.MediaItemId);
        if (item is null) return NotFound(new { error = "Media item not found." });

        var sourceVersion = req.SourceVersionId.HasValue
            ? item.Versions.FirstOrDefault(v => v.Id == req.SourceVersionId.Value)
            : item.Versions.FirstOrDefault(v => v.IsOriginal) ?? item.Versions.FirstOrDefault();

        if (sourceVersion is null)
            return BadRequest(new { error = "No source version available for this item." });

        var targetHeight = preset.TargetHeight ?? (sourceVersion.Height > 0 ? sourceVersion.Height * (preset.ScaleFactor ?? 2) : 1080);

        var job = new UpscaleJob
        {
            MediaItemId = item.Id,
            MediaItem = item,
            SourceVersionId = sourceVersion.Id,
            Engine = preset.Engine,
            PresetId = preset.Id,
            TargetHeight = targetHeight,
            Status = UpscaleJobStatus.Queued,
            CurrentStage = "Queued"
        };

        db.UpscaleJobs.Add(job);
        await db.SaveChangesAsync();
        worker.NotifyNewJob();

        return Ok(job.ToDto());
    }

    [HttpPost("jobs/batch")]
    public async Task<ActionResult<object>> BatchEnqueue([FromBody] BatchUpscaleRequest req)
    {
        var preset = UpscalePresetCatalog.GetById(req.PresetId);
        if (preset is null)
            return BadRequest(new { error = $"Unknown preset '{req.PresetId}'." });

        var query = db.MediaItems.Include(m => m.Versions).AsQueryable();
        if (req.MediaItemIds is { Count: > 0 }) query = query.Where(m => req.MediaItemIds.Contains(m.Id));
        if (req.SeriesId.HasValue) query = query.Where(m => m.SeriesId == req.SeriesId.Value);
        if (req.SeasonNumber.HasValue) query = query.Where(m => m.SeasonNumber == req.SeasonNumber.Value);
        if (req.LibraryId.HasValue) query = query.Where(m => m.LibraryId == req.LibraryId.Value);

        var items = await query.OrderBy(m => m.SeasonNumber).ThenBy(m => m.EpisodeNumber).ThenBy(m => m.Title).ToListAsync();
        int enqueued = 0;

        foreach (var item in items)
        {
            var original = item.Versions.FirstOrDefault(v => v.IsOriginal);
            if (original is null) continue;
            if (req.MaxSourceHeight.HasValue && original.Height > req.MaxSourceHeight.Value) continue;
            if (item.Versions.Any(v => v.UpscalePreset == preset.Id)) continue;

            var targetHeight = preset.TargetHeight ?? (original.Height > 0 ? original.Height * (preset.ScaleFactor ?? 2) : 1080);
            db.UpscaleJobs.Add(new UpscaleJob
            {
                MediaItemId = item.Id,
                SourceVersionId = original.Id,
                Engine = preset.Engine,
                PresetId = preset.Id,
                TargetHeight = targetHeight,
                Status = UpscaleJobStatus.Queued,
                CurrentStage = "Queued (Batch)"
            });
            enqueued++;
        }

        await db.SaveChangesAsync();
        if (enqueued > 0) worker.NotifyNewJob();

        return Ok(new { enqueued });
    }

    [HttpPost("jobs/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id)
    {
        var job = await db.UpscaleJobs.FindAsync(id);
        if (job is null) return NotFound();

        if (job.Status == UpscaleJobStatus.Running)
        {
            worker.CancelRunningJob(id);
        }
        else if (job.Status == UpscaleJobStatus.Queued)
        {
            job.Status = UpscaleJobStatus.Cancelled;
            job.CurrentStage = "Cancelled";
            job.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        return Ok(new { status = "cancelling" });
    }

    [HttpPost("jobs/{id:guid}/retry")]
    public async Task<IActionResult> Retry(Guid id)
    {
        var job = await db.UpscaleJobs.FindAsync(id);
        if (job is null) return NotFound();

        job.Status = UpscaleJobStatus.Queued;
        job.ProgressPercent = 0;
        job.CurrentStage = "Queued (Retry)";
        job.ErrorMessage = null;
        job.StartedAt = null;
        job.CompletedAt = null;
        await db.SaveChangesAsync();
        worker.NotifyNewJob();

        return Ok(new { status = "queued" });
    }

    [HttpDelete("jobs/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var job = await db.UpscaleJobs.FindAsync(id);
        if (job is null) return NotFound();
        if (job.Status == UpscaleJobStatus.Running)
            worker.CancelRunningJob(id);

        db.UpscaleJobs.Remove(job);
        await db.SaveChangesAsync();
        return NoContent();
    }
}
