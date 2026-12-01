using System.Globalization;
using System.Text.Json;
using Lumina.Compute.Core;
using Lumina.Compute.Services;
using Microsoft.AspNetCore.Mvc;

namespace Lumina.Compute.Controllers;

[ApiController]
[Route("api/v1/dashboard")]
public class DashboardController(NodeConfigService config, ComputeJobRunner runner) : ControllerBase
{
    [HttpGet("state")]
    public async Task<IActionResult> GetState(CancellationToken ct)
    {
        var cfg = config.GetConfigSnapshot();
        var gpu = await config.GetGpuTelemetryAsync(forceRefresh: false, ct);
        var (_, gamingPaused, reason) = config.EvaluateCanRun(gpu);
        var presets = ComputePresetCatalog.All.Select(p => new
        {
            p.Id,
            p.Name,
            p.Description,
            p.Badge,
            available = ComputePresetCatalog.IsPresetAvailable(p, gpu)
        });

        return Ok(new
        {
            config = cfg,
            lanUrls = config.GetLanUrls(),
            gpu,
            gamingPaused,
            activeStateReason = reason,
            jobs = runner.ListJobsForDashboard(),
            presets
        });
    }

    [HttpPut("config")]
    public IActionResult UpdateConfig([FromBody] UpdateNodeConfigRequest req) =>
        Ok(config.UpdateConfig(req));

    [HttpPost("rotate-key")]
    public IActionResult RotateKey() =>
        Ok(new { pairingKey = config.RotatePairingKey() });

    [HttpPost("standalone/upscale")]
    [DisableRequestSizeLimit]
    [RequestFormLimits(MultipartBodyLengthLimit = long.MaxValue)]
    public async Task<IActionResult> StartStandaloneUpscale(
        [FromForm] IFormFile file,
        [FromForm] string presetId,
        CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "Select a video file first." });
        if (ComputePresetCatalog.GetById(presetId) is null)
            return BadRequest(new { error = $"Unknown preset '{presetId}'." });

        var jobId = Guid.NewGuid();
        var dir = Path.Combine(config.WorkDir, $"standalone_{jobId:N}");
        Directory.CreateDirectory(dir);
        var safeName = Path.GetFileName(file.FileName);
        var inputPath = Path.Combine(dir, safeName);

        await using (var fs = System.IO.File.Create(inputPath))
            await file.CopyToAsync(fs, ct);

        var (dur, w, h, fps) = await ProbeBasicAsync(config.GetToolsConfig().FfprobePath, inputPath, ct);
        var status = runner.EnqueueStandaloneJob(jobId, safeName, presetId, inputPath, dur, w, h, fps);
        return Ok(status);
    }

    [HttpGet("standalone/download/{jobId:guid}")]
    public IActionResult DownloadStandaloneOutput(Guid jobId)
    {
        var path = runner.GetStandaloneOutputPath(jobId);
        if (path is null || !System.IO.File.Exists(path)) return NotFound();
        return PhysicalFile(path, "video/mp4", Path.GetFileName(path), enableRangeProcessing: true);
    }

    private static async Task<(double Dur, int W, int H, double Fps)> ProbeBasicAsync(string ffprobe, string path, CancellationToken ct)
    {
        try
        {
            var res = await ComputeProcessRunner.RunCaptureAsync(
                ffprobe,
                $"-v quiet -print_format json -show_format -show_streams \"{path}\"",
                TimeSpan.FromSeconds(15),
                cancellationToken: ct);
            if (res.ExitCode != 0) return (30, 1280, 720, 24);
            using var doc = JsonDocument.Parse(res.StdOut);
            double dur = 30;
            if (doc.RootElement.TryGetProperty("format", out var fmt) &&
                fmt.TryGetProperty("duration", out var dStr) &&
                double.TryParse(dStr.GetString(), CultureInfo.InvariantCulture, out var parsedDur))
                dur = parsedDur;

            int w = 1280, h = 720;
            double fps = 24;
            if (doc.RootElement.TryGetProperty("streams", out var streams))
            {
                foreach (var s in streams.EnumerateArray())
                {
                    if (s.TryGetProperty("codec_type", out var t) && t.GetString() == "video")
                    {
                        if (s.TryGetProperty("width", out var wp)) w = wp.GetInt32();
                        if (s.TryGetProperty("height", out var hp)) h = hp.GetInt32();
                        if (s.TryGetProperty("avg_frame_rate", out var fp))
                        {
                            var parts = (fp.GetString() ?? "24/1").Split('/');
                            if (parts.Length == 2 &&
                                double.TryParse(parts[0], CultureInfo.InvariantCulture, out var num) &&
                                double.TryParse(parts[1], CultureInfo.InvariantCulture, out var den) && den > 0)
                                fps = num / den;
                        }
                        break;
                    }
                }
            }
            return (dur, w, h, fps);
        }
        catch
        {
            return (30, 1280, 720, 24);
        }
    }
}
