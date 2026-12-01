using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Lumina.Server.DTOs;
using Lumina.Storage.Core;

namespace Lumina.Server.Services.Storage;

public record UpscaleOutputTarget(
    Guid? TargetNodeId,
    string TargetFilePath,
    string? SignedWriteUrl);

/// <summary>
/// Unified local/remote storage facade.
/// When StorageNodeId is null, executes against Lumina.Server's own local filesystem;
/// when StorageNodeId is set, executes over HTTP against the paired Lumina.Storage node.
/// </summary>
public class StorageAccessService(
    StorageNodeRegistry registry,
    SettingsService settings,
    HttpClient http,
    ILogger<StorageAccessService> logger)
{
    public async Task<bool> ExistsAsync(Guid? storageNodeId, string path, CancellationToken ct = default)
    {
        if (!storageNodeId.HasValue)
            return File.Exists(path);

        var node = await registry.ResolveNodeAsync(storageNodeId.Value, ct);
        if (node is null) return false;

        try
        {
            using var req = CreateRequest(HttpMethod.Get, node, $"/api/v1/storage/exists?path={Uri.EscapeDataString(path)}");
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return false;
            var body = await resp.Content.ReadFromJsonAsync<ExistsResponse>(ct);
            return body?.Exists == true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<List<StorageFileEntryDto>> EnumerateVideoFilesAsync(Guid? storageNodeId, string rootPath, CancellationToken ct = default)
    {
        if (!storageNodeId.HasValue)
            return StorageMediaInspector.EnumerateVideoFiles(rootPath);

        var node = await RequireNodeAsync(storageNodeId.Value, ct);
        using var req = CreateRequest(HttpMethod.Get, node, $"/api/v1/storage/files?path={Uri.EscapeDataString(rootPath)}");
        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<List<StorageFileEntryDto>>(ct)) ?? [];
    }

    public async Task<BrowseFsResponse> BrowseDirectoryAsync(Guid? storageNodeId, string? path, CancellationToken ct = default)
    {
        StorageBrowseResponseDto src;
        if (!storageNodeId.HasValue)
        {
            src = StorageMediaInspector.BrowseDirectory(path, allowedRoots: null);
        }
        else
        {
            var node = await RequireNodeAsync(storageNodeId.Value, ct);
            var qs = string.IsNullOrWhiteSpace(path) ? string.Empty : $"?path={Uri.EscapeDataString(path)}";
            using var req = CreateRequest(HttpMethod.Get, node, $"/api/v1/storage/browse{qs}");
            using var resp = await http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            src = (await resp.Content.ReadFromJsonAsync<StorageBrowseResponseDto>(ct))!;
        }

        static DirectoryEntryDto MapEntry(StorageBrowseEntryDto d) =>
            new(d.Name, d.FullPath, d.VideoCount, d.IsDrive, d.FreeBytes, d.TotalBytes);

        return new BrowseFsResponse(
            src.CurrentPath,
            src.ParentPath,
            src.Directories.Select(MapEntry).ToList(),
            src.Shortcuts?.Select(MapEntry).ToList(),
            src.CurrentVideoCount,
            src.SampleVideos);
    }

    public async Task<DirectoryEntryDto> CreateDirectoryAsync(
        Guid? storageNodeId,
        string parentPath,
        string name,
        CancellationToken ct = default)
    {
        StorageBrowseEntryDto created;
        if (!storageNodeId.HasValue)
        {
            created = StorageMediaInspector.CreateSubdirectory(parentPath, name, allowedRoots: null, managedOutputDir: null);
        }
        else
        {
            var node = await RequireNodeAsync(storageNodeId.Value, ct);
            using var req = CreateRequest(HttpMethod.Post, node, "/api/v1/storage/mkdir");
            req.Content = JsonContent.Create(new { parentPath, name });
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? $"Failed ({resp.StatusCode})" : err);
            }
            created = (await resp.Content.ReadFromJsonAsync<StorageBrowseEntryDto>(ct))!;
        }

        return new DirectoryEntryDto(created.Name, created.FullPath, created.VideoCount, created.IsDrive, created.FreeBytes, created.TotalBytes);
    }

    public async Task<ProbeResult> ProbeAsync(Guid? storageNodeId, string filePath, FfprobeService localFfprobe, CancellationToken ct = default)
    {
        if (!storageNodeId.HasValue)
            return await localFfprobe.ProbeAsync(filePath, ct);

        var node = await RequireNodeAsync(storageNodeId.Value, ct);
        using var req = CreateRequest(HttpMethod.Get, node, $"/api/v1/storage/probe?path={Uri.EscapeDataString(filePath)}");
        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var dto = (await resp.Content.ReadFromJsonAsync<StorageProbeResultDto>(ct))!;

        return new ProbeResult(
            dto.DurationSeconds,
            dto.Width,
            dto.Height,
            dto.FrameRate,
            dto.VideoCodec,
            dto.AudioCodec,
            dto.Bitrate,
            dto.FileSizeBytes,
            dto.Subtitles.Select(s => new SubtitleTrackDto(s.Index, s.Language, s.Title, s.Codec, s.IsExternal, s.ExternalPath)).ToList(),
            dto.AudioTracks.Select(a => new AudioTrackDto(a.Index, a.Language, a.Title, a.Codec, a.Channels)).ToList(),
            dto.Chapters.Select(c => new ChapterDto(c.Title, c.StartSeconds, c.EndSeconds)).ToList());
    }

    public async Task<string?> GenerateThumbnailToFileAsync(
        Guid? storageNodeId,
        string videoPath,
        double durationSeconds,
        string localOutputPath,
        FfprobeService localFfprobe,
        CancellationToken ct = default)
    {
        if (!storageNodeId.HasValue)
            return await localFfprobe.GenerateThumbnailAsync(videoPath, durationSeconds, localOutputPath, ct);

        try
        {
            var node = await RequireNodeAsync(storageNodeId.Value, ct);
            var url = $"/api/v1/storage/thumbnail?path={Uri.EscapeDataString(videoPath)}&duration={durationSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}";
            using var req = CreateRequest(HttpMethod.Get, node, url);
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length == 0) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(localOutputPath)!);
            await File.WriteAllBytesAsync(localOutputPath, bytes, ct);
            return localOutputPath;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Remote thumbnail generation failed for {Path}", videoPath);
            return null;
        }
    }

    public async Task<byte[]?> ExtractFrameBytesAsync(
        Guid? storageNodeId,
        string videoPath,
        double ts,
        int width,
        CancellationToken ct = default)
    {
        if (!storageNodeId.HasValue)
        {
            var cfg = await settings.GetSettingsAsync();
            return await StorageMediaInspector.ExtractFrameBytesAsync(cfg.FfmpegPath, videoPath, ts, width, ct);
        }

        var node = await RequireNodeAsync(storageNodeId.Value, ct);
        var url = $"/api/v1/storage/frame?path={Uri.EscapeDataString(videoPath)}&ts={ts.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}&width={width}";
        using var req = CreateRequest(HttpMethod.Get, node, url);
        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<string?> ExtractSubtitleVttAsync(
        Guid? storageNodeId,
        string videoPath,
        SubtitleTrackDto track,
        CancellationToken ct = default)
    {
        if (!storageNodeId.HasValue)
        {
            var cfg = await settings.GetSettingsAsync();
            return await StorageMediaInspector.ExtractSubtitleVttAsync(cfg.FfmpegPath, videoPath, track.Index, track.IsExternal, track.ExternalPath, ct);
        }

        var node = await RequireNodeAsync(storageNodeId.Value, ct);
        var url = $"/api/v1/storage/subtitle?path={Uri.EscapeDataString(videoPath)}&trackIndex={track.Index}&isExternal={track.IsExternal.ToString().ToLowerInvariant()}";
        if (!string.IsNullOrWhiteSpace(track.ExternalPath))
            url += $"&externalPath={Uri.EscapeDataString(track.ExternalPath)}";

        using var req = CreateRequest(HttpMethod.Get, node, url);
        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public async Task<bool> GenerateStoryboardToFileAsync(
        Guid? storageNodeId,
        string videoPath,
        double durationSeconds,
        string localSpritePath,
        CancellationToken ct = default)
    {
        byte[]? bytes;
        if (!storageNodeId.HasValue)
        {
            var cfg = await settings.GetSettingsAsync();
            bytes = await StorageMediaInspector.GenerateStoryboardJpegBytesAsync(cfg.FfmpegPath, videoPath, durationSeconds, ct: ct);
        }
        else
        {
            var node = await RequireNodeAsync(storageNodeId.Value, ct);
            var url = $"/api/v1/storage/storyboard?path={Uri.EscapeDataString(videoPath)}&duration={durationSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}";
            using var req = CreateRequest(HttpMethod.Get, node, url);
            using var resp = await http.SendAsync(req, ct);
            bytes = resp.IsSuccessStatusCode ? await resp.Content.ReadAsByteArrayAsync(ct) : null;
        }

        if (bytes is null || bytes.Length == 0) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(localSpritePath)!);
        await File.WriteAllBytesAsync(localSpritePath, bytes, ct);
        return true;
    }

    public async Task<string> BuildSignedReadUrlAsync(Guid nodeId, string filePath, TimeSpan ttl, CancellationToken ct = default)
    {
        var node = await RequireNodeAsync(nodeId, ct);
        var token = StorageTokenSigner.CreateToken(node.ApiKey, filePath, "read", ttl);
        return $"{node.BaseUrl}/api/v1/storage/signed/read?path={Uri.EscapeDataString(filePath)}&token={Uri.EscapeDataString(token)}";
    }

    public async Task<string> BuildSignedWriteUrlAsync(Guid nodeId, string filePath, TimeSpan ttl, CancellationToken ct = default)
    {
        var node = await RequireNodeAsync(nodeId, ct);
        var token = StorageTokenSigner.CreateToken(node.ApiKey, filePath, "write", ttl);
        return $"{node.BaseUrl}/api/v1/storage/signed/write?path={Uri.EscapeDataString(filePath)}&token={Uri.EscapeDataString(token)}";
    }

    public async Task<UpscaleOutputTarget> ResolveUpscaleOutputTargetAsync(
        Guid? sourceNodeId,
        Guid mediaItemId,
        string presetId,
        Guid jobId,
        CancellationToken ct = default)
    {
        var targetNodeId = await registry.SelectTargetNodeForWriteAsync(sourceNodeId, forUpscale: true, ct);
        if (!targetNodeId.HasValue)
        {
            var cfg = await settings.GetSettingsAsync();
            var itemOutDir = Path.Combine(cfg.ManagedOutputDir, mediaItemId.ToString("N"));
            Directory.CreateDirectory(itemOutDir);
            var outFile = Path.Combine(itemOutDir, $"{presetId}_{jobId.ToString("N")[..8]}.mp4");
            return new UpscaleOutputTarget(null, outFile, null);
        }

        var node = await RequireNodeAsync(targetNodeId.Value, ct);
        var statusUrl = $"{node.BaseUrl}/api/v1/dashboard/status";
        string remoteManagedDir;
        using (var req = CreateRequest(HttpMethod.Get, node, "/api/v1/dashboard/status"))
        using (var resp = await http.SendAsync(req, ct))
        {
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadFromJsonAsync<DashboardStatusLite>(ct);
            remoteManagedDir = json?.ManagedOutputDir ?? throw new InvalidOperationException($"Storage node '{node.Name}' has no ManagedOutputDir.");
        }

        var sep = remoteManagedDir.Contains('\\') ? '\\' : '/';
        var targetPath = $"{remoteManagedDir.TrimEnd('\\', '/')}{sep}{mediaItemId:N}{sep}{presetId}_{jobId.ToString("N")[..8]}.mp4";
        var writeUrl = await BuildSignedWriteUrlAsync(targetNodeId.Value, targetPath, TimeSpan.FromHours(6), ct);
        return new UpscaleOutputTarget(targetNodeId.Value, targetPath, writeUrl);
    }

    public async Task UploadFileToNodeAsync(Guid nodeId, string remoteTargetPath, string localSourcePath, CancellationToken ct = default)
    {
        var node = await RequireNodeAsync(nodeId, ct);

        string sha256;
        await using (var hashStream = File.OpenRead(localSourcePath))
        {
            var hash = await SHA256.HashDataAsync(hashStream, ct);
            sha256 = Convert.ToHexString(hash).ToLowerInvariant();
        }

        await using var fs = File.OpenRead(localSourcePath);
        using var req = CreateRequest(HttpMethod.Put, node, $"/api/v1/storage/file?path={Uri.EscapeDataString(remoteTargetPath)}");
        req.Content = new StreamContent(fs);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        req.Headers.Add("X-Content-SHA256", sha256);

        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
    }

    public async Task DeleteFileAsync(Guid? storageNodeId, string path, CancellationToken ct = default)
    {
        if (!storageNodeId.HasValue)
        {
            if (File.Exists(path))
                File.Delete(path);
            return;
        }

        var node = await registry.ResolveNodeAsync(storageNodeId.Value, ct);
        if (node is null) return;

        using var req = CreateRequest(HttpMethod.Delete, node, $"/api/v1/storage/file?path={Uri.EscapeDataString(path)}");
        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode && resp.StatusCode != System.Net.HttpStatusCode.NotFound)
            resp.EnsureSuccessStatusCode();
    }

    public async Task ProxyFileStreamAsync(
        Guid nodeId,
        string path,
        HttpContext httpContext,
        string contentType,
        CancellationToken ct = default)
    {
        var node = await RequireNodeAsync(nodeId, ct);
        using var req = CreateRequest(HttpMethod.Get, node, $"/api/v1/storage/file?path={Uri.EscapeDataString(path)}");

        if (httpContext.Request.Headers.TryGetValue("Range", out var rangeHeader) && !string.IsNullOrWhiteSpace(rangeHeader))
            req.Headers.TryAddWithoutValidation("Range", (IEnumerable<string>)rangeHeader);

        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        httpContext.Response.StatusCode = (int)resp.StatusCode;

        if (!resp.IsSuccessStatusCode)
            return;

        httpContext.Response.ContentType = resp.Content.Headers.ContentType?.ToString() ?? contentType;
        if (resp.Content.Headers.ContentLength.HasValue)
            httpContext.Response.ContentLength = resp.Content.Headers.ContentLength.Value;
        if (resp.Content.Headers.ContentRange is not null)
            httpContext.Response.Headers.ContentRange = resp.Content.Headers.ContentRange.ToString();
        if (resp.Headers.AcceptRanges.Count > 0)
            httpContext.Response.Headers.AcceptRanges = string.Join(", ", resp.Headers.AcceptRanges);

        await resp.Content.CopyToAsync(httpContext.Response.Body, ct);
    }

    private async Task<ResolvedStorageNode> RequireNodeAsync(Guid nodeId, CancellationToken ct) =>
        await registry.ResolveNodeAsync(nodeId, ct)
        ?? throw new InvalidOperationException($"Storage node {nodeId} was not found.");

    private static HttpRequestMessage CreateRequest(HttpMethod method, ResolvedStorageNode node, string relativeUrl)
    {
        var req = new HttpRequestMessage(method, $"{node.BaseUrl}{relativeUrl}");
        req.Headers.Add("X-Storage-Key", node.ApiKey);
        return req;
    }

    private sealed record ExistsResponse(bool Exists, long SizeBytes);
    private sealed record DashboardStatusLite(string? ManagedOutputDir);
}
