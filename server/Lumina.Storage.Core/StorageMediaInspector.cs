using System.Globalization;
using System.Text.Json;

namespace Lumina.Storage.Core;

public static class StorageMediaInspector
{
    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".m4v", ".ts", ".wmv"
    };

    public static List<StorageFileEntryDto> EnumerateVideoFiles(string rootPath)
    {
        if (!Directory.Exists(rootPath))
            return [];

        var normalizedRoot = StoragePathGuard.NormalizePath(rootPath);
        return Directory.EnumerateFiles(normalizedRoot, "*.*", SearchOption.AllDirectories)
            .Where(f => VideoExtensions.Contains(Path.GetExtension(f)))
            .OrderBy(f => Path.GetDirectoryName(f), NaturalComparer.Instance)
            .ThenBy(f => Path.GetFileName(f), NaturalComparer.Instance)
            .Select(f =>
            {
                var fi = new FileInfo(f);
                return new StorageFileEntryDto(
                    RelativePath: Path.GetRelativePath(normalizedRoot, f),
                    FullPath: f,
                    SizeBytes: fi.Exists ? fi.Length : 0,
                    LastWriteUtc: fi.Exists ? fi.LastWriteTimeUtc : DateTime.UtcNow);
            })
            .ToList();
    }

    public static List<StorageBrowseEntryDto> GetQuickShortcuts()
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        List<StorageBrowseEntryDto> result = [];

        void TryAdd(string label, string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate)) return;
            try
            {
                var norm = StoragePathGuard.NormalizePath(candidate);
                if (seen.Add(norm))
                    result.Add(new StorageBrowseEntryDto(label, norm));
            }
            catch { }
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        TryAdd("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        if (!string.IsNullOrWhiteSpace(userProfile))
            TryAdd("Downloads", Path.Combine(userProfile, "Downloads"));
        TryAdd("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        TryAdd("Home", userProfile);

        return result;
    }

    public static StorageBrowseResponseDto BrowseDirectory(
        string? path,
        IReadOnlyList<StorageShareRootDto>? allowedRoots)
    {
        List<StorageBrowseEntryDto> shortcuts = allowedRoots is not null
            ? allowedRoots
                .Where(r => Directory.Exists(r.Path))
                .Select(r => new StorageBrowseEntryDto(
                    r.Name,
                    StoragePathGuard.NormalizePath(r.Path),
                    FreeBytes: r.FreeBytes,
                    TotalBytes: r.TotalBytes))
                .ToList()
            : GetQuickShortcuts();

        if (string.IsNullOrWhiteSpace(path))
        {
            if (allowedRoots is { Count: > 0 })
            {
                var roots = allowedRoots
                    .Where(r => Directory.Exists(r.Path))
                    .Select(r => new StorageBrowseEntryDto(
                        $"{r.Name} ({r.Path})",
                        StoragePathGuard.NormalizePath(r.Path),
                        FreeBytes: r.FreeBytes,
                        TotalBytes: r.TotalBytes))
                    .ToList();
                return new StorageBrowseResponseDto(null, null, roots, shortcuts);
            }

            if (allowedRoots is not null)
            {
                return new StorageBrowseResponseDto(null, null, [], shortcuts);
            }

            var drives = DriveInfo.GetDrives()
                .Where(d => d.IsReady)
                .Select(d =>
                {
                    long? free = null, total = null;
                    try { free = d.AvailableFreeSpace; total = d.TotalSize; } catch { }
                    return new StorageBrowseEntryDto(
                        string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name : $"{d.Name} ({d.VolumeLabel})",
                        d.RootDirectory.FullName,
                        IsDrive: true,
                        FreeBytes: free,
                        TotalBytes: total);
                })
                .ToList();
            return new StorageBrowseResponseDto(null, null, drives, shortcuts);
        }

        var normalized = StoragePathGuard.NormalizePath(path);
        if (allowedRoots is not null && !allowedRoots.Any(r => StoragePathGuard.IsWithinDirectory(normalized, r.Path)))
            throw new UnauthorizedAccessException("Requested browse path is outside configured Storage Share Roots.");

        if (!Directory.Exists(normalized))
            throw new DirectoryNotFoundException($"Directory does not exist: {normalized}");

        var rawDirs = new List<string>();
        try
        {
            foreach (var d in Directory.GetDirectories(normalized).Order(NaturalComparer.Instance))
            {
                var name = Path.GetFileName(d);
                if (string.IsNullOrEmpty(name) || name.StartsWith('$') || name.StartsWith('.')) continue;
                rawDirs.Add(d);
            }
        }
        catch { }

        bool peekChildVideos = rawDirs.Count <= 40;
        var dirs = new List<StorageBrowseEntryDto>(rawDirs.Count);
        foreach (var d in rawDirs)
        {
            int? childVidCount = null;
            if (peekChildVideos)
            {
                try
                {
                    int seenEntries = 0, vids = 0;
                    foreach (var f in Directory.EnumerateFiles(d))
                    {
                        if (++seenEntries > 200) break;
                        if (VideoExtensions.Contains(Path.GetExtension(f))) vids++;
                    }
                    childVidCount = vids;
                }
                catch { }
            }
            dirs.Add(new StorageBrowseEntryDto(Path.GetFileName(d), d, VideoCount: childVidCount));
        }

        int currentVideoCount = 0;
        var sampleVideos = new List<string>(4);
        try
        {
            foreach (var f in Directory.EnumerateFiles(normalized).Order(NaturalComparer.Instance))
            {
                if (!VideoExtensions.Contains(Path.GetExtension(f))) continue;
                currentVideoCount++;
                if (sampleVideos.Count < 4)
                    sampleVideos.Add(Path.GetFileName(f));
            }
        }
        catch { }

        string? parentPath = Directory.GetParent(normalized)?.FullName;
        if (allowedRoots is not null)
        {
            var isExactRoot = allowedRoots.Any(r => string.Equals(
                StoragePathGuard.NormalizePath(r.Path),
                normalized,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            if (isExactRoot)
                parentPath = null;
        }

        return new StorageBrowseResponseDto(normalized, parentPath, dirs, shortcuts, currentVideoCount, sampleVideos);
    }

    public static StorageBrowseEntryDto CreateSubdirectory(
        string parentPath,
        string folderName,
        IReadOnlyList<StorageShareRootDto>? allowedRoots,
        string? managedOutputDir)
    {
        if (string.IsNullOrWhiteSpace(parentPath))
            throw new ArgumentException("Open a folder before creating a subfolder.", nameof(parentPath));
        if (string.IsNullOrWhiteSpace(folderName))
            throw new ArgumentException("Folder name is required.", nameof(folderName));

        var trimmed = folderName.Trim();
        var invalidChars = Path.GetInvalidFileNameChars();
        if (trimmed is "." or ".." ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\') ||
            trimmed.Contains(':') ||
            trimmed.IndexOfAny(invalidChars) >= 0)
        {
            throw new ArgumentException("Folder name contains invalid characters.", nameof(folderName));
        }

        var normalizedParent = StoragePathGuard.NormalizePath(parentPath);
        if (!Directory.Exists(normalizedParent))
            throw new DirectoryNotFoundException($"Parent directory does not exist: {normalizedParent}");

        var targetPath = StoragePathGuard.CombineSafeChildPath(normalizedParent, trimmed);
        if (allowedRoots is not null && !StoragePathGuard.IsAllowedWritePath(targetPath, allowedRoots, managedOutputDir))
            throw new UnauthorizedAccessException("Cannot create folder outside writable Storage Share Roots.");

        Directory.CreateDirectory(targetPath);
        return new StorageBrowseEntryDto(trimmed, targetPath, VideoCount: 0);
    }

    public static List<StorageDriveDto> ProbeDrives()
    {
        List<StorageDriveDto> list = [];
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.TotalSize <= 0) continue;
                list.Add(new StorageDriveDto(
                    Name: d.Name,
                    Label: string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.DriveType.ToString() : d.VolumeLabel,
                    RootPath: d.RootDirectory.FullName,
                    FreeBytes: d.AvailableFreeSpace,
                    TotalBytes: d.TotalSize));
            }
            catch { }
        }
        return list;
    }

    public static (long? FreeBytes, long? TotalBytes) TryGetDriveSpace(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return (null, null);
            var di = new DriveInfo(root);
            return di.IsReady ? (di.AvailableFreeSpace, di.TotalSize) : (null, null);
        }
        catch
        {
            return (null, null);
        }
    }

    public static async Task<StorageProbeResultDto> ProbeFileAsync(
        string ffprobePath,
        string filePath,
        CancellationToken ct = default)
    {
        var fileInfo = new FileInfo(filePath);
        var fileSize = fileInfo.Exists ? fileInfo.Length : 0;

        var args = $"-v quiet -print_format json -show_format -show_streams -show_chapters \"{filePath}\"";
        var res = await StorageProcessRunner.RunCaptureAsync(ffprobePath, args, TimeSpan.FromSeconds(30), ct);
        if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
        {
            return new StorageProbeResultDto(0, 0, 0, 24.0, "unknown", "unknown", 0, fileSize, DiscoverExternalSubtitles(filePath, 0), [], []);
        }

        using var doc = JsonDocument.Parse(res.StdOut);
        var root = doc.RootElement;

        double duration = 0;
        long bitrate = 0;
        if (root.TryGetProperty("format", out var format))
        {
            if (format.TryGetProperty("duration", out var durProp) &&
                double.TryParse(durProp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                duration = d;
            if (format.TryGetProperty("bit_rate", out var brProp) &&
                long.TryParse(brProp.GetString(), out var b))
                bitrate = b;
        }

        int width = 0, height = 0;
        double fps = 24.0;
        string videoCodec = string.Empty;
        string audioCodec = string.Empty;
        var subtitles = new List<StorageProbeSubtitleDto>();
        var audioTracks = new List<StorageProbeAudioDto>();
        int subIndex = 0;
        int audioIndex = 0;

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in streams.EnumerateArray())
            {
                var codecType = s.TryGetProperty("codec_type", out var ctProp) ? ctProp.GetString() : null;
                var codecName = s.TryGetProperty("codec_name", out var cnProp) ? cnProp.GetString() ?? "" : "";

                if (codecType == "video" && width == 0)
                {
                    width = s.TryGetProperty("width", out var wProp) ? wProp.GetInt32() : 0;
                    height = s.TryGetProperty("height", out var hProp) ? hProp.GetInt32() : 0;
                    videoCodec = codecName;
                    var rateStr = s.TryGetProperty("r_frame_rate", out var rfr) ? rfr.GetString() : null;
                    fps = ParseFrameRate(rateStr);
                }
                else if (codecType == "audio")
                {
                    if (string.IsNullOrEmpty(audioCodec)) audioCodec = codecName;
                    var lang = GetTag(s, "language") ?? "und";
                    var title = GetTag(s, "title") ?? $"Audio {audioIndex + 1} ({lang})";
                    var channels = s.TryGetProperty("channels", out var chProp) ? chProp.GetInt32() : 2;
                    audioTracks.Add(new StorageProbeAudioDto(audioIndex, lang, title, codecName, channels));
                    audioIndex++;
                }
                else if (codecType == "subtitle")
                {
                    if (codecName is "hdmv_pgs_subtitle" or "dvd_subtitle")
                    {
                        subIndex++;
                        continue;
                    }
                    var lang = GetTag(s, "language") ?? "und";
                    var title = GetTag(s, "title") ?? $"Subtitle {subIndex + 1} ({lang})";
                    subtitles.Add(new StorageProbeSubtitleDto(subIndex, lang, title, codecName, false, null));
                    subIndex++;
                }
            }
        }

        subtitles.AddRange(DiscoverExternalSubtitles(filePath, subIndex));

        var chapters = new List<StorageProbeChapterDto>();
        if (root.TryGetProperty("chapters", out var chPropArr) && chPropArr.ValueKind == JsonValueKind.Array)
        {
            int chIdx = 1;
            foreach (var ch in chPropArr.EnumerateArray())
            {
                double start = 0, end = 0;
                if (ch.TryGetProperty("start_time", out var stProp))
                    double.TryParse(stProp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out start);
                if (ch.TryGetProperty("end_time", out var etProp))
                    double.TryParse(etProp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out end);
                var title = GetTag(ch, "title") ?? $"Chapter {chIdx}";
                chapters.Add(new StorageProbeChapterDto(title, Math.Round(start, 2), Math.Round(end, 2)));
                chIdx++;
            }
        }

        return new StorageProbeResultDto(duration, width, height, fps, videoCodec, audioCodec, bitrate, fileSize, subtitles, audioTracks, chapters);
    }

    public static async Task<byte[]?> ExtractFrameBytesAsync(
        string ffmpegPath,
        string videoPath,
        double timestampSeconds,
        int width = 800,
        CancellationToken ct = default)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"lumina_frame_{Guid.NewGuid():N}.jpg");
        try
        {
            var seekStr = Math.Max(0, timestampSeconds).ToString("F2", CultureInfo.InvariantCulture);
            var args = $"-y -ss {seekStr} -i \"{videoPath}\" -vframes 1 -vf \"scale={width}:-2\" -q:v 2 \"{tempFile}\"";
            var res = await StorageProcessRunner.RunCaptureAsync(ffmpegPath, args, TimeSpan.FromSeconds(25), ct);
            if (res.ExitCode == 0 && File.Exists(tempFile))
                return await File.ReadAllBytesAsync(tempFile, ct);
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    public static async Task<byte[]?> GenerateThumbnailBytesAsync(
        string ffmpegPath,
        string videoPath,
        double durationSeconds,
        CancellationToken ct = default)
    {
        var seek = durationSeconds > 10 ? Math.Min(durationSeconds * 0.15, 300) : Math.Max(0, durationSeconds * 0.25);
        return await ExtractFrameBytesAsync(ffmpegPath, videoPath, seek, width: 640, ct);
    }

    public static async Task<string?> ExtractSubtitleVttAsync(
        string ffmpegPath,
        string videoPath,
        int trackIndex,
        bool isExternal,
        string? externalPath,
        CancellationToken ct = default)
    {
        if (isExternal && !string.IsNullOrWhiteSpace(externalPath) && File.Exists(externalPath))
        {
            if (externalPath.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase))
                return await File.ReadAllTextAsync(externalPath, ct);

            var extRes = await StorageProcessRunner.RunCaptureAsync(
                ffmpegPath,
                $"-i \"{externalPath}\" -f webvtt pipe:1",
                TimeSpan.FromSeconds(20),
                ct);
            return extRes.ExitCode == 0 ? extRes.StdOut : null;
        }

        var embedded = await StorageProcessRunner.RunCaptureAsync(
            ffmpegPath,
            $"-i \"{videoPath}\" -map 0:s:{trackIndex} -f webvtt pipe:1",
            TimeSpan.FromSeconds(30),
            ct);
        return embedded.ExitCode == 0 ? embedded.StdOut : null;
    }

    public static async Task<byte[]?> GenerateStoryboardJpegBytesAsync(
        string ffmpegPath,
        string videoPath,
        double durationSeconds,
        int cols = 10,
        int rows = 10,
        int tileW = 160,
        int tileH = 90,
        CancellationToken ct = default)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"lumina_sb_{Guid.NewGuid():N}.jpg");
        try
        {
            var interval = Math.Max(1.0, Math.Max(10.0, durationSeconds) / (cols * rows));
            var fpsVal = (1.0 / interval).ToString("F5", CultureInfo.InvariantCulture);
            var args = $"-y -skip_frame nokey -i \"{videoPath}\" -vf \"fps={fpsVal},scale={tileW}:{tileH}:force_original_aspect_ratio=decrease,pad={tileW}:{tileH}:(ow-iw)/2:(oh-ih)/2,tile={cols}x{rows}\" -vsync vfr -frames:v 1 -q:v 5 \"{tempFile}\"";
            var res = await StorageProcessRunner.RunCaptureAsync(ffmpegPath, args, TimeSpan.FromSeconds(45), ct);
            if (res.ExitCode == 0 && File.Exists(tempFile))
                return await File.ReadAllBytesAsync(tempFile, ct);
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    public static List<StorageProbeSubtitleDto> DiscoverExternalSubtitles(string videoPath, int startIndex)
    {
        var result = new List<StorageProbeSubtitleDto>();
        var dir = Path.GetDirectoryName(videoPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return result;

        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        var idx = startIndex;
        foreach (var ext in new[] { "*.srt", "*.vtt" })
        {
            foreach (var subFile in Directory.GetFiles(dir, $"{baseName}*{ext.TrimStart('*')}"))
            {
                var subName = Path.GetFileNameWithoutExtension(subFile);
                var suffix = subName.Length > baseName.Length ? subName[baseName.Length..].Trim('.', '_', '-', ' ') : "default";
                result.Add(new StorageProbeSubtitleDto(
                    idx++,
                    string.IsNullOrWhiteSpace(suffix) ? "und" : suffix,
                    $"External ({(string.IsNullOrWhiteSpace(suffix) ? "Default" : suffix)})",
                    Path.GetExtension(subFile).TrimStart('.'),
                    true,
                    subFile));
            }
        }
        return result;
    }

    private static string? GetTag(JsonElement stream, string tagName)
    {
        if (stream.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in tags.EnumerateObject())
            {
                if (prop.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase))
                    return prop.Value.GetString();
            }
        }
        return null;
    }

    private static double ParseFrameRate(string? rate)
    {
        if (string.IsNullOrWhiteSpace(rate)) return 24.0;
        var parts = rate.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) &&
            den > 0)
        {
            var val = num / den;
            return val is > 1 and < 240 ? val : 24.0;
        }
        return double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out var single) && single > 1 ? single : 24.0;
    }

    private sealed class NaturalComparer : IComparer<string?>
    {
        public static readonly NaturalComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            int ix = 0, iy = 0;
            while (ix < x.Length && iy < y.Length)
            {
                if (char.IsDigit(x[ix]) && char.IsDigit(y[iy]))
                {
                    int nxStart = ix, nyStart = iy;
                    while (ix < x.Length && char.IsDigit(x[ix])) ix++;
                    while (iy < y.Length && char.IsDigit(y[iy])) iy++;

                    var sx = x[nxStart..ix].TrimStart('0');
                    var sy = y[nyStart..iy].TrimStart('0');

                    int lenCmp = sx.Length.CompareTo(sy.Length);
                    if (lenCmp != 0) return lenCmp;

                    int numCmp = string.CompareOrdinal(sx, sy);
                    if (numCmp != 0) return numCmp;
                }
                else
                {
                    int charCmp = char.ToUpperInvariant(x[ix]).CompareTo(char.ToUpperInvariant(y[iy]));
                    if (charCmp != 0) return charCmp;
                    ix++;
                    iy++;
                }
            }
            return (x.Length - ix).CompareTo(y.Length - iy);
        }
    }
}
