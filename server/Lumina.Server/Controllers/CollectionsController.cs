using System.Security.Claims;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Extensions;
using Lumina.Server.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/collections")]
public class CollectionsController(LuminaDbContext db) : ControllerBase
{
    private Guid GetUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("favorites")]
    public async Task<ActionResult<FavoritesResponse>> GetFavorites()
    {
        var userId = GetUserId();
        var favs = await db.UserFavorites.Where(f => f.UserId == userId).ToListAsync();
        return Ok(new FavoritesResponse(
            MediaItemIds: [.. favs.Where(f => f.MediaItemId.HasValue).Select(f => f.MediaItemId!.Value)],
            SeriesIds: [.. favs.Where(f => f.SeriesId.HasValue).Select(f => f.SeriesId!.Value)]));
    }

    [HttpPost("favorites/toggle")]
    public async Task<ActionResult<object>> ToggleFavorite([FromBody] ToggleFavoriteRequest req)
    {
        if (!req.MediaItemId.HasValue && !req.SeriesId.HasValue)
            return BadRequest(new { error = "Provide MediaItemId or SeriesId." });

        var userId = GetUserId();
        var existing = await db.UserFavorites.FirstOrDefaultAsync(f =>
            f.UserId == userId &&
            f.MediaItemId == req.MediaItemId &&
            f.SeriesId == req.SeriesId);

        if (existing is not null)
        {
            db.UserFavorites.Remove(existing);
            await db.SaveChangesAsync();
            return Ok(new { isFavorite = false });
        }

        db.UserFavorites.Add(new UserFavorite
        {
            UserId = userId,
            MediaItemId = req.MediaItemId,
            SeriesId = req.SeriesId
        });
        await db.SaveChangesAsync();
        return Ok(new { isFavorite = true });
    }

    [HttpGet]
    public async Task<ActionResult<List<CollectionSummaryDto>>> List([FromQuery] bool? pinnedOnly = null)
    {
        var userId = GetUserId();
        var query = db.Collections.Include(c => c.Items).Where(c => c.UserId == userId);
        if (pinnedOnly == true) query = query.Where(c => c.PinnedToHome);

        var cols = await query.OrderByDescending(c => c.PinnedToHome).ThenBy(c => c.Name).ToListAsync();
        var result = new List<CollectionSummaryDto>();

        foreach (var c in cols)
        {
            string? cover = null;
            var first = c.Items.OrderBy(i => i.SortOrder).FirstOrDefault();
            if (first?.MediaItemId is Guid mid) cover = $"/api/v1/media/images/item/{mid}/poster";
            else if (first?.SeriesId is Guid sid) cover = $"/api/v1/media/images/series/{sid}/poster";
            result.Add(new CollectionSummaryDto(c.Id, c.Name, c.Description, c.PinnedToHome, c.Items.Count, cover, c.CreatedAt));
        }
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<CollectionDetailDto>> GetDetail(Guid id)
    {
        var userId = GetUserId();
        var col = await db.Collections.Include(c => c.Items).FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId);
        if (col is null) return NotFound();

        List<Guid> itemIds = [.. col.Items.Where(i => i.MediaItemId.HasValue).Select(i => i.MediaItemId!.Value)];
        List<Guid> seriesIds = [.. col.Items.Where(i => i.SeriesId.HasValue).Select(i => i.SeriesId!.Value)];

        var mediaItems = await db.MediaItems
            .Include(m => m.Library).Include(m => m.Series).Include(m => m.Versions)
            .Where(m => itemIds.Contains(m.Id))
            .ToListAsync();
        var progressMap = await db.WatchProgresses
            .Where(w => w.UserId == userId && itemIds.Contains(w.MediaItemId))
            .ToDictionaryAsync(w => w.MediaItemId);

        var seriesList = await db.Series
            .Include(s => s.Episodes).ThenInclude(e => e.Versions)
            .Where(s => seriesIds.Contains(s.Id))
            .ToListAsync();

        return Ok(new CollectionDetailDto(
            col.Id, col.Name, col.Description, col.PinnedToHome,
            [.. mediaItems.Select(m => m.ToSummary(progressMap.GetValueOrDefault(m.Id)))],
            [.. seriesList.Select(s => s.ToSummary())]));
    }

    [HttpPost]
    public async Task<ActionResult<CollectionSummaryDto>> Create([FromBody] CreateCollectionRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { error = "Collection name is required." });

        var col = new Collection
        {
            UserId = GetUserId(),
            Name = req.Name.Trim(),
            Description = req.Description?.Trim(),
            PinnedToHome = req.PinnedToHome
        };
        db.Collections.Add(col);
        await db.SaveChangesAsync();
        return Ok(new CollectionSummaryDto(col.Id, col.Name, col.Description, col.PinnedToHome, 0, null, col.CreatedAt));
    }

    [HttpPatch("{id:guid}")]
    public async Task<ActionResult<CollectionSummaryDto>> Update(Guid id, [FromBody] UpdateCollectionRequest req)
    {
        var col = await db.Collections.Include(c => c.Items).FirstOrDefaultAsync(c => c.Id == id && c.UserId == GetUserId());
        if (col is null) return NotFound();

        if (!string.IsNullOrWhiteSpace(req.Name)) col.Name = req.Name.Trim();
        if (req.Description is not null) col.Description = req.Description.Trim();
        if (req.PinnedToHome.HasValue) col.PinnedToHome = req.PinnedToHome.Value;
        await db.SaveChangesAsync();
        return Ok(new CollectionSummaryDto(col.Id, col.Name, col.Description, col.PinnedToHome, col.Items.Count, null, col.CreatedAt));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var col = await db.Collections.FirstOrDefaultAsync(c => c.Id == id && c.UserId == GetUserId());
        if (col is null) return NotFound();
        db.Collections.Remove(col);
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("{id:guid}/items")]
    public async Task<IActionResult> AddItem(Guid id, [FromBody] CollectionItemModifyRequest req)
    {
        var col = await db.Collections.Include(c => c.Items).FirstOrDefaultAsync(c => c.Id == id && c.UserId == GetUserId());
        if (col is null) return NotFound();

        var exists = col.Items.Any(i => i.MediaItemId == req.MediaItemId && i.SeriesId == req.SeriesId);
        if (!exists)
        {
            db.CollectionItems.Add(new CollectionItem
            {
                CollectionId = col.Id,
                MediaItemId = req.MediaItemId,
                SeriesId = req.SeriesId,
                SortOrder = col.Items.Count
            });
            await db.SaveChangesAsync();
        }
        return Ok(new { added = !exists });
    }

    [HttpDelete("{id:guid}/items")]
    public async Task<IActionResult> RemoveItem(Guid id, [FromQuery] Guid? mediaItemId = null, [FromQuery] Guid? seriesId = null)
    {
        var col = await db.Collections.Include(c => c.Items).FirstOrDefaultAsync(c => c.Id == id && c.UserId == GetUserId());
        if (col is null) return NotFound();

        var matches = col.Items.Where(i => i.MediaItemId == mediaItemId && i.SeriesId == seriesId).ToList();
        db.CollectionItems.RemoveRange(matches);
        await db.SaveChangesAsync();
        return NoContent();
    }
}
