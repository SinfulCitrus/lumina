using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Services;

public class SettingsService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<SettingsService> _logger;

    private ToolStatusDto? _cachedToolStatus;
    private DateTime _toolStatusCachedAt = DateTime.MinValue;
    private readonly SemaphoreSlim _toolProbeLock = new(1, 1);

    public string AppRootDir { get; }
    public string DataDir { get; }
    public string ImagesDir { get; }
    public string HlsCacheDir { get; }
    public string DefaultManagedOutputDir { get; }

    public SettingsService(IServiceScopeFactory scopeFactory, IConfiguration config, ILogger<SettingsService> logger)
    {
        _scopeFactory = scopeFactory;
        _config = config;
        _logger = logger;

        // Walk up to find repo root in dev; otherwise anchor to the .exe directory (AppContext.BaseDirectory)
        var baseDir = AppContext.BaseDirectory;
        var candidate = Directory.GetCurrentDirectory();
        var repoRoot = FindRepoRoot(candidate) ?? FindRepoRoot(baseDir) ?? baseDir;
        AppRootDir = repoRoot;

        var configuredData = config["Lumina:DataDir"];
        DataDir = string.IsNullOrWhiteSpace(configuredData)
            ? Path.Combine(AppRootDir, "data")
            : configuredData;

        ImagesDir = Path.Combine(DataDir, "images");
        HlsCacheDir = Path.Combine(DataDir, "hls-cache");

        var configuredOut = config["Lumina:ManagedOutputDir"];
        DefaultManagedOutputDir = string.IsNullOrWhiteSpace(configuredOut)
            ? Path.Combine(AppRootDir, "upscaled")
            : configuredOut;

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(ImagesDir);
        Directory.CreateDirectory(HlsCacheDir);
        Directory.CreateDirectory(DefaultManagedOutputDir);
    }

    private static string? FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Lumina.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    public int HttpPort => _config.GetValue("Lumina:HttpPort", 8096);
    public int DiscoveryUdpPort => _config.GetValue("Lumina:DiscoveryUdpPort", 7359);

    public async Task<string> GetOrCreateSettingAsync(string key, Func<string> defaultFactory)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var existing = await db.AppSettings.FindAsync(key);
        if (existing != null && !string.IsNullOrEmpty(existing.Value))
            return existing.Value;

        var val = defaultFactory();
        if (existing == null)
            db.AppSettings.Add(new AppSetting { Key = key, Value = val });
        else
            existing.Value = val;
        await db.SaveChangesAsync();
        return val;
    }

    public async Task<string> GetJwtSecretAsync()
    {
        var fromConfig = _config["Lumina:JwtSecret"];
        if (!string.IsNullOrWhiteSpace(fromConfig) && fromConfig.Length >= 32)
            return fromConfig;

        return await GetOrCreateSettingAsync("JwtSecret", () =>
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));
    }

    public async Task<string> GetServerIdAsync()
    {
        return await GetOrCreateSettingAsync("ServerId", () => Guid.NewGuid().ToString("N"));
    }

    public async Task<SettingsDto> GetSettingsAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var map = await db.AppSettings.ToDictionaryAsync(s => s.Key, s => s.Value);

        string Get(string k, string fallback) =>
            map.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

        var defaultFfmpeg = ResolveBundledTool("ffmpeg", "ffmpeg.exe") ?? "ffmpeg";
        var defaultFfprobe = ResolveBundledTool("ffmpeg", "ffprobe.exe") ?? "ffprobe";
        var defaultEsrgan = ResolveBundledTool("realesrgan", "realesrgan-ncnn-vulkan.exe") ?? "realesrgan-ncnn-vulkan";
        var defaultLlamaServer = ResolveBundledTool("llama", "llama-server.exe") ?? Path.Combine(AppRootDir, "tools", "llama", "llama-server.exe");
        var defaultSlmModel = ResolveFirstGgufModel() ?? Path.Combine(AppRootDir, "tools", "models", "qwen2.5-3b-instruct-q4_k_m.gguf");

        var chunkStr = Get("AiChunkSeconds", "20");
        if (!int.TryParse(chunkStr, out var chunkSeconds) || chunkSeconds < 5) chunkSeconds = 20;

        var slmEnabledDefault = File.Exists(defaultLlamaServer) && File.Exists(defaultSlmModel);
        var slmEnabled = map.TryGetValue("SlmEnabled", out var slmFlag)
            ? bool.TryParse(slmFlag, out var b) && b
            : slmEnabledDefault;

        return new SettingsDto(
            ServerName: Get("ServerName", $"{Environment.MachineName} Lumina"),
            ManagedOutputDir: Get("ManagedOutputDir", DefaultManagedOutputDir),
            FfmpegPath: Get("FfmpegPath", defaultFfmpeg),
            FfprobePath: Get("FfprobePath", defaultFfprobe),
            RealEsrganPath: Get("RealEsrganPath", defaultEsrgan),
            TmdbApiKey: map.TryGetValue("TmdbApiKey", out var tmdb) ? tmdb : string.Empty,
            HardwareAccelMode: Get("HardwareAccelMode", "nvenc"),
            AiChunkSeconds: chunkSeconds,
            SlmEnabled: slmEnabled,
            SlmServerPath: Get("SlmServerPath", defaultLlamaServer),
            SlmModelPath: Get("SlmModelPath", defaultSlmModel),
            SlmEndpointUrl: map.TryGetValue("SlmEndpointUrl", out var ep) ? ep : string.Empty,
            SlmModelName: Get("SlmModelName", "qwen2.5:3b")
        );
    }

    private string? ResolveFirstGgufModel()
    {
        var modelsDir = Path.Combine(AppRootDir, "tools", "models");
        if (!Directory.Exists(modelsDir)) return null;
        return Directory.GetFiles(modelsDir, "*.gguf").OrderBy(f => f).FirstOrDefault();
    }

    public async Task<SettingsDto> UpdateSettingsAsync(UpdateSettingsRequest req)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();

        async Task Set(string key, string? val)
        {
            if (val is null) return;
            var existing = await db.AppSettings.FindAsync(key);
            if (existing == null)
                db.AppSettings.Add(new AppSetting { Key = key, Value = val.Trim() });
            else
                existing.Value = val.Trim();
        }

        await Set("ServerName", req.ServerName);
        if (!string.IsNullOrWhiteSpace(req.ManagedOutputDir))
        {
            Directory.CreateDirectory(req.ManagedOutputDir.Trim());
            await Set("ManagedOutputDir", req.ManagedOutputDir);
        }
        await Set("FfmpegPath", req.FfmpegPath);
        await Set("FfprobePath", req.FfprobePath);
        await Set("RealEsrganPath", req.RealEsrganPath);
        await Set("TmdbApiKey", req.TmdbApiKey);
        await Set("HardwareAccelMode", req.HardwareAccelMode);
        if (req.AiChunkSeconds.HasValue)
            await Set("AiChunkSeconds", Math.Clamp(req.AiChunkSeconds.Value, 5, 120).ToString());
        if (req.SlmEnabled.HasValue)
            await Set("SlmEnabled", req.SlmEnabled.Value.ToString());
        await Set("SlmServerPath", req.SlmServerPath);
        await Set("SlmModelPath", req.SlmModelPath);
        await Set("SlmEndpointUrl", req.SlmEndpointUrl);
        await Set("SlmModelName", req.SlmModelName);

        await db.SaveChangesAsync();
        InvalidateToolCache();
        return await GetSettingsAsync();
    }

    public void InvalidateToolCache() => _toolStatusCachedAt = DateTime.MinValue;

    private string? ResolveBundledTool(string folder, string exeName)
    {
        var path = Path.Combine(AppRootDir, "tools", folder, exeName);
        return File.Exists(path) ? path : null;
    }

    public async Task<ToolStatusDto> GetToolStatusAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && _cachedToolStatus != null && (DateTime.UtcNow - _toolStatusCachedAt) < TimeSpan.FromMinutes(2))
            return _cachedToolStatus;

        await _toolProbeLock.WaitAsync();
        try
        {
            if (!forceRefresh && _cachedToolStatus != null && (DateTime.UtcNow - _toolStatusCachedAt) < TimeSpan.FromMinutes(2))
                return _cachedToolStatus;

            var settings = await GetSettingsAsync();
            var ffmpegOk = await ProbeCommandAsync(settings.FfmpegPath, "-version");
            var ffprobeOk = await ProbeCommandAsync(settings.FfprobePath, "-version");

            var nvencOk = false;
            if (ffmpegOk)
            {
                var enc = await ProcessRunner.RunCaptureAsync(settings.FfmpegPath, "-hide_banner -encoders", TimeSpan.FromSeconds(10));
                nvencOk = enc.ExitCode == 0 && enc.StdOut.Contains("h264_nvenc", StringComparison.OrdinalIgnoreCase);
            }

            var esrganAvailable = File.Exists(settings.RealEsrganPath) ||
                                  await ProbeCommandAsync(settings.RealEsrganPath, "-h");
            var models = new List<string>();
            if (File.Exists(settings.RealEsrganPath))
            {
                var modelsDir = Path.Combine(Path.GetDirectoryName(settings.RealEsrganPath)!, "models");
                if (Directory.Exists(modelsDir))
                {
                    models = Directory.GetFiles(modelsDir, "*.param")
                        .Select(Path.GetFileNameWithoutExtension)
                        .Where(m => !string.IsNullOrWhiteSpace(m))
                        .Cast<string>()
                        .OrderBy(m => m)
                        .ToList();
                }
            }

            string? gpuName = null;
            try
            {
                var gpu = await ProcessRunner.RunCaptureAsync("nvidia-smi", "--query-gpu=name --format=csv,noheader", TimeSpan.FromSeconds(5));
                if (gpu.ExitCode == 0 && !string.IsNullOrWhiteSpace(gpu.StdOut))
                    gpuName = gpu.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            }
            catch { /* nvidia-smi optional */ }

            var hasExternalSlm = !string.IsNullOrWhiteSpace(settings.SlmEndpointUrl);
            var hasLocalSlm = File.Exists(settings.SlmServerPath) && File.Exists(settings.SlmModelPath);
            var slmAvailable = hasExternalSlm || hasLocalSlm;
            var slmLabel = hasExternalSlm
                ? $"External ({settings.SlmModelName})"
                : hasLocalSlm
                    ? $"Local llama.cpp ({Path.GetFileNameWithoutExtension(settings.SlmModelPath)})"
                    : "Not installed (run setup-slm.cmd or set Ollama URL)";

            _cachedToolStatus = new ToolStatusDto(
                FfmpegAvailable: ffmpegOk,
                FfmpegPath: settings.FfmpegPath,
                FfprobeAvailable: ffprobeOk,
                NvencAvailable: nvencOk,
                RealEsrganAvailable: esrganAvailable && models.Count > 0,
                RealEsrganPath: settings.RealEsrganPath,
                AvailableModels: models,
                GpuName: gpuName,
                SlmAvailable: slmAvailable,
                SlmStatusLabel: slmLabel
            );
            _toolStatusCachedAt = DateTime.UtcNow;
            return _cachedToolStatus;
        }
        finally
        {
            _toolProbeLock.Release();
        }
    }

    private static async Task<bool> ProbeCommandAsync(string exe, string args)
    {
        try
        {
            var res = await ProcessRunner.RunCaptureAsync(exe, args, TimeSpan.FromSeconds(5));
            // realesrgan-ncnn-vulkan -h may exit with non-zero while printing help text
            return res.ExitCode == 0 || !string.IsNullOrWhiteSpace(res.StdErr) || !string.IsNullOrWhiteSpace(res.StdOut);
        }
        catch
        {
            return false;
        }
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
                    {
                        urls.Add($"http://{ua.Address}:{HttpPort}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not enumerate LAN interfaces");
        }

        if (urls.Count == 0)
            urls.Add($"http://localhost:{HttpPort}");

        return urls.Distinct().ToList();
    }
}
