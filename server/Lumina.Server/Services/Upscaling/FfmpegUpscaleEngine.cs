using System.Diagnostics;
using System.Globalization;
using Lumina.Server.Models;

namespace Lumina.Server.Services.Upscaling;

public class FfmpegUpscaleEngine : IUpscaleEngine
{
    private readonly SettingsService _settings;

    public UpscaleEngineType EngineType => UpscaleEngineType.FfmpegNvenc;

    public FfmpegUpscaleEngine(SettingsService settings)
    {
        _settings = settings;
    }

    public async Task<UpscaleResult> UpscaleAsync(
        UpscaleRequest request,
        IProgress<UpscaleProgressUpdate> progress,
        CancellationToken ct)
    {
        var cfg = await _settings.GetSettingsAsync();
        var tools = await _settings.GetToolStatusAsync();
        var useNvenc = tools.NvencAvailable && !string.Equals(cfg.HardwareAccelMode, "cpu", StringComparison.OrdinalIgnoreCase);

        Directory.CreateDirectory(Path.GetDirectoryName(request.OutputFilePath)!);

        var targetH = request.Preset.TargetHeight ?? Math.Max(1080, request.SourceHeight * 2);
        var filters = new List<string>
        {
            $"scale=-2:{targetH}:flags=lanczos"
        };
        if (request.Preset.ApplyDenoise)
            filters.Add("hqdn3d=1.5:1.5:6:6");
        filters.Add("unsharp=5:5:0.8:3:3:0.4");

        var vf = string.Join(",", filters);
        var encoderArgs = useNvenc
            ? "-c:v h264_nvenc -preset p5 -rc vbr -cq 19 -b:v 0"
            : "-c:v libx264 -preset medium -crf 19";

        var args = $"-y -i \"{request.SourceFilePath}\" " +
                   $"-map 0:v:0 -map 0:a? " +
                   $"-vf \"{vf}\" {encoderArgs} -pix_fmt yuv420p " +
                   $"-c:a copy -movflags +faststart " +
                   $"-progress pipe:1 -nostats \"{request.OutputFilePath}\"";

        var sw = Stopwatch.StartNew();
        double currentFps = 0;
        var stderrLines = new List<string>();

        progress.Report(new UpscaleProgressUpdate(1, useNvenc ? "Encoding with RTX NVENC..." : "Encoding with CPU (x264)...", 0, null));

        var exitCode = await ProcessRunner.RunStreamingAsync(
            cfg.FfmpegPath,
            args,
            onStdOut: line =>
            {
                if (line.StartsWith("fps=", StringComparison.OrdinalIgnoreCase))
                {
                    double.TryParse(line[4..], NumberStyles.Float, CultureInfo.InvariantCulture, out currentFps);
                }
                else if (line.StartsWith("out_time_us=", StringComparison.OrdinalIgnoreCase) && request.DurationSeconds > 0)
                {
                    if (long.TryParse(line[12..], out var us))
                    {
                        var sec = us / 1_000_000.0;
                        var pct = Math.Clamp((sec / request.DurationSeconds) * 100.0, 0, 99.5);
                        double? eta = pct > 1 ? sw.Elapsed.TotalSeconds * (100.0 - pct) / pct : null;
                        progress.Report(new UpscaleProgressUpdate(
                            Math.Round(pct, 1),
                            useNvenc ? "Upscaling (FFmpeg NVENC)" : "Upscaling (FFmpeg CPU)",
                            Math.Round(currentFps, 1),
                            eta.HasValue ? Math.Round(eta.Value, 0) : null));
                    }
                }
            },
            onStdErr: line =>
            {
                if (stderrLines.Count < 40) stderrLines.Add(line);
            },
            cancellationToken: ct);

        if (exitCode != 0 || !File.Exists(request.OutputFilePath))
        {
            throw new InvalidOperationException($"FFmpeg upscale failed (exit {exitCode}): {string.Join(" | ", stderrLines.TakeLast(5))}");
        }

        progress.Report(new UpscaleProgressUpdate(100, "Completed", currentFps, 0));
        return new UpscaleResult(request.OutputFilePath);
    }
}
