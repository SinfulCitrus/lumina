using System.Globalization;

namespace Lumina.Compute.Core;

public record StaticToolsProbeResult(
    bool FfmpegAvailable,
    bool FfprobeAvailable,
    bool NvencAvailable,
    bool RealEsrganAvailable,
    bool SlmAvailable,
    List<string> AvailableModels);

public static class GpuTelemetryProbe
{
    public static async Task<StaticToolsProbeResult> ProbeStaticToolsAsync(
        ComputeToolsConfig tools,
        CancellationToken ct = default)
    {
        var ffmpegOk = await ProbeCommandAsync(tools.FfmpegPath, "-version", ct);
        var ffprobeOk = await ProbeCommandAsync(tools.FfprobePath, "-version", ct);

        var nvencOk = false;
        if (ffmpegOk)
        {
            try
            {
                var enc = await ComputeProcessRunner.RunCaptureAsync(
                    tools.FfmpegPath,
                    "-hide_banner -encoders",
                    TimeSpan.FromSeconds(8),
                    cancellationToken: ct);
                nvencOk = enc.ExitCode == 0 && enc.StdOut.Contains("h264_nvenc", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
        }

        var esrganOk = File.Exists(tools.RealEsrganPath) || await ProbeCommandAsync(tools.RealEsrganPath, "-h", ct);
        var models = new List<string>();
        if (File.Exists(tools.RealEsrganPath))
        {
            var modelsDir = Path.Combine(Path.GetDirectoryName(tools.RealEsrganPath)!, "models");
            if (Directory.Exists(modelsDir))
            {
                models = Directory.GetFiles(modelsDir, "*.param")
                    .Select(Path.GetFileNameWithoutExtension)
                    .Where(m => !string.IsNullOrWhiteSpace(m))
                    .Cast<string>()
                    .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        var slmOk = File.Exists(tools.SlmServerPath) && File.Exists(tools.SlmModelPath);
        return new StaticToolsProbeResult(
            FfmpegAvailable: ffmpegOk,
            FfprobeAvailable: ffprobeOk,
            NvencAvailable: nvencOk,
            RealEsrganAvailable: esrganOk && models.Count > 0,
            SlmAvailable: slmOk,
            AvailableModels: models);
    }

    public static async Task<GpuTelemetryDto> ProbeDynamicAsync(
        StaticToolsProbeResult staticTools,
        CancellationToken ct = default)
    {
        var (gpuName, utilPct, vramUsed, vramTotal, tempC) = await ProbeNvidiaSmiAsync(ct);

        return new GpuTelemetryDto(
            GpuName: gpuName,
            GpuUtilizationPercent: utilPct,
            VramUsedMb: vramUsed,
            VramTotalMb: vramTotal,
            TemperatureC: tempC,
            NvencAvailable: staticTools.NvencAvailable,
            FfmpegAvailable: staticTools.FfmpegAvailable,
            FfprobeAvailable: staticTools.FfprobeAvailable,
            RealEsrganAvailable: staticTools.RealEsrganAvailable,
            SlmAvailable: staticTools.SlmAvailable,
            AvailableModels: staticTools.AvailableModels);
    }

    public static async Task<GpuTelemetryDto> ProbeAsync(
        ComputeToolsConfig tools,
        CancellationToken ct = default)
    {
        var staticTools = await ProbeStaticToolsAsync(tools, ct);
        return await ProbeDynamicAsync(staticTools, ct);
    }

    public static async Task<(string? Name, int? UtilPct, int? VramUsedMb, int? VramTotalMb, int? TempC)> ProbeNvidiaSmiAsync(
        CancellationToken ct = default)
    {
        try
        {
            var res = await ComputeProcessRunner.RunCaptureAsync(
                "nvidia-smi",
                "--query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv,noheader,nounits",
                TimeSpan.FromSeconds(4),
                cancellationToken: ct);

            if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
                return default;

            var firstLine = res.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            if (string.IsNullOrWhiteSpace(firstLine))
                return default;

            var parts = firstLine.Split(',').Select(p => p.Trim()).ToArray();
            var name = parts.Length > 0 ? parts[0] : null;
            int? ParseInt(int idx) => parts.Length > idx && int.TryParse(parts[idx], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
            return (name, ParseInt(1), ParseInt(2), ParseInt(3), ParseInt(4));
        }
        catch
        {
            return default;
        }
    }

    private static async Task<bool> ProbeCommandAsync(string exe, string args, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(exe)) return false;
        try
        {
            var res = await ComputeProcessRunner.RunCaptureAsync(exe, args, TimeSpan.FromSeconds(5), cancellationToken: ct);
            return res.ExitCode == 0 || !string.IsNullOrWhiteSpace(res.StdErr) || !string.IsNullOrWhiteSpace(res.StdOut);
        }
        catch
        {
            return false;
        }
    }
}
