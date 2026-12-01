using System.Security.Cryptography;
using Lumina.Storage.Core;
using Lumina.Storage.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;

namespace Lumina.Storage.Controllers;

[ApiController]
[Route("api/v1/storage")]
public class StorageNodeController(
    StorageConfigService config,
    StorageWatcherService watcher) : ControllerBase
{
    private static readonly FileExtensionContentTypeProvider MimeProvider = new();

    [HttpGet("telemetry")]
    public ActionResult<StorageTelemetryDto> GetTelemetry() =>
        Ok(config.GetTelemetry(watcher.LatestSeq));

    [HttpGet("browse")]
    public ActionResult<StorageBrowseResponseDto> Browse([FromQuery] string? path = null)
    {
        try
        {
            var roots = config.GetShareRootDtos();
            return Ok(StorageMediaInspector.BrowseDirectory(path, roots));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (DirectoryNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    public record CreateNodeDirectoryRequest(string ParentPath, string Name);

    [HttpPost("mkdir")]
    public ActionResult<StorageBrowseEntryDto> CreateDirectory([FromBody] CreateNodeDirectoryRequest req)
    {
        try
        {
            return Ok(StorageMediaInspector.CreateSubdirectory(
                req.ParentPath, req.Name, config.GetShareRootDtos(), config.GetManagedOutputDir()));
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = ex.Message });
        }
        catch (DirectoryNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet("files")]
    public ActionResult<List<StorageFileEntryDto>> ListFiles([FromQuery] string path)
    {
        if (!TryValidateReadPath(path, out var normalized, out var err))
            return err!;

        if (!Directory.Exists(normalized))
            return NotFound(new { error = $"Directory does not exist: {normalized}" });

        return Ok(StorageMediaInspector.EnumerateVideoFiles(normalized));
    }

    [HttpGet("exists")]
    public IActionResult Exists([FromQuery] string path)
    {
        if (!TryValidateReadPath(path, out var normalized, out var err))
            return err!;

        var exists = System.IO.File.Exists(normalized);
        var size = exists ? new FileInfo(normalized).Length : 0L;
        return Ok(new { exists, sizeBytes = size });
    }

    [HttpGet("probe")]
    public async Task<ActionResult<StorageProbeResultDto>> Probe([FromQuery] string path, CancellationToken ct)
    {
        if (!TryValidateReadPath(path, out var normalized, out var err))
            return err!;

        if (!System.IO.File.Exists(normalized))
            return NotFound();

        var (_, ffprobe) = config.GetToolPaths();
        return Ok(await StorageMediaInspector.ProbeFileAsync(ffprobe, normalized, ct));
    }

    [HttpGet("thumbnail")]
    public async Task<IActionResult> Thumbnail([FromQuery] string path, [FromQuery] double duration = 0, CancellationToken ct = default)
    {
        if (!TryValidateReadPath(path, out var normalized, out var err))
            return err!;
        if (!System.IO.File.Exists(normalized)) return NotFound();

        var (ffmpeg, _) = config.GetToolPaths();
        var bytes = await StorageMediaInspector.GenerateThumbnailBytesAsync(ffmpeg, normalized, duration, ct);
        return bytes is null ? NotFound() : File(bytes, "image/jpeg");
    }

    [HttpGet("frame")]
    public async Task<IActionResult> Frame(
        [FromQuery] string path,
        [FromQuery] double ts = 10,
        [FromQuery] int width = 800,
        CancellationToken ct = default)
    {
        if (!TryValidateReadPath(path, out var normalized, out var err))
            return err!;
        if (!System.IO.File.Exists(normalized)) return NotFound();

        var (ffmpeg, _) = config.GetToolPaths();
        var bytes = await StorageMediaInspector.ExtractFrameBytesAsync(ffmpeg, normalized, ts, Math.Clamp(width, 160, 1920), ct);
        return bytes is null ? StatusCode(500) : File(bytes, "image/jpeg");
    }

    [HttpGet("subtitle")]
    public async Task<IActionResult> Subtitle(
        [FromQuery] string path,
        [FromQuery] int trackIndex = 0,
        [FromQuery] bool isExternal = false,
        [FromQuery] string? externalPath = null,
        CancellationToken ct = default)
    {
        if (!TryValidateReadPath(path, out var normalized, out var err))
            return err!;
        if (!System.IO.File.Exists(normalized)) return NotFound();

        string? validatedExt = null;
        if (isExternal && !string.IsNullOrWhiteSpace(externalPath))
        {
            if (!TryValidateReadPath(externalPath, out validatedExt, out var extErr))
                return extErr!;
        }

        var (ffmpeg, _) = config.GetToolPaths();
        var vtt = await StorageMediaInspector.ExtractSubtitleVttAsync(ffmpeg, normalized, trackIndex, isExternal, validatedExt, ct);
        return vtt is null ? NotFound() : Content(vtt, "text/vtt");
    }

    [HttpGet("storyboard")]
    public async Task<IActionResult> Storyboard([FromQuery] string path, [FromQuery] double duration = 60, CancellationToken ct = default)
    {
        if (!TryValidateReadPath(path, out var normalized, out var err))
            return err!;
        if (!System.IO.File.Exists(normalized)) return NotFound();

        var (ffmpeg, _) = config.GetToolPaths();
        var bytes = await StorageMediaInspector.GenerateStoryboardJpegBytesAsync(ffmpeg, normalized, duration, ct: ct);
        return bytes is null ? StatusCode(503) : File(bytes, "image/jpeg");
    }

    [HttpGet("changes")]
    public ActionResult<StorageChangesResponseDto> GetChanges([FromQuery] long since = 0) =>
        Ok(watcher.GetChangesSince(since));

    [HttpGet("file")]
    public IActionResult StreamFile([FromQuery] string path)
    {
        if (!TryValidateReadPath(path, out var normalized, out var err))
            return err!;
        if (!System.IO.File.Exists(normalized))
            return NotFound();

        using var _ = config.BeginTransfer();
        return PhysicalFile(normalized, ResolveVideoMime(normalized), enableRangeProcessing: true);
    }

    [HttpPut("file")]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> WriteFile([FromQuery] string path, CancellationToken ct)
    {
        if (!TryValidateWritePath(path, out var normalized, out var err))
            return err!;

        return await WriteStreamToPathAsync(normalized, ct);
    }

    [HttpDelete("file")]
    public IActionResult DeleteFile([FromQuery] string path)
    {
        if (!TryValidateWritePath(path, out var normalized, out var err))
            return err!;

        if (System.IO.File.Exists(normalized))
        {
            System.IO.File.Delete(normalized);
        }
        return Ok(new { deleted = true });
    }

    [HttpPost("roots")]
    public ActionResult<StorageShareRootDto> AddRoot([FromBody] AddShareRootRequest req)
    {
        try
        {
            return Ok(config.AddShareRoot(req.Name, req.Path, req.ReadOnly));
        }
        catch (DirectoryNotFoundException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("roots/{id}")]
    public IActionResult RemoveRoot(string id) =>
        config.RemoveShareRoot(id) ? Ok(new { removed = true }) : NotFound();

    // ── Direct HMAC-Signed Read / Write Endpoints (used by Lumina.Compute and direct redirects) ──

    [AllowAnonymous]
    [HttpGet("signed/read")]
    public IActionResult SignedRead([FromQuery] string path, [FromQuery] string token)
    {
        if (string.IsNullOrWhiteSpace(path))
            return BadRequest(new { error = "Path is required." });

        string normalized;
        try { normalized = StoragePathGuard.NormalizePath(path); }
        catch { return BadRequest(new { error = "Invalid path." }); }

        if (!StorageTokenSigner.ValidateToken(config.GetPairingKey(), token, normalized, "read"))
            return Unauthorized(new { error = "Invalid or expired storage read token." });

        if (!StoragePathGuard.IsAllowedReadPath(normalized, config.GetShareRootDtos(), config.GetManagedOutputDir()))
            return Forbid();

        if (!System.IO.File.Exists(normalized))
            return NotFound();

        using var _ = config.BeginTransfer();
        return PhysicalFile(normalized, ResolveVideoMime(normalized), enableRangeProcessing: true);
    }

    [AllowAnonymous]
    [HttpPut("signed/write")]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> SignedWrite([FromQuery] string path, [FromQuery] string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path))
            return BadRequest(new { error = "Path is required." });

        string normalized;
        try { normalized = StoragePathGuard.NormalizePath(path); }
        catch { return BadRequest(new { error = "Invalid path." }); }

        if (!StorageTokenSigner.ValidateToken(config.GetPairingKey(), token, normalized, "write"))
            return Unauthorized(new { error = "Invalid or expired storage write token." });

        if (!StoragePathGuard.IsAllowedWritePath(normalized, config.GetShareRootDtos(), config.GetManagedOutputDir()))
            return Forbid();

        return await WriteStreamToPathAsync(normalized, ct);
    }

    private async Task<IActionResult> WriteStreamToPathAsync(string normalizedTargetPath, CancellationToken ct)
    {
        using var _ = config.BeginTransfer();
        var dir = Path.GetDirectoryName(normalizedTargetPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{normalizedTargetPath}.{Guid.NewGuid():N}.incoming";
        try
        {
            await using (var fs = System.IO.File.Create(tempPath))
            {
                await Request.Body.CopyToAsync(fs, ct);
            }

            string actualSha;
            await using (var fs = System.IO.File.OpenRead(tempPath))
            {
                var hash = await SHA256.HashDataAsync(fs, ct);
                actualSha = Convert.ToHexString(hash).ToLowerInvariant();
            }

            var expectedSha = Request.Headers["X-Content-SHA256"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(expectedSha) &&
                !expectedSha.Equals(actualSha, StringComparison.OrdinalIgnoreCase))
            {
                try { System.IO.File.Delete(tempPath); } catch { }
                return BadRequest(new { error = "SHA-256 checksum mismatch on uploaded file." });
            }

            System.IO.File.Move(tempPath, normalizedTargetPath, overwrite: true);
            var sizeBytes = new FileInfo(normalizedTargetPath).Length;
            return Ok(new { received = true, sha256 = actualSha, path = normalizedTargetPath, sizeBytes });
        }
        catch
        {
            try { if (System.IO.File.Exists(tempPath)) System.IO.File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private bool TryValidateReadPath(string? path, out string normalized, out ActionResult? error)
    {
        normalized = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = BadRequest(new { error = "Path is required." });
            return false;
        }

        try { normalized = StoragePathGuard.NormalizePath(path); }
        catch
        {
            error = BadRequest(new { error = "Invalid filesystem path." });
            return false;
        }

        if (!StoragePathGuard.IsAllowedReadPath(normalized, config.GetShareRootDtos(), config.GetManagedOutputDir()))
        {
            error = StatusCode(StatusCodes.Status403Forbidden, new { error = "Path is outside configured Storage Share Roots." });
            return false;
        }
        return true;
    }

    private bool TryValidateWritePath(string? path, out string normalized, out ActionResult? error)
    {
        normalized = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = BadRequest(new { error = "Path is required." });
            return false;
        }

        try { normalized = StoragePathGuard.NormalizePath(path); }
        catch
        {
            error = BadRequest(new { error = "Invalid filesystem path." });
            return false;
        }

        if (!StoragePathGuard.IsAllowedWritePath(normalized, config.GetShareRootDtos(), config.GetManagedOutputDir()))
        {
            error = StatusCode(StatusCodes.Status403Forbidden, new { error = "Path is read-only or outside configured writable Storage Share Roots." });
            return false;
        }
        return true;
    }

    private static string ResolveVideoMime(string filePath)
    {
        if (MimeProvider.TryGetContentType(filePath, out var mime))
            return mime;
        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".mkv" => "video/x-matroska",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            _ => "video/mp4"
        };
    }
}
