using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Lumina.Compute.Core;

public static class ComputeUpscaleEngines
{
    public static bool IsHttpSource(string source) =>
        source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    public static string BuildInputArgs(string sourcePathOrUrl) =>
        IsHttpSource(sourcePathOrUrl)
            ? $"-reconnect 1 -reconnect_streamed 1 -reconnect_delay_max 5 -i \"{sourcePathOrUrl}\""
            : $"-i \"{sourcePathOrUrl}\"";

    public static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task RunFfmpegUpscaleAsync(
        ComputeToolsConfig tools,
        bool nvencAvailable,
        ComputePresetDefinition preset,
        ComputeUpscaleRequest request,
        IProgress<ComputeProgressUpdate> progress,
        CancellationToken ct)
    {
        var useNvenc = nvencAvailable && !string.Equals(tools.HardwareAccelMode, "cpu", StringComparison.OrdinalIgnoreCase);
        Directory.CreateDirectory(Path.GetDirectoryName(request.OutputFilePath)!);

        var targetH = preset.TargetHeight ?? Math.Max(1080, request.SourceHeight * 2);
        var filters = new List<string> { $"scale=-2:{targetH}:flags=lanczos" };
        if (preset.ApplyDenoise)
            filters.Add("hqdn3d=1.5:1.5:6:6");
        filters.Add("unsharp=5:5:0.8:3:3:0.4");

        var vf = string.Join(",", filters);
        var encoderArgs = useNvenc
            ? "-c:v h264_nvenc -preset p5 -rc vbr -cq 19 -b:v 0"
            : "-c:v libx264 -preset medium -crf 19";

        var inputArgs = BuildInputArgs(request.SourceFileOrUrl);
        var args = $"-y {inputArgs} " +
                   $"-map 0:v:0 -map 0:a? " +
                   $"-vf \"{vf}\" {encoderArgs} -pix_fmt yuv420p " +
                   $"-c:a copy -movflags +faststart " +
                   $"-progress pipe:1 -nostats \"{request.OutputFilePath}\"";

        var sw = Stopwatch.StartNew();
        double currentFps = 0;
        var stderrLines = new List<string>();

        progress.Report(new ComputeProgressUpdate(1, useNvenc ? "Encoding with NVENC..." : "Encoding with CPU (x264)...", 0, null));

        var exitCode = await ComputeProcessRunner.RunStreamingAsync(
            tools.FfmpegPath,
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
                        progress.Report(new ComputeProgressUpdate(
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
            throw new InvalidOperationException($"FFmpeg upscale failed (exit {exitCode}): {string.Join(" | ", stderrLines.TakeLast(5))}");

        progress.Report(new ComputeProgressUpdate(100, "Completed", currentFps, 0));
    }

    public static async Task RunRealEsrganUpscaleAsync(
        ComputeToolsConfig tools,
        bool nvencAvailable,
        ComputePresetDefinition preset,
        ComputeUpscaleRequest request,
        IProgress<ComputeProgressUpdate> progress,
        CancellationToken ct)
    {
        if (!File.Exists(tools.RealEsrganPath))
            throw new InvalidOperationException("Real-ESRGAN executable not found on this compute node.");

        var useNvenc = nvencAvailable && !string.Equals(tools.HardwareAccelMode, "cpu", StringComparison.OrdinalIgnoreCase);
        var modelName = preset.ModelName ?? "realesr-animevideov3";
        var scale = preset.ScaleFactor ?? 2;
        var chunkSeconds = Math.Max(5, tools.AiChunkSeconds);
        var duration = Math.Max(1.0, request.DurationSeconds);
        var totalChunks = Math.Max(1, (int)Math.Ceiling(duration / chunkSeconds));
        var fps = request.FrameRate is > 1 and < 240 ? request.FrameRate : 24.0;
        var fpsStr = fps.ToString("F3", CultureInfo.InvariantCulture);

        // Cap final encoded height at 2160p so 1080p x 4x stays within h264_nvenc 4096px limit
        var nativeScale = modelName.Contains("x4plus", StringComparison.OrdinalIgnoreCase) ? 4 : scale;
        var desiredHeight = request.SourceHeight > 0 ? Math.Min(2160, request.SourceHeight * scale) : 2160;
        var nativeOutHeight = request.SourceHeight > 0 ? request.SourceHeight * nativeScale : 0;
        var postScaleHeight = (nativeOutHeight > desiredHeight || nativeScale != scale) ? desiredHeight : (int?)null;

        var outDirRoot = Path.GetDirectoryName(request.OutputFilePath)!;
        Directory.CreateDirectory(outDirRoot);
        var workDir = Path.Combine(outDirRoot, $"_work_{request.JobId:N}");
        var chunksDir = Path.Combine(workDir, "chunks");
        Directory.CreateDirectory(chunksDir);

        var sw = Stopwatch.StartNew();
        long totalFramesProcessed = 0;

        try
        {
            var chunkFiles = new List<string>();
            var esrganDir = Path.GetDirectoryName(tools.RealEsrganPath)!;
            var modelsDir = Path.Combine(esrganDir, "models");
            var inputArgs = BuildInputArgs(request.SourceFileOrUrl);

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

                progress.Report(new ComputeProgressUpdate(
                    Math.Round(chunkBasePct, 1),
                    $"Chunk {i + 1}/{totalChunks}: Extracting frames...",
                    Math.Round(totalFramesProcessed / Math.Max(0.1, sw.Elapsed.TotalSeconds), 1),
                    EstimateEta(sw, chunkBasePct)));

                var extractArgs = $"-y -ss {startSec.ToString("F3", CultureInfo.InvariantCulture)} " +
                                  $"-t {segDur.ToString("F3", CultureInfo.InvariantCulture)} " +
                                  $"{inputArgs} -q:v 2 \"{Path.Combine(inDir, "frame_%06d.jpg")}\"";

                var extRes = await ComputeProcessRunner.RunCaptureAsync(tools.FfmpegPath, extractArgs, cancellationToken: ct);
                if (extRes.ExitCode != 0)
                    throw new InvalidOperationException($"Frame extraction failed on chunk {i + 1}: {extRes.StdErr}");

                var extractedFrames = Directory.GetFiles(inDir, "*.jpg").Length;
                if (extractedFrames == 0)
                {
                    TryDeleteDir(inDir);
                    TryDeleteDir(outDir);
                    continue;
                }

                progress.Report(new ComputeProgressUpdate(
                    Math.Round(chunkBasePct + chunkSpanPct * 0.15, 1),
                    $"Chunk {i + 1}/{totalChunks}: AI Upscaling {extractedFrames} frames ({modelName})...",
                    Math.Round(totalFramesProcessed / Math.Max(0.1, sw.Elapsed.TotalSeconds), 1),
                    EstimateEta(sw, chunkBasePct + chunkSpanPct * 0.15)));

                var esrganArgs = $"-i \"{inDir}\" -o \"{outDir}\" -n {modelName} -s {nativeScale} -m \"{modelsDir}\" -f jpg -t 400 -j 2:4:2";
                var esrganErr = new List<string>();
                var esrganCode = await ComputeProcessRunner.RunStreamingAsync(
                    tools.RealEsrganPath,
                    esrganArgs,
                    onStdErr: line => { if (esrganErr.Count < 30) esrganErr.Add(line); },
                    workingDirectory: esrganDir,
                    cancellationToken: ct);

                if (esrganCode != 0 || Directory.GetFiles(outDir, "*.jpg").Length == 0)
                    throw new InvalidOperationException($"Real-ESRGAN failed on chunk {i + 1} (exit {esrganCode}): {string.Join(" | ", esrganErr.TakeLast(5))}");

                totalFramesProcessed += extractedFrames;

                progress.Report(new ComputeProgressUpdate(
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

                var encRes = await ComputeProcessRunner.RunCaptureAsync(tools.FfmpegPath, encodeArgs, cancellationToken: ct);
                if (encRes.ExitCode != 0 || !File.Exists(chunkMp4))
                    throw new InvalidOperationException($"Chunk {i + 1} encode failed: {encRes.StdErr}");

                chunkFiles.Add(chunkMp4);
                TryDeleteDir(inDir);
                TryDeleteDir(outDir);
            }

            if (chunkFiles.Count == 0)
                throw new InvalidOperationException("No video frames were extracted from source.");

            progress.Report(new ComputeProgressUpdate(
                96.0,
                "Muxing final video with original audio...",
                Math.Round(totalFramesProcessed / Math.Max(0.1, sw.Elapsed.TotalSeconds), 1),
                3));

            var videoOnly = Path.Combine(workDir, "video_only.mp4");
            var concatTxt = Path.Combine(workDir, "concat.txt");
            var sb = new StringBuilder();
            foreach (var cf in chunkFiles)
                sb.AppendLine($"file '{cf.Replace("'", "'\\''")}'");
            await File.WriteAllTextAsync(concatTxt, sb.ToString(), ct);

            var catRes = await ComputeProcessRunner.RunCaptureAsync(
                tools.FfmpegPath,
                $"-y -f concat -safe 0 -i \"{concatTxt}\" -c copy \"{videoOnly}\"",
                cancellationToken: ct);
            if (catRes.ExitCode != 0 || !File.Exists(videoOnly))
                throw new InvalidOperationException($"Chunk concatenation failed: {catRes.StdErr}");

            var muxArgs = $"-y -i \"{videoOnly}\" {inputArgs} -map 0:v:0 -map 1:a? -c:v copy -c:a aac -b:a 192k -movflags +faststart \"{request.OutputFilePath}\"";
            var muxRes = await ComputeProcessRunner.RunCaptureAsync(tools.FfmpegPath, muxArgs, cancellationToken: ct);
            if (muxRes.ExitCode != 0 || !File.Exists(request.OutputFilePath))
                throw new InvalidOperationException($"Final audio mux failed: {muxRes.StdErr}");

            progress.Report(new ComputeProgressUpdate(
                100,
                "Completed",
                Math.Round(totalFramesProcessed / Math.Max(0.1, sw.Elapsed.TotalSeconds), 1),
                0));
        }
        finally
        {
            TryDeleteDir(workDir);
        }
    }

    public static async Task GeneratePreviewAsync(
        ComputeToolsConfig tools,
        bool nvencAvailable,
        ComputePresetDefinition preset,
        string sourceFileOrUrl,
        string outputMp4Path,
        double startSeconds,
        double durationSeconds,
        int sourceWidth,
        int sourceHeight,
        double frameRate,
        CancellationToken ct)
    {
        var workDir = Path.GetDirectoryName(outputMp4Path)!;
        Directory.CreateDirectory(workDir);
        var origClip = Path.Combine(workDir, "preview_orig.mp4");

        var startStr = startSeconds.ToString("F2", CultureInfo.InvariantCulture);
        var durStr = durationSeconds.ToString("F2", CultureInfo.InvariantCulture);
        var inputArgs = BuildInputArgs(sourceFileOrUrl);

        var extRes = await ComputeProcessRunner.RunCaptureAsync(
            tools.FfmpegPath,
            $"-y -ss {startStr} -t {durStr} {inputArgs} -c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -c:a aac -movflags +faststart \"{origClip}\"",
            TimeSpan.FromSeconds(45),
            cancellationToken: ct);

        if (extRes.ExitCode != 0 || !File.Exists(origClip))
            throw new InvalidOperationException($"Failed to extract preview slice: {extRes.StdErr}");

        try
        {
            var req = new ComputeUpscaleRequest(
                Guid.NewGuid(),
                preset.Id,
                origClip,
                outputMp4Path,
                durationSeconds,
                sourceWidth,
                sourceHeight,
                frameRate);

            if (preset.Engine == ComputeEngineType.FfmpegNvenc)
                await RunFfmpegUpscaleAsync(tools, nvencAvailable, preset, req, new Progress<ComputeProgressUpdate>(), ct);
            else
                await RunRealEsrganUpscaleAsync(tools, nvencAvailable, preset, req, new Progress<ComputeProgressUpdate>(), ct);
        }
        finally
        {
            try { if (File.Exists(origClip)) File.Delete(origClip); } catch { }
        }
    }

    private static double? EstimateEta(Stopwatch sw, double pct)
    {
        if (pct < 2.0) return null;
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
