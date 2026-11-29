using Lumina.Compute.Core;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services.Downloads;
using Lumina.Server.Services.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumina.Server.Controllers;

[Authorize(Roles = "Admin")]
[ApiController]
[Route("api/v1/storage-nodes")]
public class StorageController(
    LuminaDbContext db,
    StorageNodeRegistry registry,
    StorageAccessService storageAccess) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<StorageNodesOverviewDto>> GetNodes(CancellationToken ct) =>
        Ok(await registry.GetOverviewAsync(ct));

    [HttpPost("discover")]
    public async Task<ActionResult<List<Lumina.Storage.Core.DiscoveredStorageNodeDto>>> Discover(CancellationToken ct) =>
        Ok(await registry.DiscoverLanNodesAsync(ct));

    [HttpPost("test")]
    public async Task<ActionResult<object>> TestNode([FromBody] TestStorageNodeRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.BaseUrl) || string.IsNullOrWhiteSpace(req.ApiKey))
            return BadRequest(new { error = "BaseUrl and Pairing Key are required." });

        try
        {
            var telemetry = await registry.TestNodeAsync(req.BaseUrl, req.ApiKey, ct);
            if (telemetry is null)
                return Ok(new { connected = false, message = "Authentication failed or storage node unreachable." });

            return Ok(new
            {
                connected = true,
                telemetry,
                message = $"Connected to {telemetry.NodeName} ({telemetry.ShareRootCount} shared folder(s))"
            });
        }
        catch (Exception ex)
        {
            return Ok(new { connected = false, message = ex.Message });
        }
    }

    [HttpPost]
    public async Task<ActionResult<StorageNodeDto>> CreateNode([FromBody] CreateStorageNodeRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.BaseUrl) || string.IsNullOrWhiteSpace(req.ApiKey))
            return BadRequest(new { error = "Name, BaseUrl, and Pairing Key are required." });

        var node = new StorageNode
        {
            Name = req.Name.Trim(),
            BaseUrl = req.BaseUrl.Trim().TrimEnd('/'),
            EncryptedApiKey = SecretProtector.Protect(req.ApiKey.Trim()),
            Priority = req.Priority,
            IsEnabled = req.IsEnabled,
            AllowUpscaleOutputs = req.AllowUpscaleOutputs,
            AllowDownloadImports = req.AllowDownloadImports,
            MacAddress = string.IsNullOrWhiteSpace(req.MacAddress) ? null : req.MacAddress.Trim()
        };

        db.StorageNodes.Add(node);
        await db.SaveChangesAsync(ct);
        await registry.RefreshAllNodesNowAsync(ct);

        var overview = await registry.GetOverviewAsync(ct);
        return Ok(overview.RemoteNodes.First(n => n.Id == node.Id));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<StorageNodeDto>> UpdateNode(Guid id, [FromBody] UpdateStorageNodeRequest req, CancellationToken ct)
    {
        var node = await db.StorageNodes.FindAsync([id], ct);
        if (node is null) return NotFound();

        if (!string.IsNullOrWhiteSpace(req.Name)) node.Name = req.Name.Trim();
        if (!string.IsNullOrWhiteSpace(req.BaseUrl)) node.BaseUrl = req.BaseUrl.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(req.ApiKey)) node.EncryptedApiKey = SecretProtector.Protect(req.ApiKey.Trim());
        if (req.Priority.HasValue) node.Priority = req.Priority.Value;
        if (req.IsEnabled.HasValue) node.IsEnabled = req.IsEnabled.Value;
        if (req.AllowUpscaleOutputs.HasValue) node.AllowUpscaleOutputs = req.AllowUpscaleOutputs.Value;
        if (req.AllowDownloadImports.HasValue) node.AllowDownloadImports = req.AllowDownloadImports.Value;
        if (req.MacAddress is not null) node.MacAddress = string.IsNullOrWhiteSpace(req.MacAddress) ? null : req.MacAddress.Trim();

        await db.SaveChangesAsync(ct);
        await registry.RefreshAllNodesNowAsync(ct);
        var overview = await registry.GetOverviewAsync(ct);
        return Ok(overview.RemoteNodes.First(n => n.Id == node.Id));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteNode(Guid id, CancellationToken ct)
    {
        var node = await db.StorageNodes.FindAsync([id], ct);
        if (node is null) return NotFound();
        db.StorageNodes.Remove(node);
        await db.SaveChangesAsync(ct);
        return Ok(new { deleted = true });
    }

    [HttpPost("{id:guid}/wake")]
    public async Task<IActionResult> WakeNode(Guid id, CancellationToken ct)
    {
        var node = await db.StorageNodes.FindAsync([id], ct);
        if (node is null) return NotFound();
        if (string.IsNullOrWhiteSpace(node.MacAddress))
            return BadRequest(new { error = "No MAC address configured for this node." });

        await WakeOnLanHelper.SendMagicPacketAsync(node.MacAddress, ct);
        return Ok(new { sent = true, message = $"Wake-on-LAN magic packet broadcast to {node.MacAddress}" });
    }

    [HttpGet("{id:guid}/browse")]
    public async Task<ActionResult<BrowseFsResponse>> BrowseNode(Guid id, [FromQuery] string? path = null, CancellationToken ct = default)
    {
        try
        {
            return Ok(await storageAccess.BrowseDirectoryAsync(id, path, ct));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPut("settings")]
    public async Task<IActionResult> UpdateSettings([FromBody] UpdateStorageSettingsRequest req, CancellationToken ct)
    {
        await registry.UpdateSettingsAsync(req, ct);
        return Ok(new { updated = true });
    }
}
