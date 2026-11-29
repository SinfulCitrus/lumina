using System.Net;
using System.Text.Json;

namespace Lumina.Compute.Core;

public enum ComputeEngineType
{
    FfmpegNvenc = 0,
    RealEsrganVulkan = 1
}

public enum ComputeWorkloadType
{
    Upscaling = 0,
    HlsTranscoding = 1,
    Slm = 2
}

public record ComputeToolsConfig(
    string FfmpegPath,
    string FfprobePath,
    string RealEsrganPath,
    string SlmServerPath,
    string SlmModelPath,
    string HardwareAccelMode = "nvenc",
    int AiChunkSeconds = 20);

public record ComputePresetDefinition(
    string Id,
    string Name,
    string Description,
    ComputeEngineType Engine,
    string? ModelName,
    int? ScaleFactor,
    int? TargetHeight,
    string Badge,
    bool ApplyDenoise = false);

public static class ComputePresetCatalog
{
    public static readonly IReadOnlyList<ComputePresetDefinition> All =
    [
        new(
            Id: "nvenc-fast-1080p",
            Name: "Fast 1080p (FFmpeg NVENC)",
            Description: "Rapid GPU-accelerated Lanczos upscale to 1080p with mild sharpening.",
            Engine: ComputeEngineType.FfmpegNvenc,
            ModelName: null,
            ScaleFactor: null,
            TargetHeight: 1080,
            Badge: "Fast 1080p"),
        new(
            Id: "nvenc-fast-4k",
            Name: "Fast 4K (FFmpeg NVENC)",
            Description: "GPU-accelerated Lanczos 4K upscale with subtle denoise and sharpening.",
            Engine: ComputeEngineType.FfmpegNvenc,
            ModelName: null,
            ScaleFactor: null,
            TargetHeight: 2160,
            Badge: "Fast 4K",
            ApplyDenoise: true),
        new(
            Id: "esrgan-anime-2x",
            Name: "Anime AI 2x (Real-ESRGAN)",
            Description: "Neural 2x upscaling using realesr-animevideov3 on Vulkan GPU. Fast & crisp for animation.",
            Engine: ComputeEngineType.RealEsrganVulkan,
            ModelName: "realesr-animevideov3",
            ScaleFactor: 2,
            TargetHeight: null,
            Badge: "AI Anime 2x"),
        new(
            Id: "esrgan-anime-4x",
            Name: "Anime AI 4x (Real-ESRGAN)",
            Description: "High-detail 4x neural upscaling using realesrgan-x4plus-anime for SD/720p animation.",
            Engine: ComputeEngineType.RealEsrganVulkan,
            ModelName: "realesrgan-x4plus-anime",
            ScaleFactor: 4,
            TargetHeight: null,
            Badge: "AI Anime 4x"),
        new(
            Id: "esrgan-film-2x",
            Name: "Live-Action AI 2x (Real-ESRGAN)",
            Description: "Neural upscaling using realesrgan-x4plus (2x target) for live-action movies & TV.",
            Engine: ComputeEngineType.RealEsrganVulkan,
            ModelName: "realesrgan-x4plus",
            ScaleFactor: 2,
            TargetHeight: null,
            Badge: "AI Film 2x")
    ];

    public static ComputePresetDefinition? GetById(string id) =>
        All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static bool IsPresetAvailable(ComputePresetDefinition preset, GpuTelemetryDto gpu) => preset.Engine switch
    {
        ComputeEngineType.FfmpegNvenc => gpu.FfmpegAvailable,
        ComputeEngineType.RealEsrganVulkan =>
            gpu.FfmpegAvailable &&
            gpu.RealEsrganAvailable &&
            (preset.ModelName is null || gpu.AvailableModels.Any(m => m.StartsWith(preset.ModelName, StringComparison.OrdinalIgnoreCase))),
        _ => false
    };
}

public record GpuTelemetryDto(
    string? GpuName,
    int? GpuUtilizationPercent,
    int? VramUsedMb,
    int? VramTotalMb,
    int? TemperatureC,
    bool NvencAvailable,
    bool FfmpegAvailable,
    bool FfprobeAvailable,
    bool RealEsrganAvailable,
    bool SlmAvailable,
    List<string> AvailableModels);

public record NodeCapabilitiesDto(
    bool Upscaling,
    bool HlsTranscoding,
    bool Slm);

public record NodeTelemetryDto(
    string NodeId,
    string NodeName,
    string Version,
    bool Online,
    bool IsPaused,
    bool GamingPaused,
    string ActiveStateReason,
    int ActiveJobs,
    int MaxConcurrentJobs,
    GpuTelemetryDto Gpu,
    NodeCapabilitiesDto Capabilities);

public record PathMappingDto(
    string StoragePrefix,
    string ComputePrefix);

public record ComputeUpscaleRequest(
    Guid JobId,
    string PresetId,
    string SourceFileOrUrl,
    string OutputFilePath,
    double DurationSeconds,
    int SourceWidth,
    int SourceHeight,
    double FrameRate);

public record ComputeProgressUpdate(
    double ProgressPercent,
    string Stage,
    double Fps,
    double? EtaSeconds);

public record ComputeUpscaleJobRequest(
    Guid JobId,
    string PresetId,
    string? SourceUrl,
    string? SourceMappedPath,
    string? UploadResultUrl,
    string? MappedOutputPath,
    double DurationSeconds,
    int SourceWidth,
    int SourceHeight,
    double FrameRate,
    string? ProgressCallbackUrl);

public record ComputeUpscaleProgressDto(
    Guid JobId,
    string Status, // "Queued" | "Running" | "Completed" | "Failed" | "Cancelled"
    double ProgressPercent,
    string Stage,
    double Fps,
    double? EtaSeconds,
    string? ErrorMessage = null,
    string? OutputSha256 = null,
    long OutputSizeBytes = 0,
    string? DownloadUrl = null);

public record ComputePreviewRequest(
    string PresetId,
    string? SourceUrl,
    string? SourceMappedPath,
    double StartSeconds,
    double DurationSeconds,
    int SourceWidth,
    int SourceHeight,
    double FrameRate);

public record ComputeHlsStartRequest(
    string SessionId,
    string? SourceUrl,
    string? SourceMappedPath,
    string Quality,
    int AudioTrackIndex);

public record ComputeHlsStartResponse(
    string SessionId,
    string PlaylistFileName,
    bool UsingNvenc);

public record DiscoveredComputeNodeDto(
    string NodeId,
    string NodeName,
    string BaseUrl,
    string? GpuName,
    bool NvencAvailable,
    bool RealEsrganAvailable,
    bool SlmAvailable);

public static class ComputeScheduleHelper
{
    public static bool IsWithinScheduleWindow(TimeOnly now, string startStr, string endStr)
    {
        if (!TimeOnly.TryParse(startStr, out var start) || !TimeOnly.TryParse(endStr, out var end))
            return true;
        return start <= end
            ? now >= start && now <= end
            : now >= start || now <= end;
    }

    public static string? ResolveMappedPath(string storagePath, IEnumerable<PathMappingDto> mappings)
    {
        if (string.IsNullOrWhiteSpace(storagePath)) return null;
        foreach (var m in mappings)
        {
            if (string.IsNullOrWhiteSpace(m.StoragePrefix) || string.IsNullOrWhiteSpace(m.ComputePrefix))
                continue;
            if (storagePath.StartsWith(m.StoragePrefix, StringComparison.OrdinalIgnoreCase))
            {
                var rel = storagePath[m.StoragePrefix.Length..].TrimStart('\\', '/');
                return Path.Combine(m.ComputePrefix, rel.Replace('/', Path.DirectorySeparatorChar));
            }
        }
        return null;
    }
}
