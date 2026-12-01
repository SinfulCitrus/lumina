using System.Security.Claims;
using System.Text.Json;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Extensions;
using Lumina.Server.Models;
using Lumina.Server.Services;
using Lumina.Server.Services.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/media")]
public class MediaController(
    LuminaDbContext db,
    SettingsService settings,
    StorageAccessService storageAccess,
    StorageNodeRegistry storageRegistry) : ControllerBase
{
    private Guid GetUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("home")]
    public async Task<ActionResult<HomeFeedDto>> GetHome()
    {
        var userId = GetUserId();
        var progressMap = await db.WatchProgresses
            .Where(w => w.UserId == userId)
            .ToDictionaryAsync(w => w.MediaItemId);

        List<Guid> continueIds =
        [
            .. progressMap.Values
                .Where(w => !w.IsCompleted && w.PositionSeconds > 5)
                .OrderByDescending(w => w.LastWatchedAt)
                .Take(12)
                .Select(w => w.MediaItemId)
        ];

        var continueItems = await db.MediaItems
            .Include(m => m.Library).Include(m => m.Series).Include(m => m.Versions)
            .Where(m => continueIds.Contains(m.Id))
            .ToListAsync();

        List<MediaItemSummaryDto> continueDtos =
        [
            .. continueIds
                .Select(id => continueItems.FirstOrDefault(m => m.Id == id))
                .OfType<MediaItem>()
                .Select(m => m.ToSummary(progressMap.GetValueOrDefault(m.Id)))
        ];

        List<MediaItemSummaryDto> nextUp = [];
        var completedEpSeries = await db.WatchProgresses
            .Where(w => w.UserId == userId && w.IsCompleted && w.MediaItem.SeriesId != null)
            .OrderByDescending(w => w.LastWatchedAt)
            .Select(w => new { SeriesId = w.MediaItem.SeriesId!.Value, w.MediaItem.SeasonNumber, w.MediaItem.EpisodeNumber })
            .ToListAsync();

        HashSet<Guid> seenSeries = [];
        foreach (var entry in completedEpSeries)
        {
            if (!seenSeries.Add(entry.SeriesId)) continue;
            var nextEp = await db.MediaItems
                .Include(m => m.Library).Include(m => m.Series).Include(m => m.Versions)
                .Where(m => m.SeriesId == entry.SeriesId &&
                            (m.SeasonNumber > entry.SeasonNumber ||
                             (m.SeasonNumber == entry.SeasonNumber && m.EpisodeNumber > entry.EpisodeNumber)))
                .OrderBy(m => m.SeasonNumber).ThenBy(m => m.EpisodeNumber)
                .FirstOrDefaultAsync();

            if (nextEp is not null && !(progressMap.TryGetValue(nextEp.Id, out var p) && p.IsCompleted))
                nextUp.Add(nextEp.ToSummary(progressMap.GetValueOrDefault(nextEp.Id)));
            if (nextUp.Count >= 10) break;
        }

        var recentMovies = (await db.MediaItems
            .Include(m => m.Library).Include(m => m.Versions)
            .Where(m => m.Library.Type == LibraryType.Movies)
            .OrderByDescending(m => m.AddedAt)
            .Take(20)
            .ToListAsync())
            .OrderBy(m => m.GetRelativeFolderPath(), NaturalStringComparer.Instance)
            .ThenBy(m => m.Title, NaturalStringComparer.Instance)
            .ToList();

        var recentSeries = await db.Series
            .Include(s => s.Episodes).ThenInclude(e => e.Versions)
            .OrderByDescending(s => s.AddedAt)
            .Take(20)
            .ToListAsync();

        // Smart Hero priority:
        // 1. Most recent Continue Watching item
        // 2. Top Next Up episode
        // 3. First upscaled movie/episode
        // 4. Highest-rated / newest movie or S1E1 of newest series (never a random middle episode)
        var heroItem =
            (continueIds.Count > 0 ? continueItems.FirstOrDefault(m => m.Id == continueIds[0]) : null)
            ?? (nextUp.Count > 0
                ? await db.MediaItems.Include(m => m.Library).Include(m => m.Series).Include(m => m.Versions).FirstOrDefaultAsync(m => m.Id == nextUp[0].Id)
                : null)
            ?? await db.MediaItems
                .Include(m => m.Library).Include(m => m.Series).Include(m => m.Versions)
                .Where(m => m.Versions.Any(v => !v.IsOriginal))
                .OrderByDescending(m => m.AddedAt)
                .FirstOrDefaultAsync()
            ?? recentMovies.FirstOrDefault()
            ?? await db.MediaItems
                .Include(m => m.Library).Include(m => m.Series).Include(m => m.Versions)
                .OrderBy(m => m.SeasonNumber ?? 1)
                .ThenBy(m => m.EpisodeNumber ?? 1)
                .ThenByDescending(m => m.Rating ?? 0)
                .FirstOrDefaultAsync();

        return Ok(new HomeFeedDto(
            Hero: heroItem?.ToDetail(progressMap.GetValueOrDefault(heroItem.Id), null),
            ContinueWatching: continueDtos,
            NextUp: nextUp,
            RecentlyAddedMovies: [.. recentMovies.Select(m => m.ToSummary(progressMap.GetValueOrDefault(m.Id)))],
            RecentlyAddedSeries: [.. recentSeries.Select(s => s.ToSummary())]));
    }

    [HttpGet("items")]
    public async Task<ActionResult<List<MediaItemSummaryDto>>> GetItems(
        [FromQuery] Guid? libraryId = null,
        [FromQuery] LibraryType? type = null,
        [FromQuery] string? search = null,
        [FromQuery] bool? upscaledOnly = null,
        [FromQuery] string? sort = "title")
    {
        var userId = GetUserId();
        var query = db.MediaItems
            .AsNoTracking()
            .Include(m => m.Library).Include(m => m.Series).Include(m => m.Versions)
            .AsQueryable();

        if (libraryId.HasValue) query = query.Where(m => m.LibraryId == libraryId.Value);
        if (type.HasValue) query = query.Where(m => m.Library.Type == type.Value);
        if (upscaledOnly == true)
            query = query.Where(m => m.Versions.Any(v => !v.IsOriginal));

        var allItems = await query.ToListAsync();
        IEnumerable<MediaItem> filtered = allItems;

        if (!string.IsNullOrWhiteSpace(search))
        {
            filtered = allItems
                .Select(m =>
                {
                    var origFile = m.Versions.FirstOrDefault(v => v.IsOriginal)?.FilePath;
                    var score = MediaSearchMatcher.Score(
                        search,
                        m.Title,
                        m.Series?.Title,
                        m.EpisodeNumber.HasValue ? $"e{m.EpisodeNumber.Value} {m.EpisodeNumber.Value}" : null,
                        m.SeasonNumber.HasValue && m.EpisodeNumber.HasValue ? $"s{m.SeasonNumber.Value}e{m.EpisodeNumber.Value}" : null,
                        m.GetRelativeFolderPath(),
                        origFile is not null ? Path.GetFileNameWithoutExtension(origFile) : null,
                        m.Year?.ToString(),
                        m.GenresJson);
                    return (Item: m, Score: score);
                })
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Item.GetRelativeFolderPath(), NaturalStringComparer.Instance)
                .ThenBy(x => x.Item.Title, NaturalStringComparer.Instance)
                .Select(x => x.Item);
        }
        else
        {
            filtered = sort?.ToLowerInvariant() switch
            {
                "added" => allItems
                    .OrderByDescending(m => m.AddedAt)
                    .ThenBy(m => m.GetRelativeFolderPath(), NaturalStringComparer.Instance)
                    .ThenBy(m => m.Title, NaturalStringComparer.Instance),
                "year" => allItems
                    .OrderByDescending(m => m.Year ?? 0)
                    .ThenBy(m => m.Title, NaturalStringComparer.Instance),
                "rating" => allItems
                    .OrderByDescending(m => m.Rating ?? 0)
                    .ThenBy(m => m.Title, NaturalStringComparer.Instance),
                _ => allItems
                    .OrderBy(m => m.GetRelativeFolderPath(), NaturalStringComparer.Instance)
                    .ThenBy(m => m.SeasonNumber ?? 0)
                    .ThenBy(m => m.EpisodeNumber ?? 0)
                    .ThenBy(m => m.Title, NaturalStringComparer.Instance)
            };
        }

        var items = filtered.Take(500).ToList();
        List<Guid> ids = [.. items.Select(i => i.Id)];
        var progressMap = await db.WatchProgresses
            .Where(w => w.UserId == userId && ids.Contains(w.MediaItemId))
            .ToDictionaryAsync(w => w.MediaItemId);

        return Ok(items.Select(m => m.ToSummary(progressMap.GetValueOrDefault(m.Id))).ToList());
    }

    [HttpGet("series")]
    public async Task<ActionResult<List<SeriesSummaryDto>>> GetSeries([FromQuery] Guid? libraryId = null, [FromQuery] string? search = null)
    {
        var query = db.Series.AsNoTracking().Include(s => s.Episodes).ThenInclude(e => e.Versions).AsQueryable();
        if (libraryId.HasValue) query = query.Where(s => s.LibraryId == libraryId.Value);

        var list = await query.ToListAsync();
        IEnumerable<Series> result = list;

        if (!string.IsNullOrWhiteSpace(search))
        {
            result = list
                .Select(s => (Series: s, Score: MediaSearchMatcher.Score(search, s.Title, s.Year?.ToString(), s.GenresJson)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Series.Title, NaturalStringComparer.Instance)
                .Select(x => x.Series);
        }
        else
        {
            result = list.OrderBy(s => s.Title, NaturalStringComparer.Instance);
        }

        return Ok(result.Select(s => s.ToSummary()).ToList());
    }

    [HttpGet("series/{id:guid}")]
    public async Task<ActionResult<SeriesDetailDto>> GetSeriesDetail(Guid id)
    {
        var userId = GetUserId();
        var series = await db.Series
            .Include(s => s.Episodes).ThenInclude(e => e.Versions)
            .Include(s => s.Episodes).ThenInclude(e => e.Library)
            .FirstOrDefaultAsync(s => s.Id == id);

        if (series is null) return NotFound();

        List<Guid> epIds = [.. series.Episodes.Select(e => e.Id)];
        var progressMap = await db.WatchProgresses
            .Where(w => w.UserId == userId && epIds.Contains(w.MediaItemId))
            .ToDictionaryAsync(w => w.MediaItemId);

        List<SeasonGroupDto> seasons =
        [
            .. series.Episodes
                .GroupBy(e => e.SeasonNumber ?? 1)
                .OrderBy(g => g.Key)
                .Select(g => new SeasonGroupDto(
                    g.Key,
                    [.. g.OrderBy(e => e.EpisodeNumber).Select(e => e.ToSummary(progressMap.GetValueOrDefault(e.Id)))]))
        ];

        List<string> genres;
        try { genres = JsonSerializer.Deserialize<List<string>>(series.GenresJson) ?? []; }
        catch { genres = []; }

        return Ok(new SeriesDetailDto(
            series.Id, series.LibraryId, series.Title, series.Overview, series.Year, series.Rating,
            series.PosterPath is not null ? $"/api/v1/media/images/series/{series.Id}/poster" : null,
            series.BackdropPath is not null ? $"/api/v1/media/images/series/{series.Id}/backdrop" : null,
            genres, seasons));
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("series")]
    public async Task<ActionResult<SeriesSummaryDto>> CreateSeries([FromBody] CreateSeriesRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Title))
            return BadRequest(new { error = "Group name is required." });

        var title = req.Title.Trim();
        Library? library;
        if (req.LibraryId.HasValue)
        {
            library = await db.Libraries.FindAsync(req.LibraryId.Value);
            if (library is null)
                return BadRequest(new { error = "Selected library was not found." });
        }
        else
        {
            library = await db.Libraries.FirstOrDefaultAsync(l => l.Type == LibraryType.TvShows)
                ?? await db.Libraries.FirstOrDefaultAsync();
            if (library is null)
                return BadRequest(new { error = "Add a TV Shows library folder first before creating a group." });
        }

        var normalized = title.ToLowerInvariant();
        var exists = await db.Series.AnyAsync(s => s.LibraryId == library.Id && s.Title.ToLower() == normalized);
        if (exists)
            return Conflict(new { error = $"A group named \"{title}\" already exists." });

        var series = new Series
        {
            LibraryId = library.Id,
            Title = title,
            Overview = string.IsNullOrWhiteSpace(req.Overview) ? null : req.Overview.Trim()
        };

        db.Series.Add(series);
        await db.SaveChangesAsync();
        return Ok(series.ToSummary());
    }

    [Authorize(Roles = "Admin")]
    [HttpPatch("series/{id:guid}")]
    public async Task<ActionResult<SeriesSummaryDto>> UpdateSeries(Guid id, [FromBody] UpdateSeriesRequest req)
    {
        var series = await db.Series.Include(s => s.Episodes).ThenInclude(e => e.Versions).FirstOrDefaultAsync(s => s.Id == id);
        if (series is null) return NotFound();
        if (string.IsNullOrWhiteSpace(req.Title))
            return BadRequest(new { error = "Title is required." });

        series.Title = req.Title.Trim();
        if (req.Overview is not null) series.Overview = req.Overview.Trim();
        await db.SaveChangesAsync();
        return Ok(series.ToSummary());
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("series/{id:guid}/merge")]
    public async Task<ActionResult<SeriesSummaryDto>> MergeSeries(Guid id, [FromBody] MergeSeriesRequest req)
    {
        if (id == req.TargetSeriesId)
            return BadRequest(new { error = "Cannot merge a group into itself." });

        var source = await db.Series.Include(s => s.Episodes).FirstOrDefaultAsync(s => s.Id == id);
        var target = await db.Series.Include(s => s.Episodes).ThenInclude(e => e.Versions).FirstOrDefaultAsync(s => s.Id == req.TargetSeriesId);
        if (source is null || target is null) return NotFound();

        foreach (var ep in source.Episodes)
            ep.SeriesId = target.Id;

        if (string.IsNullOrEmpty(target.PosterPath) && !string.IsNullOrEmpty(source.PosterPath))
            target.PosterPath = source.PosterPath;

        db.Series.Remove(source);
        await db.SaveChangesAsync();

        var refreshed = await db.Series.Include(s => s.Episodes).ThenInclude(e => e.Versions).FirstAsync(s => s.Id == target.Id);
        return Ok(refreshed.ToSummary());
    }

    [Authorize(Roles = "Admin")]
    [HttpDelete("series/{id:guid}")]
    public async Task<IActionResult> DeleteSeries(Guid id)
    {
        var series = await db.Series.Include(s => s.Episodes).FirstOrDefaultAsync(s => s.Id == id);
        if (series is null) return NotFound();

        // Unlink any episodes (never deletes actual video files on disk)
        foreach (var ep in series.Episodes)
            ep.SeriesId = null;

        db.Series.Remove(series);
        await db.SaveChangesAsync();
        return NoContent();
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("series/cleanup-empty")]
    public async Task<ActionResult<object>> CleanupEmptySeries()
    {
        var empty = await db.Series.Where(s => !s.Episodes.Any()).ToListAsync();
        db.Series.RemoveRange(empty);
        await db.SaveChangesAsync();
        return Ok(new { removed = empty.Count });
    }

    [Authorize(Roles = "Admin")]
    [HttpPatch("items/{id:guid}")]
    public async Task<IActionResult> UpdateItem(Guid id, [FromBody] UpdateMediaItemRequest req)
    {
        var item = await db.MediaItems.FindAsync(id);
        if (item is null) return NotFound();

        if (!string.IsNullOrWhiteSpace(req.Title)) item.Title = req.Title.Trim();
        if (req.SeasonNumber.HasValue) item.SeasonNumber = req.SeasonNumber.Value;
        if (req.EpisodeNumber.HasValue) item.EpisodeNumber = req.EpisodeNumber.Value;

        if (!string.IsNullOrWhiteSpace(req.NewSeriesTitle))
        {
            var title = req.NewSeriesTitle.Trim();
            var existing = await db.Series.FirstOrDefaultAsync(s => s.LibraryId == item.LibraryId && s.Title.ToLower() == title.ToLower());
            if (existing is null)
            {
                existing = new Series
                {
                    LibraryId = item.LibraryId,
                    Title = title,
                    PosterPath = item.PosterPath,
                    BackdropPath = item.BackdropPath ?? item.PosterPath
                };
                db.Series.Add(existing);
            }
            item.Series = existing;
        }
        else if (req.SeriesId.HasValue)
        {
            item.SeriesId = req.SeriesId == Guid.Empty ? null : req.SeriesId;
        }

        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpGet("items/{id:guid}")]
    public async Task<ActionResult<MediaItemDetailDto>> GetItemDetail(Guid id)
    {
        var userId = GetUserId();
        var item = await db.MediaItems
            .Include(m => m.Library).Include(m => m.Series).Include(m => m.Versions)
            .FirstOrDefaultAsync(m => m.Id == id);

        if (item is null) return NotFound();

        var progress = await db.WatchProgresses.FirstOrDefaultAsync(w => w.UserId == userId && w.MediaItemId == id);

        Guid? nextEpisodeId = null;
        if (item.SeriesId.HasValue)
        {
            nextEpisodeId = await db.MediaItems
                .Where(m => m.SeriesId == item.SeriesId &&
                            (m.SeasonNumber > item.SeasonNumber ||
                             (m.SeasonNumber == item.SeasonNumber && m.EpisodeNumber > item.EpisodeNumber)))
                .OrderBy(m => m.SeasonNumber).ThenBy(m => m.EpisodeNumber)
                .Select(m => (Guid?)m.Id)
                .FirstOrDefaultAsync();
        }

        return Ok(item.ToDetail(progress, nextEpisodeId, storageRegistry.GetNodeName));
    }

    [HttpPost("items/{id:guid}/progress")]
    public async Task<ActionResult<WatchProgressDto>> UpdateProgress(Guid id, [FromBody] UpdateProgressRequest req)
    {
        var userId = GetUserId();
        var item = await db.MediaItems.FindAsync(id);
        if (item is null) return NotFound();

        var existing = await db.WatchProgresses.FirstOrDefaultAsync(w => w.UserId == userId && w.MediaItemId == id);
        var duration = req.DurationSeconds > 0 ? req.DurationSeconds : item.DurationSeconds;
        var isCompleted = req.IsCompleted ?? (duration > 0 && req.PositionSeconds / duration >= 0.92);

        if (existing is null)
        {
            existing = new WatchProgress
            {
                UserId = userId,
                MediaItemId = id,
                PositionSeconds = req.PositionSeconds,
                DurationSeconds = duration,
                IsCompleted = isCompleted,
                PreferredVersionId = req.PreferredVersionId,
                LastWatchedAt = DateTime.UtcNow
            };
            db.WatchProgresses.Add(existing);
        }
        else
        {
            existing.PositionSeconds = req.PositionSeconds;
            existing.DurationSeconds = duration;
            existing.IsCompleted = isCompleted;
            if (req.PreferredVersionId.HasValue) existing.PreferredVersionId = req.PreferredVersionId;
            existing.LastWatchedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
        return Ok(existing.ToDto());
    }

    [HttpDelete("items/{id:guid}/progress")]
    public async Task<IActionResult> ClearProgress(Guid id)
    {
        var userId = GetUserId();
        var existing = await db.WatchProgresses.FirstOrDefaultAsync(w => w.UserId == userId && w.MediaItemId == id);
        if (existing is not null)
        {
            db.WatchProgresses.Remove(existing);
            await db.SaveChangesAsync();
        }
        return NoContent();
    }

    [Authorize(Roles = "Admin")]
    [HttpDelete("versions/{versionId:guid}")]
    public async Task<IActionResult> DeleteUpscaledVersion(Guid versionId)
    {
        var version = await db.MediaVersions.FindAsync(versionId);
        if (version is null) return NotFound();
        if (version.IsOriginal)
            return BadRequest(new { error = "Cannot delete the original media version." });

        try
        {
            await storageAccess.DeleteFileAsync(version.StorageNodeId, version.FilePath);
        }
        catch { }

        db.MediaVersions.Remove(version);
        await db.SaveChangesAsync();
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("images/{kind}/{id:guid}/{slot}")]
    public async Task<IActionResult> GetImage(string kind, Guid id, string slot)
    {
        string? path = kind.ToLowerInvariant() switch
        {
            "item" => await db.MediaItems.AsNoTracking()
                .Where(m => m.Id == id)
                .Select(m => slot == "backdrop" ? m.BackdropPath ?? m.PosterPath : m.PosterPath)
                .FirstOrDefaultAsync(),
            "series" => await db.Series.AsNoTracking()
                .Where(s => s.Id == id)
                .Select(s => slot == "backdrop" ? s.BackdropPath ?? s.PosterPath : s.PosterPath)
                .FirstOrDefaultAsync(),
            _ => null
        };

        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
            return NotFound();

        Response.Headers.CacheControl = "public,max-age=86400";
        return PhysicalFile(path, "image/jpeg");
    }

    /// <summary>
    /// Returns a random unwatched movie or episode for the "Surprise Me" button.
    /// </summary>
    [HttpGet("surprise")]
    public async Task<ActionResult<MediaItemSummaryDto>> SurpriseMe()
    {
        var userId = GetUserId();
        var completedIds = await db.WatchProgresses
            .AsNoTracking()
            .Where(w => w.UserId == userId && w.IsCompleted)
            .Select(w => w.MediaItemId)
            .ToHashSetAsync();

        var candidates = await db.MediaItems
            .AsNoTracking()
            .Include(m => m.Library).Include(m => m.Series).Include(m => m.Versions)
            .ToListAsync();

        if (candidates.Count == 0) return NotFound();
        var unwatched = candidates.Where(c => !completedIds.Contains(c.Id)).ToList();
        var pool = unwatched.Count > 0 ? unwatched : candidates;
        var chosen = pool[Random.Shared.Next(pool.Count)];
        return Ok(chosen.ToSummary(null));
    }

    /// <summary>
    /// Extracts a live JPEG frame preview at the given timestamp for the Poster Frame-Picker modal.
    /// </summary>
    [HttpGet("items/{id:guid}/frame-preview")]
    public async Task<IActionResult> GetFramePreview(Guid id, [FromQuery] double ts = 10, CancellationToken ct = default)
    {
        var item = await db.MediaItems.Include(m => m.Versions).FirstOrDefaultAsync(m => m.Id == id, ct);
        var ver = item?.Versions.FirstOrDefault(v => v.IsOriginal) ?? item?.Versions.FirstOrDefault();
        if (item is null || ver is null || !await storageAccess.ExistsAsync(ver.StorageNodeId, ver.FilePath, ct)) return NotFound();

        var bytes = await storageAccess.ExtractFrameBytesAsync(ver.StorageNodeId, ver.FilePath, ts, width: 480, ct);
        if (bytes is null) return StatusCode(500);
        return File(bytes, "image/jpeg");
    }

    private async Task TryDeleteUnreferencedImageAsync(string? oldPath)
    {
        if (string.IsNullOrWhiteSpace(oldPath)) return;
        try
        {
            var fullImagesDir = Path.GetFullPath(settings.ImagesDir);
            var fullOld = Path.GetFullPath(oldPath);
            if (!fullOld.StartsWith(fullImagesDir, StringComparison.OrdinalIgnoreCase)) return;

            var stillUsed = await db.MediaItems.AnyAsync(m => m.PosterPath == oldPath || m.BackdropPath == oldPath) ||
                            await db.Series.AnyAsync(s => s.PosterPath == oldPath || s.BackdropPath == oldPath);
            if (!stillUsed && System.IO.File.Exists(fullOld))
                System.IO.File.Delete(fullOld);
        }
        catch { }
    }

    /// <summary>
    /// Sets a video's poster & backdrop from a chosen frame timestamp (and optionally updates its Series cover too).
    /// </summary>
    [Authorize(Roles = "Admin")]
    [HttpPost("items/{id:guid}/poster/from-frame")]
    public async Task<IActionResult> SetPosterFromFrame(Guid id, [FromBody] PosterFromFrameRequest req, CancellationToken ct)
    {
        var item = await db.MediaItems.Include(m => m.Versions).Include(m => m.Series).FirstOrDefaultAsync(m => m.Id == id, ct);
        var ver = item?.Versions.FirstOrDefault(v => v.IsOriginal) ?? item?.Versions.FirstOrDefault();
        if (item is null || ver is null || !await storageAccess.ExistsAsync(ver.StorageNodeId, ver.FilePath, ct)) return NotFound();

        var dest = Path.Combine(settings.ImagesDir, $"{item.Id}_custom_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.jpg");
        var bytes = await storageAccess.ExtractFrameBytesAsync(ver.StorageNodeId, ver.FilePath, req.TimestampSeconds, width: 1280, ct);
        if (bytes is null) return StatusCode(500, new { error = "Could not extract frame." });
        Directory.CreateDirectory(settings.ImagesDir);
        await System.IO.File.WriteAllBytesAsync(dest, bytes, ct);

        var prevItemPoster = item.PosterPath;
        var prevSeriesPoster = req.ApplyToSeries ? item.Series?.PosterPath : null;
        item.PosterPath = dest;
        item.BackdropPath = dest;
        if (req.ApplyToSeries && item.Series is not null)
        {
            item.Series.PosterPath = dest;
            item.Series.BackdropPath = dest;
        }
        await db.SaveChangesAsync(ct);
        await TryDeleteUnreferencedImageAsync(prevItemPoster);
        if (prevSeriesPoster != prevItemPoster)
            await TryDeleteUnreferencedImageAsync(prevSeriesPoster);
        return Ok(new { posterUrl = $"/api/v1/media/images/item/{item.Id}/poster?v={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}" });
    }

    /// <summary>
    /// Uploads custom cover artwork for a TV Show / Series.
    /// </summary>
    [Authorize(Roles = "Admin")]
    [HttpPost("series/{id:guid}/poster/upload")]
    public async Task<IActionResult> UploadSeriesPoster(Guid id, IFormFile file, CancellationToken ct)
    {
        var series = await db.Series.FindAsync([id], ct);
        if (series is null) return NotFound();
        if (file is null || file.Length == 0 || file.Length > 15_000_000)
            return BadRequest(new { error = "Upload a valid image under 15 MB." });

        var dest = Path.Combine(settings.ImagesDir, $"series_{series.Id}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.jpg");
        Directory.CreateDirectory(settings.ImagesDir);
        await using (var fs = System.IO.File.Create(dest))
            await file.CopyToAsync(fs, ct);

        var prevPoster = series.PosterPath;
        series.PosterPath = dest;
        series.BackdropPath = dest;
        await db.SaveChangesAsync(ct);
        await TryDeleteUnreferencedImageAsync(prevPoster);
        return Ok(new { posterUrl = $"/api/v1/media/images/series/{series.Id}/poster?v={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}" });
    }

    /// <summary>
    /// Multi-select bulk operations: move to group, mark watched/unwatched, or add to collection.
    /// </summary>
    [Authorize(Roles = "Admin")]
    [HttpPost("bulk")]
    public async Task<ActionResult<object>> BulkAction([FromBody] BulkActionRequest req)
    {
        if (req.MediaItemIds is null || req.MediaItemIds.Count == 0)
            return BadRequest(new { error = "No items selected." });

        var userId = GetUserId();
        var items = await db.MediaItems.Where(m => req.MediaItemIds.Contains(m.Id)).ToListAsync();

        switch (req.Action.ToLowerInvariant())
        {
            case "move":
                Series? targetSeries = null;
                if (!string.IsNullOrWhiteSpace(req.NewSeriesTitle) && items.Count > 0)
                {
                    var title = req.NewSeriesTitle.Trim();
                    var libId = items[0].LibraryId;
                    targetSeries = await db.Series.FirstOrDefaultAsync(s => s.LibraryId == libId && s.Title.ToLower() == title.ToLower());
                    if (targetSeries is null)
                    {
                        targetSeries = new Series { LibraryId = libId, Title = title, PosterPath = items[0].PosterPath, BackdropPath = items[0].BackdropPath };
                        db.Series.Add(targetSeries);
                    }
                }
                foreach (var item in items)
                {
                    if (targetSeries is not null) item.Series = targetSeries;
                    else if (req.TargetSeriesId.HasValue) item.SeriesId = req.TargetSeriesId == Guid.Empty ? null : req.TargetSeriesId;
                }
                break;

            case "mark-watched":
            case "mark-unwatched":
                var completed = req.Action.Equals("mark-watched", StringComparison.OrdinalIgnoreCase);
                foreach (var item in items)
                {
                    var prog = await db.WatchProgresses.FirstOrDefaultAsync(w => w.UserId == userId && w.MediaItemId == item.Id);
                    if (!completed)
                    {
                        if (prog is not null) db.WatchProgresses.Remove(prog);
                    }
                    else if (prog is null)
                    {
                        db.WatchProgresses.Add(new WatchProgress
                        {
                            UserId = userId,
                            MediaItemId = item.Id,
                            PositionSeconds = item.DurationSeconds,
                            DurationSeconds = item.DurationSeconds,
                            IsCompleted = true,
                            LastWatchedAt = DateTime.UtcNow
                        });
                    }
                    else
                    {
                        prog.IsCompleted = true;
                        prog.PositionSeconds = item.DurationSeconds;
                        prog.LastWatchedAt = DateTime.UtcNow;
                    }
                }
                break;

            case "add-to-collection":
                if (!req.CollectionId.HasValue) return BadRequest(new { error = "CollectionId required." });
                var col = await db.Collections.Include(c => c.Items).FirstOrDefaultAsync(c => c.Id == req.CollectionId.Value && c.UserId == userId);
                if (col is null) return NotFound();
                foreach (var item in items)
                {
                    if (!col.Items.Any(ci => ci.MediaItemId == item.Id))
                    {
                        db.CollectionItems.Add(new CollectionItem { CollectionId = col.Id, MediaItemId = item.Id, SortOrder = col.Items.Count });
                    }
                }
                break;

            default:
                return BadRequest(new { error = $"Unknown bulk action '{req.Action}'." });
        }

        await db.SaveChangesAsync();
        return Ok(new { affected = items.Count });
    }
}
