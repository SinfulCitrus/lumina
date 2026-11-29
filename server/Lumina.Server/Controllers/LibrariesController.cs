using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/libraries")]
public class LibrariesController(LuminaDbContext db, LibraryScannerService scanner) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<LibraryDto>>> GetAll()
    {
        var libs = await db.Libraries
            .Select(l => new LibraryDto(
                l.Id, l.Name, l.Path, l.Type,
                l.AutoUpscaleEnabled, l.DefaultUpscalePreset, l.AutoUpscaleMaxSourceHeight,
                l.LastScannedAt, l.MediaItems.Count))
            .ToListAsync();

        return Ok(libs);
    }

    [Authorize(Roles = "Admin")]
    [HttpPost]
    public async Task<ActionResult<LibraryDto>> Create([FromBody] CreateLibraryRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Path))
            return BadRequest(new { error = "Name and Path are required." });

        if (!Directory.Exists(req.Path))
            return BadRequest(new { error = $"Directory does not exist: {req.Path}" });

        var lib = new Library
        {
            Name = req.Name.Trim(),
            Path = req.Path.Trim(),
            Type = req.Type,
            AutoUpscaleEnabled = req.AutoUpscaleEnabled,
            DefaultUpscalePreset = req.DefaultUpscalePreset,
            AutoUpscaleMaxSourceHeight = req.AutoUpscaleMaxSourceHeight
        };

        db.Libraries.Add(lib);
        await db.SaveChangesAsync();
        await scanner.StartScanInBackground(lib.Id);

        return Ok(new LibraryDto(
            lib.Id, lib.Name, lib.Path, lib.Type,
            lib.AutoUpscaleEnabled, lib.DefaultUpscalePreset, lib.AutoUpscaleMaxSourceHeight,
            lib.LastScannedAt, 0));
    }

    [Authorize(Roles = "Admin")]
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<LibraryDto>> Update(Guid id, [FromBody] UpdateLibraryRequest req)
    {
        var lib = await db.Libraries.Include(l => l.MediaItems).FirstOrDefaultAsync(l => l.Id == id);
        if (lib is null) return NotFound();

        if (!string.IsNullOrWhiteSpace(req.Name)) lib.Name = req.Name.Trim();
        if (!string.IsNullOrWhiteSpace(req.Path))
        {
            if (!Directory.Exists(req.Path))
                return BadRequest(new { error = $"Directory does not exist: {req.Path}" });
            lib.Path = req.Path.Trim();
        }
        if (req.AutoUpscaleEnabled.HasValue) lib.AutoUpscaleEnabled = req.AutoUpscaleEnabled.Value;
        if (req.DefaultUpscalePreset is not null) lib.DefaultUpscalePreset = req.DefaultUpscalePreset;
        if (req.AutoUpscaleMaxSourceHeight.HasValue) lib.AutoUpscaleMaxSourceHeight = req.AutoUpscaleMaxSourceHeight.Value;

        await db.SaveChangesAsync();
        return Ok(new LibraryDto(
            lib.Id, lib.Name, lib.Path, lib.Type,
            lib.AutoUpscaleEnabled, lib.DefaultUpscalePreset, lib.AutoUpscaleMaxSourceHeight,
            lib.LastScannedAt, lib.MediaItems.Count));
    }

    [Authorize(Roles = "Admin")]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var lib = await db.Libraries.FindAsync(id);
        if (lib is null) return NotFound();
        db.Libraries.Remove(lib);
        await db.SaveChangesAsync();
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
            updated.LastScannedAt, updated.MediaItems.Count));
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
    public ActionResult<BrowseFsResponse> BrowseFileSystem([FromQuery] string? path = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            List<DirectoryEntryDto> drives =
            [
                .. DriveInfo.GetDrives()
                    .Where(d => d.IsReady)
                    .Select(d => new DirectoryEntryDto($"{d.Name} ({d.VolumeLabel})", d.RootDirectory.FullName))
            ];
            return Ok(new BrowseFsResponse(null, null, drives));
        }

        if (!Directory.Exists(path))
            return BadRequest(new { error = "Path does not exist." });

        List<DirectoryEntryDto> dirs = [];
        try
        {
            foreach (var d in Directory.GetDirectories(path).Order())
            {
                var name = Path.GetFileName(d);
                if (string.IsNullOrEmpty(name) || name.StartsWith('$') || name.StartsWith('.')) continue;
                dirs.Add(new DirectoryEntryDto(name, d));
            }
        }
        catch { }

        return Ok(new BrowseFsResponse(path, Directory.GetParent(path)?.FullName, dirs));
    }
}
