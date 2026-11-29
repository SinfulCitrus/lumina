using Lumina.Server.Models;

namespace Lumina.Server.Services.Upscaling;

public record UpscaleRequest(
    Guid JobId,
    string SourceFilePath,
    string OutputFilePath,
    double DurationSeconds,
    int SourceWidth,
    int SourceHeight,
    double FrameRate,
    UpscalePresetDefinition Preset);

public record UpscaleProgressUpdate(
    double ProgressPercent,
    string Stage,
    double Fps,
    double? EtaSeconds);

public record UpscaleResult(string OutputFilePath);

public interface IUpscaleEngine
{
    UpscaleEngineType EngineType { get; }
    Task<UpscaleResult> UpscaleAsync(
        UpscaleRequest request,
        IProgress<UpscaleProgressUpdate> progress,
        CancellationToken ct);
}
