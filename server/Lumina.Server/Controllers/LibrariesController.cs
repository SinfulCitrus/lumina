using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services;
using Lumina.Server.Services.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/libraries")]
public class LibrariesController(
    LuminaDbContext db,
    LibraryScannerService scanner,
    LibraryWatcherService libraryWatcher,
    StorageNodeRegistry storageRegistry,
    StorageAccessService storageAccess) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<LibraryDto>>> GetAll()
    {
        var nodeNames = storageRegistry.GetAllNodeNamesSnapshot();
        var raw = await db.Libraries
            .Select(l => new
            {
                l.Id, l.Name, l.Path, l.Type,
                l.AutoUpscaleEnabled, l.DefaultUpscalePreset, l.AutoUpscaleMaxSourceHeight,
                l.LastScannedAt, Count = l.MediaItems.Count, l.StorageNodeId
            })
            .ToListAsync();

        var libs = raw.Select(l => new LibraryDto(
            l.Id, l.Name, l.Path, l.Type,
            l.AutoUpscaleEnabled, l.DefaultUpscalePreset, l.AutoUpscaleMaxSourceHeight,
            l.LastScannedAt, l.Count, l.StorageNodeId,
            l.StorageNodeId.HasValue ? nodeNames.GetValueOrDefault(l.StorageNodeId.Value) : null)).ToList();

        return Ok(libs);
    }

    [Authorize(Roles = "Admin")]
    [HttpPost]
    public async Task<ActionResult<LibraryDto>> Create([FromBody] CreateLibraryRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Path))
            return BadRequest(new { error = "Name and Path are required." });

        string? nodeName = null;
        if (req.StorageNodeId.HasValue)
        {
            var node = await storageRegistry.ResolveNodeAsync(req.StorageNodeId.Value, ct);
            if (node is null)
                return BadRequest(new { error = "Selected Storage Node was not found." });
            nodeName = node.Name;
            try
            {
                await storageAccess.BrowseDirectoryAsync(req.StorageNodeId.Value, req.Path.Trim(), ct);
            }
            catch (Exception ex)
            {
                return BadRequest(new { error = $"Directory inaccessible on Storage Node '{node.Name}': {ex.Message}" });
            }
        }
        else if (!Directory.Exists(req.Path))
        {
            return BadRequest(new { error = $"Directory does not exist: {req.Path}" });
        }

        var lib = new Library
        {
            Name = req.Name.Trim(),
            Path = req.Path.Trim(),
            StorageNodeId = req.StorageNodeId,
            Type = req.Type,
            AutoUpscaleEnabled = req.AutoUpscaleEnabled,
            DefaultUpscalePreset = req.DefaultUpscalePreset,
            AutoUpscaleMaxSourceHeight = req.AutoUpscaleMaxSourceHeight
        };

        db.Libraries.Add(lib);
        await db.SaveChangesAsync(ct);
        libraryWatcher.NotifyLibrariesChanged();
        await scanner.StartScanInBackground(lib.Id);

        return Ok(new LibraryDto(
            lib.Id, lib.Name, lib.Path, lib.Type,
            lib.AutoUpscaleEnabled, lib.DefaultUpscalePreset, lib.AutoUpscaleMaxSourceHeight,
            lib.LastScannedAt, 0, lib.StorageNodeId, nodeName));
    }

    [Authorize(Roles = "Admin")]
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<LibraryDto>> Update(Guid id, [FromBody] UpdateLibraryRequest req, CancellationToken ct)
    {
        var lib = await db.Libraries.Include(l => l.MediaItems).FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lib is null) return NotFound();

        if (!string.IsNullOrWhiteSpace(req.Name)) lib.Name = req.Name.Trim();
        if (req.StorageNodeId.HasValue) lib.StorageNodeId = req.StorageNodeId.Value == Guid.Empty ? null : req.StorageNodeId.Value;

        if (!string.IsNullOrWhiteSpace(req.Path))
        {
            if (lib.StorageNodeId.HasValue)
            {
                try
                {
                    await storageAccess.BrowseDirectoryAsync(lib.StorageNodeId.Value, req.Path.Trim(), ct);
                }
                catch (Exception ex)
                {
                    return BadRequest(new { error = $"Remote directory check failed: {ex.Message}" });
                }
            }
            else if (!Directory.Exists(req.Path))
            {
                return BadRequest(new { error = $"Directory does not exist: {req.Path}" });
            }
            lib.Path = req.Path.Trim();
        }
        if (req.AutoUpscaleEnabled.HasValue) lib.AutoUpscaleEnabled = req.AutoUpscaleEnabled.Value;
        if (req.DefaultUpscalePreset is not null) lib.DefaultUpscalePreset = req.DefaultUpscalePreset;
        if (req.AutoUpscaleMaxSourceHeight.HasValue) lib.AutoUpscaleMaxSourceHeight = req.AutoUpscaleMaxSourceHeight.Value;

        await db.SaveChangesAsync(ct);
        libraryWatcher.NotifyLibrariesChanged();
        return Ok(new LibraryDto(
            lib.Id, lib.Name, lib.Path, lib.Type,
            lib.AutoUpscaleEnabled, lib.DefaultUpscalePreset, lib.AutoUpscaleMaxSourceHeight,
            lib.LastScannedAt, lib.MediaItems.Count, lib.StorageNodeId,
            storageRegistry.GetNodeName(lib.StorageNodeId)));
    }

    [Authorize(Roles = "Admin")]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var lib = await db.Libraries.FindAsync(id);
        if (lib is null) return NotFound();
        db.Libraries.Remove(lib);
        await db.SaveChangesAsync();
        libraryWatcher.NotifyLibrariesChanged();
        return NoContent();
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("{id:guid}/switch-type")]
    public async Task<ActionResult<LibraryDto>> SwitchType(Guid id, [FromBody] SwitchLibraryTypeRequest req)
    {
        var lib = await db.Libraries.Include(l => l.MediaItems).FirstOrDefaultAsync(l => l.Id == id);
        if (lib is null) return NotFound();

        await scanner.ReclassifyLibraryAsync(id, req.Type);
        await scanner.StartScanInBackground(id);

        var updated = await db.Libraries.Include(l => l.MediaItems).FirstAsync(l => l.Id == id);
        return Ok(new LibraryDto(
            updated.Id, updated.Name, updated.Path, updated.Type,
            updated.AutoUpscaleEnabled, updated.DefaultUpscalePreset, updated.AutoUpscaleMaxSourceHeight,
            updated.LastScannedAt, updated.MediaItems.Count, updated.StorageNodeId,
            storageRegistry.GetNodeName(updated.StorageNodeId)));
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("{id:guid}/ai-reclassify")]
    public async Task<IActionResult> AiReclassify(Guid id, CancellationToken ct)
    {
        var lib = await db.Libraries.FindAsync([id], ct);
        if (lib is null) return NotFound();

        var count = await scanner.AiReclassifyLibraryAsync(id, ct);
        return Ok(new { status = "completed", reclassifiedCount = count });
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("{id:guid}/scan")]
    public async Task<IActionResult> Scan(Guid id, [FromQuery] bool sync = false)
    {
        var lib = await db.Libraries.FindAsync(id);
        if (lib is null) return NotFound();

        if (sync)
        {
            var added = await scanner.ScanLibraryAsync(id);
            return Ok(new { status = "completed", addedCount = added });
        }

        await scanner.StartScanInBackground(id);
        return Accepted(new { status = "scanning" });
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("browse-fs")]
    public async Task<ActionResult<BrowseFsResponse>> BrowseFileSystem(
        [FromQuery] string? path = null,
        [FromQuery] Guid? storageNodeId = null,
        CancellationToken ct = default)
    {
        try
        {
            return Ok(await storageAccess.BrowseDirectoryAsync(storageNodeId, path, ct));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("mkdir")]
    public async Task<ActionResult<DirectoryEntryDto>> CreateDirectory(
        [FromBody] CreateDirectoryRequest req,
        CancellationToken ct = default)
    {
        try
        {
            return Ok(await storageAccess.CreateDirectoryAsync(req.StorageNodeId, req.ParentPath, req.Name, ct));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }
}
