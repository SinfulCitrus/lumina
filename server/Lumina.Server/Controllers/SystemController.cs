using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Controllers;

[ApiController]
[Route("api/v1/system")]
public class SystemController(LuminaDbContext db, SettingsService settings) : ControllerBase
{
    [HttpGet("info")]
    public async Task<ActionResult<SystemInfoDto>> GetInfo([FromQuery] bool refreshTools = false)
    {
        var cfg = await settings.GetSettingsAsync();
        var serverId = await settings.GetServerIdAsync();
        var tools = await settings.GetToolStatusAsync(refreshTools);

        var upscaledVersions = await db.MediaVersions.Where(v => !v.IsOriginal).ToListAsync();
        var totalItems = await db.MediaItems.CountAsync();

        return Ok(new SystemInfoDto(
            ServerId: serverId,
            ServerName: cfg.ServerName,
            Version: "1.0.0 (.NET 11)",
            HttpPort: settings.HttpPort,
            DiscoveryUdpPort: settings.DiscoveryUdpPort,
            LanUrls: settings.GetLanUrls(),
            Tools: tools,
            UpscaledStorageBytes: upscaledVersions.Sum(v => v.FileSizeBytes),
            TotalMediaItems: totalItems,
            UpscaledVersionsCount: upscaledVersions.Count));
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("settings")]
    public async Task<ActionResult<SettingsDto>> GetSettings() => Ok(await settings.GetSettingsAsync());

    [Authorize(Roles = "Admin")]
    [HttpPut("settings")]
    public async Task<ActionResult<SettingsDto>> UpdateSettings([FromBody] UpdateSettingsRequest req) =>
        Ok(await settings.UpdateSettingsAsync(req));

    [Authorize(Roles = "Admin")]
    [HttpPost("test-tools")]
    public async Task<ActionResult<ToolStatusDto>> TestTools() =>
        Ok(await settings.GetToolStatusAsync(forceRefresh: true));

    [Authorize]
    [HttpGet("stats")]
    public async Task<ActionResult<WatchStatsDto>> GetStats()
    {
        var progresses = await db.WatchProgresses.Include(w => w.MediaItem).ThenInclude(m => m.Series).ToListAsync();
        var totalSeconds = progresses.Sum(w => w.IsCompleted && w.DurationSeconds > 0 ? w.DurationSeconds : w.PositionSeconds);
        var completedCount = progresses.Count(w => w.IsCompleted);

        var totalItems = await db.MediaItems.CountAsync();
        var totalSeries = await db.Series.CountAsync();

        var completedJobs = await db.UpscaleJobs.Where(j => j.Status == Models.UpscaleJobStatus.Completed).ToListAsync();
        var avgFps = completedJobs.Count > 0 && completedJobs.Any(j => j.CurrentFps > 0)
            ? Math.Round(completedJobs.Where(j => j.CurrentFps > 0).Average(j => j.CurrentFps), 1)
            : 0;

        var versions = await db.MediaVersions.Select(v => new { v.IsOriginal, v.FileSizeBytes }).ToListAsync();
        var upscaledBytes = versions.Where(v => !v.IsOriginal).Sum(v => v.FileSizeBytes);
        var originalBytes = versions.Where(v => v.IsOriginal).Sum(v => v.FileSizeBytes);

        var allSeries = await db.Series.Include(s => s.Episodes).ToListAsync();
        var watchedIds = progresses.Where(w => w.IsCompleted || w.PositionSeconds > 30).Select(w => w.MediaItemId).ToHashSet();

        var topSeries = allSeries
            .Select(s => new TopWatchedSeriesDto(
                s.Id,
                s.Title,
                s.Episodes.Count(e => watchedIds.Contains(e.Id)),
                s.Episodes.Count,
                s.PosterPath is not null ? $"/api/v1/media/images/series/{s.Id}/poster" : null))
            .Where(s => s.WatchedEpisodes > 0)
            .OrderByDescending(s => s.WatchedEpisodes)
            .Take(6)
            .ToList();

        return Ok(new WatchStatsDto(
            TotalHoursWatched: Math.Round(totalSeconds / 3600.0, 1),
            CompletedItemsCount: completedCount,
            TotalMediaItems: totalItems,
            TotalSeriesCount: totalSeries,
            CompletedUpscaleJobs: completedJobs.Count,
            AverageUpscaleFps: avgFps,
            UpscaledStorageBytes: upscaledBytes,
            OriginalStorageBytes: originalBytes,
            TopSeries: topSeries));
    }
}
