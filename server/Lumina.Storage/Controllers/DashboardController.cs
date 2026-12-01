using Lumina.Storage.Core;
using Lumina.Storage.Services;
using Microsoft.AspNetCore.Mvc;

namespace Lumina.Storage.Controllers;

[ApiController]
[Route("api/v1/dashboard")]
public class DashboardController(
    StorageConfigService config,
    StorageWatcherService watcher) : ControllerBase
{
    [HttpGet("status")]
    public ActionResult<object> GetStatus()
    {
        var cfg = config.GetConfigSnapshot();
        var tel = config.GetTelemetry(watcher.LatestSeq);
        return Ok(new
        {
            telemetry = tel,
            pairingKey = cfg.PairingKey,
            managedOutputDir = config.GetManagedOutputDir(),
            recentChanges = watcher.GetRecentEvents(20)
        });
    }

    [HttpPut("config")]
    public ActionResult<object> UpdateConfig([FromBody] UpdateStorageNodeConfigRequest req)
    {
        try
        {
            var updated = config.UpdateNodeSettings(req.NodeName, req.ManagedOutputDir);
            return Ok(new { nodeName = updated.NodeName, managedOutputDir = updated.ManagedOutputDir });
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet("browse-fs")]
    public ActionResult<StorageBrowseResponseDto> BrowseFs([FromQuery] string? path = null)
    {
        try
        {
            return Ok(StorageMediaInspector.BrowseDirectory(path, allowedRoots: null));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    public record CreateDashboardDirectoryRequest(string ParentPath, string Name);

    [HttpPost("mkdir")]
    public ActionResult<StorageBrowseEntryDto> CreateDirectory([FromBody] CreateDashboardDirectoryRequest req)
    {
        try
        {
            return Ok(StorageMediaInspector.CreateSubdirectory(req.ParentPath, req.Name, allowedRoots: null, managedOutputDir: null));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("roots")]
    public ActionResult<StorageShareRootDto> AddRoot([FromBody] AddShareRootRequest req)
    {
        try
        {
            return Ok(config.AddShareRoot(req.Name, req.Path, req.ReadOnly));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("roots/{id}")]
    public IActionResult RemoveRoot(string id) =>
        config.RemoveShareRoot(id) ? Ok(new { removed = true }) : NotFound();

    [HttpPost("key/regenerate")]
    public IActionResult RegenerateKey() =>
        Ok(new { pairingKey = config.RegeneratePairingKey() });
}
