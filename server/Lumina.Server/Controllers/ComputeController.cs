using System.Security.Cryptography;
using System.Text.Json;
using Lumina.Compute.Core;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services;
using Lumina.Server.Services.Compute;
using Lumina.Server.Services.Downloads;
using Lumina.Server.Services.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Controllers;

[ApiController]
[Route("api/v1/compute")]
public class ComputeController(
    LuminaDbContext db,
    ComputeNodeRegistry registry,
    ComputeTokenService tokens,
    SettingsService settings,
    StorageAccessService storageAccess) : ControllerBase
{
    // ── Admin Node Management ──

    [Authorize(Roles = "Admin")]
    [HttpGet("nodes")]
    public async Task<ActionResult<ComputeNodesOverviewDto>> GetNodes(CancellationToken ct) =>
        Ok(await registry.GetOverviewAsync(ct));

    [Authorize(Roles = "Admin")]
    [HttpPost("nodes/discover")]
    public async Task<ActionResult<List<DiscoveredComputeNodeDto>>> Discover(CancellationToken ct) =>
        Ok(await registry.DiscoverLanNodesAsync(ct));

    [Authorize(Roles = "Admin")]
    [HttpPost("nodes/test")]
    public async Task<ActionResult<object>> TestNode([FromBody] TestComputeNodeRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.BaseUrl) || string.IsNullOrWhiteSpace(req.ApiKey))
            return BadRequest(new { error = "BaseUrl and Pairing Key are required." });

        try
        {
            var telemetry = await registry.TestNodeAsync(req.BaseUrl, req.ApiKey, ct);
            if (telemetry is null)
                return Ok(new { connected = false, message = "Authentication failed or node unreachable." });

            return Ok(new
            {
                connected = true,
                telemetry,
                message = $"Connected to {telemetry.NodeName} ({telemetry.Gpu.GpuName ?? "CPU"})"
            });
        }
        catch (Exception ex)
        {
            return Ok(new { connected = false, message = ex.Message });
        }
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("nodes")]
    public async Task<ActionResult<ComputeNodeDto>> CreateNode([FromBody] CreateComputeNodeRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.BaseUrl) || string.IsNullOrWhiteSpace(req.ApiKey))
            return BadRequest(new { error = "Name, BaseUrl, and Pairing Key are required." });

        var node = new ComputeNode
        {
            Name = req.Name.Trim(),
            BaseUrl = req.BaseUrl.Trim().TrimEnd('/'),
            EncryptedApiKey = SecretProtector.Protect(req.ApiKey.Trim()),
            Priority = req.Priority,
            IsEnabled = req.IsEnabled,
            EnableUpscaling = req.EnableUpscaling,
            EnableHlsTranscoding = req.EnableHlsTranscoding,
            EnableSlm = req.EnableSlm,
            PathMappingsJson = JsonSerializer.Serialize(req.PathMappings ?? []),
            MacAddress = string.IsNullOrWhiteSpace(req.MacAddress) ? null : req.MacAddress.Trim()
        };

        db.ComputeNodes.Add(node);
        await db.SaveChangesAsync(ct);
        await registry.RefreshAllNodesNowAsync(ct);

        var overview = await registry.GetOverviewAsync(ct);
        return Ok(overview.RemoteNodes.First(n => n.Id == node.Id));
    }

    [Authorize(Roles = "Admin")]
    [HttpPut("nodes/{id:guid}")]
    public async Task<ActionResult<ComputeNodeDto>> UpdateNode(Guid id, [FromBody] UpdateComputeNodeRequest req, CancellationToken ct)
    {
        var node = await db.ComputeNodes.FindAsync([id], ct);
        if (node is null) return NotFound();

        if (!string.IsNullOrWhiteSpace(req.Name)) node.Name = req.Name.Trim();
        if (!string.IsNullOrWhiteSpace(req.BaseUrl)) node.BaseUrl = req.BaseUrl.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(req.ApiKey)) node.EncryptedApiKey = SecretProtector.Protect(req.ApiKey.Trim());
        if (req.Priority.HasValue) node.Priority = req.Priority.Value;
        if (req.IsEnabled.HasValue) node.IsEnabled = req.IsEnabled.Value;
        if (req.EnableUpscaling.HasValue) node.EnableUpscaling = req.EnableUpscaling.Value;
        if (req.EnableHlsTranscoding.HasValue) node.EnableHlsTranscoding = req.EnableHlsTranscoding.Value;
        if (req.EnableSlm.HasValue) node.EnableSlm = req.EnableSlm.Value;
        if (req.PathMappings is not null) node.PathMappingsJson = JsonSerializer.Serialize(req.PathMappings);
        if (req.MacAddress is not null) node.MacAddress = string.IsNullOrWhiteSpace(req.MacAddress) ? null : req.MacAddress.Trim();

        await db.SaveChangesAsync(ct);
        await registry.RefreshAllNodesNowAsync(ct);
        var overview = await registry.GetOverviewAsync(ct);
        return Ok(overview.RemoteNodes.First(n => n.Id == node.Id));
    }

    [Authorize(Roles = "Admin")]
    [HttpDelete("nodes/{id:guid}")]
    public async Task<IActionResult> DeleteNode(Guid id, CancellationToken ct)
    {
        var node = await db.ComputeNodes.FindAsync([id], ct);
        if (node is null) return NotFound();
        db.ComputeNodes.Remove(node);
        await db.SaveChangesAsync(ct);
        return Ok(new { deleted = true });
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("nodes/{id:guid}/wake")]
    public async Task<IActionResult> WakeNode(Guid id, CancellationToken ct)
    {
        var node = await db.ComputeNodes.FindAsync([id], ct);
        if (node is null) return NotFound();
        if (string.IsNullOrWhiteSpace(node.MacAddress))
            return BadRequest(new { error = "No MAC address configured for this node." });

        await WakeOnLanHelper.SendMagicPacketAsync(node.MacAddress, ct);
        return Ok(new { sent = true, message = $"Wake-on-LAN magic packet broadcast to {node.MacAddress}" });
    }

    [Authorize(Roles = "Admin")]
    [HttpPut("settings")]
    public async Task<IActionResult> UpdateSettings([FromBody] UpdateComputeSettingsRequest req, CancellationToken ct)
    {
        await registry.UpdateSettingsAsync(req, ct);
        return Ok(new { updated = true });
    }

    // ── Scoped Token Media Pull / Progress / Push Endpoints ──

    [AllowAnonymous]
    [HttpGet("transfer/pull/{versionId:guid}")]
    public async Task<IActionResult> PullMediaSource(Guid versionId, [FromQuery] string token, CancellationToken ct)
    {
        if (!tokens.ValidateToken(token, versionId, "pull"))
            return Unauthorized(new { error = "Invalid or expired compute pull token." });

        var version = await db.MediaVersions.FindAsync([versionId], ct);
        if (version is null)
            return NotFound();

        if (version.StorageNodeId.HasValue)
        {
            await storageAccess.ProxyFileStreamAsync(version.StorageNodeId.Value, version.FilePath, HttpContext, "application/octet-stream", ct);
            return new EmptyResult();
        }

        if (!System.IO.File.Exists(version.FilePath))
            return NotFound();

        return PhysicalFile(version.FilePath, "application/octet-stream", enableRangeProcessing: true);
    }

    [AllowAnonymous]
    [HttpPost("transfer/progress/{jobId:guid}")]
    public IActionResult ReceiveProgress(Guid jobId, [FromQuery] string token, [FromBody] ComputeUpscaleProgressDto dto)
    {
        if (!tokens.ValidateToken(token, jobId, "progress"))
            return Unauthorized(new { error = "Invalid or expired progress token." });

        registry.NotifyProgress(jobId, dto);
        return Ok();
    }

    [AllowAnonymous]
    [HttpPut("transfer/push/{jobId:guid}")]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> ReceiveUpscaledResult(Guid jobId, [FromQuery] string token, CancellationToken ct)
    {
        if (!tokens.ValidateToken(token, jobId, "push"))
            return Unauthorized(new { error = "Invalid or expired compute push token." });

        var job = await db.UpscaleJobs.FindAsync([jobId], ct);
        if (job is null) return NotFound();

        var cfg = await settings.GetSettingsAsync();
        var itemOutDir = Path.Combine(cfg.ManagedOutputDir, job.MediaItemId.ToString("N"));
        Directory.CreateDirectory(itemOutDir);
        var finalPath = Path.Combine(itemOutDir, $"{job.PresetId}_{job.Id.ToString("N")[..8]}.mp4");
        var tempPath = finalPath + ".incoming";

        await using (var fs = System.IO.File.Create(tempPath))
        {
            await Request.Body.CopyToAsync(fs, ct);
        }

        // Verify optional X-Content-SHA256 checksum
        var expectedSha = Request.Headers["X-Content-SHA256"].FirstOrDefault();
        string actualSha;
        await using (var fs = System.IO.File.OpenRead(tempPath))
        {
            var hash = await SHA256.HashDataAsync(fs, ct);
            actualSha = Convert.ToHexString(hash).ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(expectedSha) && !expectedSha.Equals(actualSha, StringComparison.OrdinalIgnoreCase))
        {
            try { System.IO.File.Delete(tempPath); } catch { }
            return BadRequest(new { error = "SHA-256 checksum mismatch on uploaded compute result." });
        }

        System.IO.File.Move(tempPath, finalPath, overwrite: true);
        registry.NotifyPushCompleted(jobId, finalPath, actualSha);
        return Ok(new { received = true, sha256 = actualSha, path = finalPath });
    }
}
