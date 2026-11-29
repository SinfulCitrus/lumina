using Lumina.Server.DTOs;
using Lumina.Server.Models;

namespace Lumina.Server.Services.Upscaling;

public record UpscalePresetDefinition(
    string Id,
    string Name,
    string Description,
    UpscaleEngineType Engine,
    string? ModelName,
    int? ScaleFactor,
    int? TargetHeight,
    string Badge,
    bool ApplyDenoise = false);

public static class UpscalePresetCatalog
{
    public static readonly IReadOnlyList<UpscalePresetDefinition> All =
    [
        new(
            Id: "nvenc-fast-1080p",
            Name: "Fast 1080p (FFmpeg NVENC)",
            Description: "Rapid GPU-accelerated Lanczos upscale to 1080p with mild sharpening.",
            Engine: UpscaleEngineType.FfmpegNvenc,
            ModelName: null,
            ScaleFactor: null,
            TargetHeight: 1080,
            Badge: "Fast 1080p"),
        new(
            Id: "nvenc-fast-4k",
            Name: "Fast 4K (FFmpeg NVENC)",
            Description: "GPU-accelerated Lanczos 4K upscale with subtle denoise and sharpening.",
            Engine: UpscaleEngineType.FfmpegNvenc,
            ModelName: null,
            ScaleFactor: null,
            TargetHeight: 2160,
            Badge: "Fast 4K",
            ApplyDenoise: true),
        new(
            Id: "esrgan-anime-2x",
            Name: "Anime AI 2x (Real-ESRGAN)",
            Description: "Neural 2x upscaling using realesr-animevideov3 on Vulkan GPU. Fast & crisp for animation.",
            Engine: UpscaleEngineType.RealEsrganVulkan,
            ModelName: "realesr-animevideov3",
            ScaleFactor: 2,
            TargetHeight: null,
            Badge: "AI Anime 2x"),
        new(
            Id: "esrgan-anime-4x",
            Name: "Anime AI 4x (Real-ESRGAN)",
            Description: "High-detail 4x neural upscaling using realesrgan-x4plus-anime for SD/720p animation.",
            Engine: UpscaleEngineType.RealEsrganVulkan,
            ModelName: "realesrgan-x4plus-anime",
            ScaleFactor: 4,
            TargetHeight: null,
            Badge: "AI Anime 4x"),
        new(
            Id: "esrgan-film-2x",
            Name: "Live-Action AI 2x (Real-ESRGAN)",
            Description: "Neural upscaling using realesrgan-x4plus (2x target) for live-action movies & TV.",
            Engine: UpscaleEngineType.RealEsrganVulkan,
            ModelName: "realesrgan-x4plus",
            ScaleFactor: 2,
            TargetHeight: null,
            Badge: "AI Film 2x")
    ];

    public static UpscalePresetDefinition? GetById(string id) =>
        All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static List<UpscalePresetDto> ToDtos(ToolStatusDto tools)
    {
        return All.Select(p =>
        {
            var available = p.Engine switch
            {
                UpscaleEngineType.FfmpegNvenc => tools.FfmpegAvailable,
                UpscaleEngineType.RealEsrganVulkan =>
                    tools.FfmpegAvailable &&
                    tools.RealEsrganAvailable &&
                    (p.ModelName == null || tools.AvailableModels.Any(m => m.StartsWith(p.ModelName, StringComparison.OrdinalIgnoreCase))),
                _ => false
            };

            return new UpscalePresetDto(
                p.Id, p.Name, p.Description, p.Engine, p.ModelName, p.ScaleFactor, p.TargetHeight, p.Badge, available);
        }).ToList();
    }
}
