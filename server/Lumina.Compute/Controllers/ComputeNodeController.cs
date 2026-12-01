using Lumina.Compute.Core;
using Lumina.Compute.Services;
using Microsoft.AspNetCore.Mvc;

namespace Lumina.Compute.Controllers;

[ApiController]
[Route("api/v1/compute")]
public class ComputeNodeController(
    NodeConfigService config,
    ComputeJobRunner runner,
    ComputeHlsRunner hls,
    ComputeSlmHost slm,
    GpuVramCoordinator vram) : ControllerBase
{
    [HttpGet("telemetry")]
    public async Task<ActionResult<NodeTelemetryDto>> GetTelemetry(CancellationToken ct)
    {
        var cfg = config.GetConfigSnapshot();
        var gpu = await config.GetGpuTelemetryAsync(forceRefresh: false, ct);
        var (_, gamingPaused, reason) = config.EvaluateCanRun(gpu);

        return Ok(new NodeTelemetryDto(
            NodeId: cfg.NodeId,
            NodeName: cfg.NodeName,
            Version: "1.0.0",
            Online: true,
            IsPaused: cfg.IsPaused,
            GamingPaused: gamingPaused,
            ActiveStateReason: reason,
            ActiveJobs: runner.ActiveJobCount,
            MaxConcurrentJobs: cfg.MaxConcurrentJobs,
            Gpu: gpu,
            Capabilities: new NodeCapabilitiesDto(
                Upscaling: cfg.EnableUpscaling && (gpu.FfmpegAvailable || gpu.RealEsrganAvailable),
                HlsTranscoding: cfg.EnableHlsTranscoding && gpu.FfmpegAvailable,
                Slm: cfg.EnableSlm && gpu.SlmAvailable)));
    }

    [HttpPost("jobs/upscale")]
    public ActionResult<ComputeUpscaleProgressDto> StartUpscale([FromBody] ComputeUpscaleJobRequest req)
    {
        if (ComputePresetCatalog.GetById(req.PresetId) is null)
            return BadRequest(new { error = $"Unknown preset '{req.PresetId}'." });

        return Ok(runner.EnqueueRemoteJob(req));
    }

    [HttpGet("jobs/{jobId:guid}")]
    public ActionResult<ComputeUpscaleProgressDto> GetJobStatus(Guid jobId)
    {
        var status = runner.GetJobStatus(jobId);
        return status is null ? NotFound() : Ok(status);
    }

    [HttpDelete("jobs/{jobId:guid}")]
    public IActionResult CancelJob(Guid jobId)
    {
        return runner.CancelJob(jobId) ? Ok(new { cancelled = true }) : NotFound();
    }

    [HttpPost("preview")]
    public async Task<IActionResult> GeneratePreview([FromBody] ComputePreviewRequest req, CancellationToken ct)
    {
        var preset = ComputePresetCatalog.GetById(req.PresetId);
        if (preset is null) return BadRequest(new { error = $"Unknown preset '{req.PresetId}'." });

        var source = !string.IsNullOrWhiteSpace(req.SourceMappedPath) && System.IO.File.Exists(req.SourceMappedPath)
            ? req.SourceMappedPath
            : req.SourceUrl;
        if (string.IsNullOrWhiteSpace(source))
            return BadRequest(new { error = "SourceUrl or SourceMappedPath is required." });

        var tools = config.GetToolsConfig();
        var gpu = await config.GetGpuTelemetryAsync(ct: ct);
        var previewDir = Path.Combine(config.WorkDir, $"preview_{Guid.NewGuid():N}");
        Directory.CreateDirectory(previewDir);
        var outFile = Path.Combine(previewDir, "upscaled.mp4");

        try
        {
            IAsyncDisposable? heavyGuard = preset.Engine == ComputeEngineType.RealEsrganVulkan
                ? await vram.AcquireHeavyGpuAsync(ct)
                : null;
            try
            {
                await ComputeUpscaleEngines.GeneratePreviewAsync(
                    tools, gpu.NvencAvailable, preset, source, outFile,
                    req.StartSeconds, req.DurationSeconds,
                    req.SourceWidth, req.SourceHeight, req.FrameRate, ct);
            }
            finally
            {
                if (heavyGuard is not null) await heavyGuard.DisposeAsync();
            }

            var bytes = await System.IO.File.ReadAllBytesAsync(outFile, ct);
            return File(bytes, "video/mp4");
        }
        finally
        {
            try { Directory.Delete(previewDir, recursive: true); } catch { }
        }
    }

    [HttpPost("hls/sessions")]
    public async Task<ActionResult<ComputeHlsStartResponse>> StartHlsSession([FromBody] ComputeHlsStartRequest req, CancellationToken ct)
    {
        var source = !string.IsNullOrWhiteSpace(req.SourceMappedPath) && System.IO.File.Exists(req.SourceMappedPath)
            ? req.SourceMappedPath
            : req.SourceUrl;
        if (string.IsNullOrWhiteSpace(source))
            return BadRequest(new { error = "SourceUrl or SourceMappedPath is required." });

        var tools = config.GetToolsConfig();
        var gpu = await config.GetGpuTelemetryAsync(ct: ct);
        var session = await hls.StartOrGetSessionAsync(req.SessionId, source, req.Quality, req.AudioTrackIndex, tools, gpu.NvencAvailable, ct);
        return Ok(new ComputeHlsStartResponse(session.SessionId, "index.m3u8", session.UsingNvenc));
    }

    [HttpGet("hls/{sessionId}/{fileName}")]
    public IActionResult GetHlsSegment(string sessionId, string fileName)
    {
        var path = hls.GetSegmentPath(sessionId, fileName);
        if (path is null) return NotFound();
        var mime = fileName.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
            ? "application/vnd.apple.mpegurl"
            : "video/mp2t";
        return PhysicalFile(path, mime);
    }

    [HttpDelete("hls/{sessionId}")]
    public IActionResult StopHlsSession(string sessionId)
    {
        hls.StopSession(sessionId);
        return Ok(new { stopped = true });
    }

    [HttpPost("slm/v1/chat/completions")]
    public async Task<IActionResult> ProxySlmChat(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body);
        var raw = await reader.ReadToEndAsync(ct);
        var tools = config.GetToolsConfig();
        var result = await slm.ChatCompletionsAsync(tools, raw, ct);
        return Content(result, "application/json");
    }
}
