using System.Globalization;
using System.Text.Json;
using Lumina.Server.DTOs;

namespace Lumina.Server.Services;

public record ProbeResult(
    double DurationSeconds,
    int Width,
    int Height,
    double FrameRate,
    string VideoCodec,
    string AudioCodec,
    long Bitrate,
    long FileSizeBytes,
    List<SubtitleTrackDto> Subtitles,
    List<AudioTrackDto> AudioTracks,
    List<ChapterDto> Chapters);

public class FfprobeService
{
    private readonly SettingsService _settings;
    private readonly ILogger<FfprobeService> _logger;

    public FfprobeService(SettingsService settings, ILogger<FfprobeService> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public async Task<ProbeResult> ProbeAsync(string filePath, CancellationToken ct = default)
    {
        var cfg = await _settings.GetSettingsAsync();
        var fileInfo = new FileInfo(filePath);
        var fileSize = fileInfo.Exists ? fileInfo.Length : 0;

        var args = $"-v quiet -print_format json -show_format -show_streams -show_chapters \"{filePath}\"";
        var res = await ProcessRunner.RunCaptureAsync(cfg.FfprobePath, args, TimeSpan.FromSeconds(30), cancellationToken: ct);
        if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
        {
            _logger.LogWarning("ffprobe failed for {File}: {Err}", filePath, res.StdErr);
            return new ProbeResult(0, 0, 0, 24.0, "unknown", "unknown", 0, fileSize, DiscoverExternalSubtitles(filePath, 0), [], []);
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
        var subtitles = new List<SubtitleTrackDto>();
        var audioTracks = new List<AudioTrackDto>();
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
                    audioTracks.Add(new AudioTrackDto(audioIndex, lang, title, codecName, channels));
                    audioIndex++;
                }
                else if (codecType == "subtitle")
                {
                    // Skip bitmap subtitle codecs that cannot be converted cleanly to WebVTT
                    if (codecName is "hdmv_pgs_subtitle" or "dvd_subtitle")
                    {
                        subIndex++;
                        continue;
                    }
                    var lang = GetTag(s, "language") ?? "und";
                    var title = GetTag(s, "title") ?? $"Subtitle {subIndex + 1} ({lang})";
                    subtitles.Add(new SubtitleTrackDto(subIndex, lang, title, codecName, false, null));
                    subIndex++;
                }
            }
        }

        // Add external sidecar .srt / .vtt files
        subtitles.AddRange(DiscoverExternalSubtitles(filePath, subIndex));

        var chapters = new List<ChapterDto>();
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
                chapters.Add(new ChapterDto(title, Math.Round(start, 2), Math.Round(end, 2)));
                chIdx++;
            }
        }

        return new ProbeResult(duration, width, height, fps, videoCodec, audioCodec, bitrate, fileSize, subtitles, audioTracks, chapters);
    }

    public async Task<string?> ExtractFrameAtTimestampAsync(string videoPath, double timestampSeconds, string outputPath, int width = 800, CancellationToken ct = default)
    {
        try
        {
            var cfg = await _settings.GetSettingsAsync();
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            var seekStr = Math.Max(0, timestampSeconds).ToString("F2", CultureInfo.InvariantCulture);
            var args = $"-y -ss {seekStr} -i \"{videoPath}\" -vframes 1 -vf \"scale={width}:-2\" -q:v 2 \"{outputPath}\"";
            var res = await ProcessRunner.RunCaptureAsync(cfg.FfmpegPath, args, TimeSpan.FromSeconds(25), cancellationToken: ct);
            return res.ExitCode == 0 && File.Exists(outputPath) ? outputPath : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Frame extraction failed for {Path}", videoPath);
            return null;
        }
    }

    public async Task<string?> GenerateThumbnailAsync(string videoPath, double durationSeconds, string outputPath, CancellationToken ct = default)
    {
        try
        {
            var cfg = await _settings.GetSettingsAsync();
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            var seek = durationSeconds > 10 ? Math.Min(durationSeconds * 0.15, 300) : Math.Max(0, durationSeconds * 0.25);
            var seekStr = seek.ToString("F2", CultureInfo.InvariantCulture);
            var args = $"-y -ss {seekStr} -i \"{videoPath}\" -vframes 1 -vf \"scale=640:-2\" -q:v 3 \"{outputPath}\"";
            var res = await ProcessRunner.RunCaptureAsync(cfg.FfmpegPath, args, TimeSpan.FromSeconds(30), cancellationToken: ct);
            return res.ExitCode == 0 && File.Exists(outputPath) ? outputPath : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Thumbnail generation failed for {Path}", videoPath);
            return null;
        }
    }

    private static List<SubtitleTrackDto> DiscoverExternalSubtitles(string videoPath, int startIndex)
    {
        var result = new List<SubtitleTrackDto>();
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
                result.Add(new SubtitleTrackDto(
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
}
