using System.Diagnostics;
using System.Globalization;
using System.Text;
using Lumina.Server.Models;

namespace Lumina.Server.Services.Upscaling;

/// <summary>
/// Disk-safe chunked AI upscaling pipeline using realesrgan-ncnn-vulkan (GPU Vulkan) + FFmpeg NVENC.
/// Processes video in configurable chunks (default 20s) so raw frame storage stays small even for full movies.
/// </summary>
public class RealEsrganUpscaleEngine : IUpscaleEngine
{
    private readonly SettingsService _settings;

    public UpscaleEngineType EngineType => UpscaleEngineType.RealEsrganVulkan;

    public RealEsrganUpscaleEngine(SettingsService settings)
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
        if (!tools.RealEsrganAvailable)
            throw new InvalidOperationException("Real-ESRGAN NCNN Vulkan is not installed or has no models. Run scripts/setup-tools.ps1 or configure its path in Settings.");

        var useNvenc = tools.NvencAvailable && !string.Equals(cfg.HardwareAccelMode, "cpu", StringComparison.OrdinalIgnoreCase);
        var modelName = request.Preset.ModelName ?? "realesr-animevideov3";
        var scale = request.Preset.ScaleFactor ?? 2;
        var chunkSeconds = Math.Max(5, cfg.AiChunkSeconds);
        var duration = Math.Max(1.0, request.DurationSeconds);
        var totalChunks = Math.Max(1, (int)Math.Ceiling(duration / chunkSeconds));
        var fps = request.FrameRate is > 1 and < 240 ? request.FrameRate : 24.0;
        var fpsStr = fps.ToString("F3", CultureInfo.InvariantCulture);

        // realesrgan-x4plus only natively outputs 4x; cap final encoded output at 2160p (4K) so 1080p x 4x never exceeds h264_nvenc's 4096px limit
        var nativeScale = modelName.Contains("x4plus", StringComparison.OrdinalIgnoreCase) ? 4 : scale;
        var desiredHeight = request.SourceHeight > 0 ? Math.Min(2160, request.SourceHeight * scale) : 2160;
        var nativeOutHeight = request.SourceHeight > 0 ? request.SourceHeight * nativeScale : 0;
        var postScaleHeight = (nativeOutHeight > desiredHeight || nativeScale != scale)
            ? desiredHeight
            : (int?)null;

        var workDir = Path.Combine(Path.GetDirectoryName(request.OutputFilePath)!, $"_work_{request.JobId:N}");
        var chunksDir = Path.Combine(workDir, "chunks");
        Directory.CreateDirectory(chunksDir);

        var sw = Stopwatch.StartNew();
        long totalFramesProcessed = 0;

        try
        {
            var chunkFiles = new List<string>();
            var esrganDir = Path.GetDirectoryName(cfg.RealEsrganPath)!;
            var modelsDir = Path.Combine(esrganDir, "models");

            for (int i = 0; i < totalChunks; i++)
            {
                ct.ThrowIfCancellationRequested();

                var startSec = i * chunkSeconds;
                var segDur = Math.Min(chunkSeconds, duration - startSec);
                if (segDur <= 0.05) break;

                var inDir = Path.Combine(workDir, $"in_{i}");
                var outDir = Path.Combine(workDir, $"out_{i}");
                Directory.CreateDirectory(inDir);
                Directory.CreateDirectory(outDir);

                var chunkBasePct = (i / (double)totalChunks) * 94.0;
                var chunkSpanPct = 94.0 / totalChunks;

                // 1. Extract chunk frames
                progress.Report(new UpscaleProgressUpdate(
                    Math.Round(chunkBasePct, 1),
                    $"Chunk {i + 1}/{totalChunks}: Extracting frames...",
                    totalFramesProcessed / Math.Max(0.1, sw.Elapsed.TotalSeconds),
                    EstimateEta(sw, chunkBasePct)));

                var extractArgs = $"-y -ss {startSec.ToString("F3", CultureInfo.InvariantCulture)} " +
                                  $"-t {segDur.ToString("F3", CultureInfo.InvariantCulture)} " +
                                  $"-i \"{request.SourceFilePath}\" -q:v 2 \"{Path.Combine(inDir, "frame_%06d.jpg")}\"";

                var extRes = await ProcessRunner.RunCaptureAsync(cfg.FfmpegPath, extractArgs, cancellationToken: ct);
                if (extRes.ExitCode != 0)
                    throw new InvalidOperationException($"Frame extraction failed on chunk {i + 1}: {extRes.StdErr}");

                var extractedFrames = Directory.GetFiles(inDir, "*.jpg").Length;
                if (extractedFrames == 0)
                {
                    TryDeleteDir(inDir);
                    TryDeleteDir(outDir);
                    continue;
                }

                // 2. Run Real-ESRGAN NCNN Vulkan on RTX GPU
                progress.Report(new UpscaleProgressUpdate(
                    Math.Round(chunkBasePct + chunkSpanPct * 0.15, 1),
                    $"Chunk {i + 1}/{totalChunks}: AI Upscaling {extractedFrames} frames ({modelName})...",
                    totalFramesProcessed / Math.Max(0.1, sw.Elapsed.TotalSeconds),
                    EstimateEta(sw, chunkBasePct + chunkSpanPct * 0.15)));

                var esrganArgs = $"-i \"{inDir}\" -o \"{outDir}\" -n {modelName} -s {nativeScale} -m \"{modelsDir}\" -f jpg -t 400 -j 2:4:2";
                var esrganErr = new List<string>();
                var esrganCode = await ProcessRunner.RunStreamingAsync(
                    cfg.RealEsrganPath,
                    esrganArgs,
                    onStdErr: line => { if (esrganErr.Count < 30) esrganErr.Add(line); },
                    workingDirectory: esrganDir,
                    cancellationToken: ct);

                if (esrganCode != 0 || Directory.GetFiles(outDir, "*.jpg").Length == 0)
                    throw new InvalidOperationException($"Real-ESRGAN failed on chunk {i + 1} (exit {esrganCode}): {string.Join(" | ", esrganErr.TakeLast(5))}");

                totalFramesProcessed += extractedFrames;

                // 3. Re-encode upscaled frames to MP4 chunk
                progress.Report(new UpscaleProgressUpdate(
                    Math.Round(chunkBasePct + chunkSpanPct * 0.80, 1),
                    $"Chunk {i + 1}/{totalChunks}: Encoding {(useNvenc ? "NVENC" : "x264")}...",
                    Math.Round(totalFramesProcessed / Math.Max(0.1, sw.Elapsed.TotalSeconds), 1),
                    EstimateEta(sw, chunkBasePct + chunkSpanPct * 0.80)));

                var chunkMp4 = Path.Combine(chunksDir, $"chunk_{i:D5}.mp4");
                var vfArg = postScaleHeight.HasValue
                    ? $"-vf \"scale=-2:'min({postScaleHeight.Value},2160)':flags=lanczos,scale=trunc(iw/2)*2:trunc(ih/2)*2\""
                    : "-vf \"scale='min(iw,3840)':'min(ih,2160)':force_original_aspect_ratio=decrease,scale=trunc(iw/2)*2:trunc(ih/2)*2\"";
                var encArgs = useNvenc
                    ? "-c:v h264_nvenc -preset p5 -rc vbr -cq 18 -b:v 0"
                    : "-c:v libx264 -preset medium -crf 18";

                var encodeArgs = $"-y -framerate {fpsStr} -i \"{Path.Combine(outDir, "frame_%06d.jpg")}\" " +
                                 $"{vfArg} {encArgs} -pix_fmt yuv420p \"{chunkMp4}\"";

                var encRes = await ProcessRunner.RunCaptureAsync(cfg.FfmpegPath, encodeArgs, cancellationToken: ct);
                if (encRes.ExitCode != 0 || !File.Exists(chunkMp4))
                    throw new InvalidOperationException($"Chunk {i + 1} encode failed: {encRes.StdErr}");

                chunkFiles.Add(chunkMp4);

                // Clean up raw frames immediately to keep disk usage tiny
                TryDeleteDir(inDir);
                TryDeleteDir(outDir);
            }

            if (chunkFiles.Count == 0)
                throw new InvalidOperationException("No video frames were extracted from source file.");

            // 4. Concatenate chunks and remux original audio tracks losslessly
            progress.Report(new UpscaleProgressUpdate(
                96.0,
                "Muxing final video with original audio...",
                Math.Round(totalFramesProcessed / Math.Max(0.1, sw.Elapsed.TotalSeconds), 1),
                3));

            var concatListPath = Path.Combine(workDir, "concat.txt");
            var sb = new StringBuilder();
            foreach (var cf in chunkFiles)
                sb.AppendLine($"file '{cf.Replace("'", "'\\''")}'");
            await File.WriteAllTextAsync(concatListPath, sb.ToString(), ct);

            Directory.CreateDirectory(Path.GetDirectoryName(request.OutputFilePath)!);
            var muxArgs = $"-y -f concat -safe 0 -i \"{concatListPath}\" -i \"{request.SourceFilePath}\" " +
                          $"-map 0:v:0 -map 1:a? -c:v copy -c:a copy -movflags +faststart -shortest \"{request.OutputFilePath}\"";

            var muxRes = await ProcessRunner.RunCaptureAsync(cfg.FfmpegPath, muxArgs, cancellationToken: ct);
            if (muxRes.ExitCode != 0 || !File.Exists(request.OutputFilePath))
                throw new InvalidOperationException($"Final mux failed: {muxRes.StdErr}");

            progress.Report(new UpscaleProgressUpdate(100, "Completed", Math.Round(totalFramesProcessed / Math.Max(0.1, sw.Elapsed.TotalSeconds), 1), 0));
            return new UpscaleResult(request.OutputFilePath);
        }
        finally
        {
            TryDeleteDir(workDir);
        }
    }

    private static double? EstimateEta(Stopwatch sw, double pct)
    {
        if (pct < 2) return null;
        return Math.Round(sw.Elapsed.TotalSeconds * (100.0 - pct) / pct, 0);
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}
