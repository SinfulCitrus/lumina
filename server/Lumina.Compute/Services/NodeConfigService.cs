using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Lumina.Compute.Core;

namespace Lumina.Compute.Services;

public class NodeConfigData
{
    public string NodeId { get; set; } = Guid.NewGuid().ToString("N");
    public string NodeName { get; set; } = $"{Environment.MachineName} GPU";
    public string PairingKey { get; set; } = string.Empty;
    public bool IsPaused { get; set; }
    public bool PauseWhenGpuBusy { get; set; } = true;
    public int GpuBusyThresholdPercent { get; set; } = 45;
    public bool ScheduleEnabled { get; set; }
    public string ScheduleStart { get; set; } = "01:00";
    public string ScheduleEnd { get; set; } = "07:00";
    public int MaxConcurrentJobs { get; set; } = 1;
    public string HardwareAccelMode { get; set; } = "nvenc";
    public int AiChunkSeconds { get; set; } = 20;
    public bool EnableUpscaling { get; set; } = true;
    public bool EnableHlsTranscoding { get; set; } = true;
    public bool EnableSlm { get; set; } = true;
    public string? CustomFfmpegPath { get; set; }
    public string? CustomFfprobePath { get; set; }
    public string? CustomRealEsrganPath { get; set; }
    public string? CustomSlmServerPath { get; set; }
    public string? CustomSlmModelPath { get; set; }
    public List<PathMappingDto> PathMappings { get; set; } = [];
}

public record UpdateNodeConfigRequest(
    string? NodeName = null,
    bool? IsPaused = null,
    bool? PauseWhenGpuBusy = null,
    int? GpuBusyThresholdPercent = null,
    bool? ScheduleEnabled = null,
    string? ScheduleStart = null,
    string? ScheduleEnd = null,
    int? MaxConcurrentJobs = null,
    string? HardwareAccelMode = null,
    int? AiChunkSeconds = null,
    bool? EnableUpscaling = null,
    bool? EnableHlsTranscoding = null,
    bool? EnableSlm = null,
    List<PathMappingDto>? PathMappings = null);

public class NodeConfigService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IConfiguration _config;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _gpuProbeLock = new(1, 1);
    private NodeConfigData _data;
    private StaticToolsProbeResult? _cachedStaticTools;
    private GpuTelemetryDto? _cachedGpu;
    private DateTime _gpuCachedAt = DateTime.MinValue;

    public string AppRootDir { get; }
    public string DataDir { get; }
    public string WorkDir { get; }
    public string HlsCacheDir { get; }
    public string StandaloneOutDir { get; }
    public string ConfigFilePath { get; }

    public int HttpPort => _config.GetValue("LuminaCompute:HttpPort", 8097);
    public int DiscoveryUdpPort => _config.GetValue("LuminaCompute:DiscoveryUdpPort", 7360);

    public NodeConfigService(IConfiguration config)
    {
        _config = config;
        AppRootDir = FindRepoRoot(Directory.GetCurrentDirectory()) ?? FindRepoRoot(AppContext.BaseDirectory) ?? AppContext.BaseDirectory;

        var configuredData = config["LuminaCompute:DataDir"];
        DataDir = string.IsNullOrWhiteSpace(configuredData)
            ? Path.Combine(AppContext.BaseDirectory, "compute-data")
            : configuredData;

        WorkDir = Path.Combine(DataDir, "work");
        HlsCacheDir = Path.Combine(DataDir, "hls-cache");
        StandaloneOutDir = Path.Combine(DataDir, "standalone-out");
        ConfigFilePath = Path.Combine(DataDir, "compute-config.json");

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(WorkDir);
        Directory.CreateDirectory(HlsCacheDir);
        Directory.CreateDirectory(StandaloneOutDir);

        _data = LoadOrInitialize();
    }

    public NodeConfigData GetConfigSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.Deserialize<NodeConfigData>(JsonSerializer.Serialize(_data, JsonOpts), JsonOpts)!;
        }
    }

    public string GetPairingKey()
    {
        lock (_lock)
        {
            return _data.PairingKey;
        }
    }

    public string RotatePairingKey()
    {
        lock (_lock)
        {
            _data.PairingKey = GeneratePairingKey();
            SaveLocked();
            return _data.PairingKey;
        }
    }

    public NodeConfigData UpdateConfig(UpdateNodeConfigRequest req)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(req.NodeName)) _data.NodeName = req.NodeName.Trim();
            if (req.IsPaused.HasValue) _data.IsPaused = req.IsPaused.Value;
            if (req.PauseWhenGpuBusy.HasValue) _data.PauseWhenGpuBusy = req.PauseWhenGpuBusy.Value;
            if (req.GpuBusyThresholdPercent.HasValue) _data.GpuBusyThresholdPercent = Math.Clamp(req.GpuBusyThresholdPercent.Value, 10, 95);
            if (req.ScheduleEnabled.HasValue) _data.ScheduleEnabled = req.ScheduleEnabled.Value;
            if (!string.IsNullOrWhiteSpace(req.ScheduleStart)) _data.ScheduleStart = req.ScheduleStart.Trim();
            if (!string.IsNullOrWhiteSpace(req.ScheduleEnd)) _data.ScheduleEnd = req.ScheduleEnd.Trim();
            if (req.MaxConcurrentJobs.HasValue) _data.MaxConcurrentJobs = Math.Clamp(req.MaxConcurrentJobs.Value, 1, 4);
            if (!string.IsNullOrWhiteSpace(req.HardwareAccelMode)) _data.HardwareAccelMode = req.HardwareAccelMode.Trim().ToLowerInvariant();
            if (req.AiChunkSeconds.HasValue) _data.AiChunkSeconds = Math.Clamp(req.AiChunkSeconds.Value, 5, 120);
            if (req.EnableUpscaling.HasValue) _data.EnableUpscaling = req.EnableUpscaling.Value;
            if (req.EnableHlsTranscoding.HasValue) _data.EnableHlsTranscoding = req.EnableHlsTranscoding.Value;
            if (req.EnableSlm.HasValue) _data.EnableSlm = req.EnableSlm.Value;
            if (req.PathMappings is not null) _data.PathMappings = req.PathMappings;

            SaveLocked();
            _cachedStaticTools = null;
            _cachedGpu = null;
            return GetConfigSnapshot();
        }
    }

    public ComputeToolsConfig GetToolsConfig()
    {
        var cfg = GetConfigSnapshot();
        var ffmpeg = !string.IsNullOrWhiteSpace(cfg.CustomFfmpegPath) ? cfg.CustomFfmpegPath : ResolveBundledTool("ffmpeg", "ffmpeg.exe") ?? "ffmpeg";
        var ffprobe = !string.IsNullOrWhiteSpace(cfg.CustomFfprobePath) ? cfg.CustomFfprobePath : ResolveBundledTool("ffmpeg", "ffprobe.exe") ?? "ffprobe";
        var esrgan = !string.IsNullOrWhiteSpace(cfg.CustomRealEsrganPath) ? cfg.CustomRealEsrganPath : ResolveBundledTool("realesrgan", "realesrgan-ncnn-vulkan.exe") ?? "realesrgan-ncnn-vulkan";
        var llama = !string.IsNullOrWhiteSpace(cfg.CustomSlmServerPath) ? cfg.CustomSlmServerPath : ResolveBundledTool("llama", "llama-server.exe") ?? Path.Combine(AppRootDir, "tools", "llama", "llama-server.exe");
        var model = !string.IsNullOrWhiteSpace(cfg.CustomSlmModelPath) ? cfg.CustomSlmModelPath : ResolveFirstGgufModel() ?? Path.Combine(AppRootDir, "tools", "models", "qwen2.5-3b-instruct-q4_k_m.gguf");

        return new ComputeToolsConfig(
            FfmpegPath: ffmpeg,
            FfprobePath: ffprobe,
            RealEsrganPath: esrgan,
            SlmServerPath: llama,
            SlmModelPath: model,
            HardwareAccelMode: cfg.HardwareAccelMode,
            AiChunkSeconds: cfg.AiChunkSeconds);
    }

    public async Task<GpuTelemetryDto> GetGpuTelemetryAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && _cachedGpu is not null && DateTime.UtcNow - _gpuCachedAt < TimeSpan.FromSeconds(5))
            return _cachedGpu;

        await _gpuProbeLock.WaitAsync(ct);
        try
        {
            if (!forceRefresh && _cachedGpu is not null && DateTime.UtcNow - _gpuCachedAt < TimeSpan.FromSeconds(5))
                return _cachedGpu;

            if (forceRefresh || _cachedStaticTools is null)
                _cachedStaticTools = await GpuTelemetryProbe.ProbeStaticToolsAsync(GetToolsConfig(), ct);

            var probed = await GpuTelemetryProbe.ProbeDynamicAsync(_cachedStaticTools, ct);
            _cachedGpu = probed;
            _gpuCachedAt = DateTime.UtcNow;
            return probed;
        }
        finally
        {
            _gpuProbeLock.Release();
        }
    }

    public (bool CanRun, bool GamingPaused, string Reason) EvaluateCanRun(GpuTelemetryDto gpu)
    {
        var cfg = GetConfigSnapshot();
        if (cfg.IsPaused) return (false, false, "Paused by user");
        if (cfg.ScheduleEnabled && !ComputeScheduleHelper.IsWithinScheduleWindow(TimeOnly.FromDateTime(DateTime.Now), cfg.ScheduleStart, cfg.ScheduleEnd))
            return (false, false, $"Waiting for Quiet Hours ({cfg.ScheduleStart}–{cfg.ScheduleEnd})");
        if (cfg.PauseWhenGpuBusy && gpu.GpuUtilizationPercent.HasValue && gpu.GpuUtilizationPercent.Value >= cfg.GpuBusyThresholdPercent)
            return (false, true, $"Gaming / GPU busy ({gpu.GpuUtilizationPercent}% ≥ {cfg.GpuBusyThresholdPercent}%)");
        return (true, false, "Ready");
    }

    public List<string> GetLanUrls()
    {
        var urls = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        urls.Add($"http://{ua.Address}:{HttpPort}");
                }
            }
        }
        catch { }
        if (urls.Count == 0) urls.Add($"http://localhost:{HttpPort}");
        return urls.Distinct().ToList();
    }

    private NodeConfigData LoadOrInitialize()
    {
        if (File.Exists(ConfigFilePath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<NodeConfigData>(File.ReadAllText(ConfigFilePath), JsonOpts);
                if (loaded is not null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.PairingKey))
                    {
                        loaded.PairingKey = GeneratePairingKey();
                        File.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(loaded, JsonOpts));
                    }
                    return loaded;
                }
            }
            catch { }
        }

        var fresh = new NodeConfigData { PairingKey = GeneratePairingKey() };
        var overrideKey = _config["LuminaCompute:PairingKey"];
        if (!string.IsNullOrWhiteSpace(overrideKey))
            fresh.PairingKey = overrideKey.Trim();
        File.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(fresh, JsonOpts));
        return fresh;
    }

    private void SaveLocked() =>
        File.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(_data, JsonOpts));

    private static string GeneratePairingKey() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private string? ResolveBundledTool(string folder, string exeName)
    {
        var local = Path.Combine(AppContext.BaseDirectory, "tools", folder, exeName);
        if (File.Exists(local)) return local;
        var root = Path.Combine(AppRootDir, "tools", folder, exeName);
        return File.Exists(root) ? root : null;
    }

    private string? ResolveFirstGgufModel()
    {
        foreach (var root in new[] { Path.Combine(AppContext.BaseDirectory, "tools", "models"), Path.Combine(AppRootDir, "tools", "models") })
        {
            if (Directory.Exists(root))
            {
                var f = Directory.GetFiles(root, "*.gguf").OrderBy(x => x).FirstOrDefault();
                if (f is not null) return f;
            }
        }
        return null;
    }

    private static string? FindRepoRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Lumina.sln")))
                return dir.FullName;
        }
        return null;
    }
}
