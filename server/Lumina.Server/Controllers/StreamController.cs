using System.Text;
using System.Text.Json;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Services;
using Lumina.Server.Services.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;

namespace Lumina.Server.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/stream")]
public class StreamController(
    LuminaDbContext db,
    HlsTranscodeManager hls,
    SettingsService settings,
    StorageAccessService storageAccess,
    StorageNodeRegistry storageRegistry) : ControllerBase
{
    private static readonly FileExtensionContentTypeProvider MimeProvider = new();

    [HttpGet("{versionId:guid}/direct")]
    public async Task<IActionResult> DirectPlay(Guid versionId, CancellationToken ct)
    {
        var version = await db.MediaVersions.FindAsync([versionId], ct);
        if (version is null)
            return NotFound();

        if (!MimeProvider.TryGetContentType(version.FilePath, out var contentType))
        {
            contentType = Path.GetExtension(version.FilePath).ToLowerInvariant() switch
            {
                ".mkv" => "video/x-matroska",
                ".webm" => "video/webm",
                ".mov" => "video/quicktime",
                _ => "video/mp4"
            };
        }

        if (version.StorageNodeId.HasValue)
        {
            var (_, _, directRedirect) = await storageRegistry.GetClusterSettingsAsync(ct);
            if (directRedirect)
            {
                if (!await storageAccess.ExistsAsync(version.StorageNodeId, version.FilePath, ct))
                    return NotFound();
                var signedUrl = await storageAccess.BuildSignedReadUrlAsync(
                    version.StorageNodeId.Value, version.FilePath, TimeSpan.FromHours(6), ct);
                return Redirect(signedUrl);
            }

            await storageAccess.ProxyFileStreamAsync(version.StorageNodeId.Value, version.FilePath, HttpContext, contentType, ct);
            return new EmptyResult();
        }

        if (!System.IO.File.Exists(version.FilePath))
            return NotFound();

        return PhysicalFile(version.FilePath, contentType, enableRangeProcessing: true);
    }

    [HttpGet("{versionId:guid}/hls/master.m3u8")]
    public async Task<IActionResult> GetHlsPlaylist(
        Guid versionId,
        [FromQuery] string quality = "1080p",
        [FromQuery] int audioTrack = 0,
        CancellationToken ct = default)
    {
        var version = await db.MediaVersions.FindAsync([versionId], ct);
        if (version is null || !await storageAccess.ExistsAsync(version.StorageNodeId, version.FilePath, ct))
            return NotFound();

        var reqBase = $"{Request.Scheme}://{Request.Host}";
        var session = await hls.GetOrStartSessionAsync(
            versionId, version.FilePath, quality, audioTrack, ct, reqBase, version.StorageNodeId);

        string rawPlaylist;
        if (session.RemoteNodeBaseUrl is not null)
        {
            var remotePlaylist = await hls.TryGetRemoteSessionFileAsync(session.SessionId, "index.m3u8", ct);
            if (remotePlaylist is null)
                return StatusCode(503, new { error = "Remote HLS transcoder is still initializing, please retry." });
            rawPlaylist = Encoding.UTF8.GetString(remotePlaylist.Value.Bytes);
        }
        else
        {
            var playlistPath = hls.GetSessionFilePath(session.SessionId, "index.m3u8");
            if (playlistPath is null)
                return StatusCode(503, new { error = "HLS transcoder is still initializing, please retry." });
            rawPlaylist = await System.IO.File.ReadAllTextAsync(playlistPath, ct);
        }

        var token = Request.Query["token"].FirstOrDefault();
        var tokenSuffix = string.IsNullOrEmpty(token) ? "" : $"?token={Uri.EscapeDataString(token)}";

        var rewritten = new StringBuilder();
        foreach (var line in rawPlaylist.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            rewritten.AppendLine(
                !string.IsNullOrWhiteSpace(trimmed) && !trimmed.StartsWith('#')
                    ? $"/api/v1/stream/hls/{session.SessionId}/{trimmed}{tokenSuffix}"
                    : trimmed);
        }

        return Content(rewritten.ToString(), "application/vnd.apple.mpegurl");
    }

    [HttpGet("hls/{sessionId}/{segmentName}")]
    public async Task<IActionResult> GetHlsSegment(string sessionId, string segmentName, CancellationToken ct)
    {
        var remote = await hls.TryGetRemoteSessionFileAsync(sessionId, segmentName, ct);
        if (remote is not null)
            return File(remote.Value.Bytes, remote.Value.ContentType);

        var fullPath = hls.GetSessionFilePath(sessionId, segmentName);
        if (fullPath is null) return NotFound();

        var mime = segmentName.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
            ? "application/vnd.apple.mpegurl"
            : "video/mp2t";
        return PhysicalFile(fullPath, mime);
    }

    [HttpGet("{versionId:guid}/subtitles/{trackIndex:int}.vtt")]
    public async Task<IActionResult> GetSubtitleVtt(Guid versionId, int trackIndex, CancellationToken ct)
    {
        var version = await db.MediaVersions.FindAsync([versionId], ct);
        if (version is null)
            return NotFound();

        List<SubtitleTrackDto> subs;
        try { subs = JsonSerializer.Deserialize<List<SubtitleTrackDto>>(version.SubtitlesJson) ?? []; }
        catch { subs = []; }

        var track = subs.FirstOrDefault(s => s.Index == trackIndex);
        if (track is null) return NotFound();

        var cfg = await settings.GetSettingsAsync();
        if (track.IsExternal && !string.IsNullOrEmpty(track.ExternalPath) && System.IO.File.Exists(track.ExternalPath))
        {
            if (track.ExternalPath.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase))
                return PhysicalFile(track.ExternalPath, "text/vtt");

            var res = await ProcessRunner.RunCaptureAsync(cfg.FfmpegPath, $"-i \"{track.ExternalPath}\" -f webvtt pipe:1", TimeSpan.FromSeconds(20), cancellationToken: ct);
            return res.ExitCode == 0 ? Content(res.StdOut, "text/vtt") : StatusCode(500);
        }

        if (!await storageAccess.ExistsAsync(version.StorageNodeId, version.FilePath, ct))
            return NotFound();

        var vtt = await storageAccess.ExtractSubtitleVttAsync(version.StorageNodeId, version.FilePath, track, ct);
        return vtt is not null ? Content(vtt, "text/vtt") : StatusCode(500);
    }

    /// <summary>
    /// Drag-and-drop subtitle upload (.srt or .vtt) attached directly to this media item's versions.
    /// </summary>
    [HttpPost("{versionId:guid}/subtitles/upload")]
    public async Task<ActionResult<SubtitleTrackDto>> UploadSubtitle(Guid versionId, IFormFile file, CancellationToken ct)
    {
        var version = await db.MediaVersions.FindAsync([versionId], ct);
        if (version is null) return NotFound();
        if (file is null || file.Length == 0 || file.Length > 10_000_000)
            return BadRequest(new { error = "Upload a valid .srt or .vtt file under 10 MB." });

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext is not (".srt" or ".vtt"))
            return BadRequest(new { error = "Only .srt and .vtt subtitle files are supported." });

        var subDir = Path.Combine(settings.DataDir, "subtitles", version.MediaItemId.ToString("N"));
        Directory.CreateDirectory(subDir);
        var safeFileName = $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}_{Path.GetFileName(file.FileName)}";
        var destPath = Path.Combine(subDir, safeFileName);
        await using (var fs = System.IO.File.Create(destPath))
            await file.CopyToAsync(fs, ct);

        var siblingVersions = db.MediaVersions.Where(v => v.MediaItemId == version.MediaItemId).ToList();
        SubtitleTrackDto? addedTrack = null;

        foreach (var v in siblingVersions)
        {
            List<SubtitleTrackDto> subs;
            try { subs = JsonSerializer.Deserialize<List<SubtitleTrackDto>>(v.SubtitlesJson) ?? []; }
            catch { subs = []; }

            var nextIdx = subs.Count > 0 ? subs.Max(s => s.Index) + 1 : 0;
            var track = new SubtitleTrackDto(
                nextIdx,
                "und",
                $"Uploaded ({Path.GetFileNameWithoutExtension(file.FileName)})",
                ext.TrimStart('.'),
                true,
                destPath);

            subs.Add(track);
            v.SubtitlesJson = JsonSerializer.Serialize(subs);
            if (v.Id == versionId) addedTrack = track;
        }

        await db.SaveChangesAsync(ct);
        return Ok(addedTrack!);
    }

    /// <summary>
    /// Generates (once, cached) a 10x10 JPEG Trickplay storyboard sprite sheet for hover seekbar thumbnails.
    /// </summary>
    [HttpGet("{versionId:guid}/storyboard")]
    public async Task<ActionResult<object>> GetStoryboardMeta(Guid versionId, CancellationToken ct)
    {
        var version = await db.MediaVersions.FindAsync([versionId], ct);
        if (version is null || !await storageAccess.ExistsAsync(version.StorageNodeId, version.FilePath, ct)) return NotFound();

        var item = await db.MediaItems.FindAsync([version.MediaItemId], ct);
        var duration = Math.Max(10, item?.DurationSeconds ?? 60);

        const int cols = 10;
        const int rows = 10;
        const int totalTiles = cols * rows;
        const int tileW = 160;
        const int tileH = 90;
        var interval = Math.Max(1.0, duration / totalTiles);

        var sbDir = Path.Combine(settings.DataDir, "storyboards");
        Directory.CreateDirectory(sbDir);
        var spritePath = Path.Combine(sbDir, $"{version.MediaItemId:N}.jpg");

        if (!System.IO.File.Exists(spritePath))
        {
            try
            {
                var ok = await storageAccess.GenerateStoryboardToFileAsync(version.StorageNodeId, version.FilePath, duration, spritePath, ct);
                if (!ok || !System.IO.File.Exists(spritePath))
                    return StatusCode(503, new { error = "Storyboard unavailable for this file." });
            }
            catch (OperationCanceledException)
            {
                return StatusCode(499);
            }
        }

        var token = Request.Query["token"].FirstOrDefault()
                    ?? Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase);
        var tokenQs = string.IsNullOrEmpty(token) ? "" : $"?token={Uri.EscapeDataString(token)}";

        return Ok(new
        {
            imageUrl = $"/api/v1/stream/{versionId}/storyboard.jpg{tokenQs}",
            columns = cols,
            rows,
            tileWidth = tileW,
            tileHeight = tileH,
            intervalSeconds = interval,
            totalTiles,
            durationSeconds = duration
        });
    }

    [HttpGet("{versionId:guid}/storyboard.jpg")]
    public async Task<IActionResult> GetStoryboardImage(Guid versionId)
    {
        var version = await db.MediaVersions.FindAsync(versionId);
        if (version is null) return NotFound();
        var spritePath = Path.Combine(settings.DataDir, "storyboards", $"{version.MediaItemId:N}.jpg");
        if (!System.IO.File.Exists(spritePath)) return NotFound();
        Response.Headers.CacheControl = "public,max-age=86400";
        return PhysicalFile(spritePath, "image/jpeg");
    }
}
