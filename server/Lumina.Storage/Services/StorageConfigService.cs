using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Lumina.Storage.Core;

namespace Lumina.Storage.Services;

public class StorageShareRootConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public bool ReadOnly { get; set; }
}

public class StorageConfigData
{
    public string NodeId { get; set; } = Guid.NewGuid().ToString("N");
    public string NodeName { get; set; } = $"{Environment.MachineName} Storage";
    public string PairingKey { get; set; } = string.Empty;
    public string ManagedOutputDir { get; set; } = string.Empty;
    public string? CustomFfmpegPath { get; set; }
    public string? CustomFfprobePath { get; set; }
    public List<StorageShareRootConfig> ShareRoots { get; set; } = [];
}

public record UpdateStorageNodeConfigRequest(
    string? NodeName = null,
    string? ManagedOutputDir = null);

public record AddShareRootRequest(
    string Name,
    string Path,
    bool ReadOnly = false);

public class StorageConfigService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IConfiguration _config;
    private readonly Lock _lock = new();
    private StorageConfigData _data;
    private int _activeTransfers;
    private StorageTelemetryDto? _cachedTelemetry;
    private DateTime _telemetryCachedAt = DateTime.MinValue;
    private List<string>? _cachedLanUrls;
    private DateTime _lanUrlsCachedAt = DateTime.MinValue;
    private readonly Dictionary<string, bool> _toolAvailableCache = new(StringComparer.OrdinalIgnoreCase);

    public event Action? ShareRootsChanged;

    public string AppRootDir { get; }
    public string DataDir { get; }
    public string DefaultManagedOutputDir { get; }
    public string ConfigFilePath { get; }

    public int HttpPort => _config.GetValue("LuminaStorage:HttpPort", 8098);
    public int DiscoveryUdpPort => _config.GetValue("LuminaStorage:DiscoveryUdpPort", 7361);

    public StorageConfigService(IConfiguration config)
    {
        _config = config;
        AppRootDir = FindRepoRoot(Directory.GetCurrentDirectory()) ?? FindRepoRoot(AppContext.BaseDirectory) ?? AppContext.BaseDirectory;

        var configuredData = config["LuminaStorage:DataDir"];
        DataDir = string.IsNullOrWhiteSpace(configuredData)
            ? Path.Combine(AppContext.BaseDirectory, "storage-data")
            : configuredData;

        var configuredOut = config["LuminaStorage:ManagedOutputDir"];
        DefaultManagedOutputDir = string.IsNullOrWhiteSpace(configuredOut)
            ? Path.Combine(DataDir, "upscaled")
            : configuredOut;

        ConfigFilePath = Path.Combine(DataDir, "storage-config.json");

        Directory.CreateDirectory(DataDir);
        _data = LoadOrInitialize();
        Directory.CreateDirectory(GetManagedOutputDir());
    }

    public int ActiveTransfers => Volatile.Read(ref _activeTransfers);

    public IDisposable BeginTransfer()
    {
        Interlocked.Increment(ref _activeTransfers);
        return new TransferLease(() => Interlocked.Decrement(ref _activeTransfers));
    }

    public StorageConfigData GetConfigSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.Deserialize<StorageConfigData>(JsonSerializer.Serialize(_data, JsonOpts), JsonOpts)!;
        }
    }

    public string GetPairingKey()
    {
        lock (_lock)
        {
            return _data.PairingKey;
        }
    }

    public string RegeneratePairingKey()
    {
        lock (_lock)
        {
            _data.PairingKey = GeneratePairingKey();
            SaveLocked();
            return _data.PairingKey;
        }
    }

    public string GetManagedOutputDir()
    {
        lock (_lock)
        {
            return string.IsNullOrWhiteSpace(_data.ManagedOutputDir)
                ? DefaultManagedOutputDir
                : _data.ManagedOutputDir;
        }
    }

    public StorageConfigData UpdateNodeSettings(string? nodeName, string? managedOutputDir)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(nodeName))
                _data.NodeName = nodeName.Trim();

            if (!string.IsNullOrWhiteSpace(managedOutputDir))
            {
                var normalized = StoragePathGuard.NormalizePath(managedOutputDir);
                Directory.CreateDirectory(normalized);
                _data.ManagedOutputDir = normalized;
            }

            SaveLocked();
            _cachedTelemetry = null;
            _telemetryCachedAt = DateTime.MinValue;
            _toolAvailableCache.Clear();
            return GetConfigSnapshot();
        }
    }

    public StorageShareRootDto AddShareRoot(string name, string path, bool readOnly)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Name and Path are required.");

        var normalized = StoragePathGuard.NormalizePath(path);
        if (!Directory.Exists(normalized))
            throw new DirectoryNotFoundException($"Directory does not exist: {normalized}");

        StorageShareRootDto dto;
        lock (_lock)
        {
            var existing = _data.ShareRoots.FirstOrDefault(r => string.Equals(
                StoragePathGuard.NormalizePath(r.Path),
                normalized,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

            if (existing is not null)
            {
                existing.Name = name.Trim();
                existing.ReadOnly = readOnly;
                SaveLocked();
                _cachedTelemetry = null;
                _telemetryCachedAt = DateTime.MinValue;
                dto = ToDto(existing);
            }
            else
            {
                var root = new StorageShareRootConfig
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    Name = name.Trim(),
                    Path = normalized,
                    ReadOnly = readOnly
                };
                _data.ShareRoots.Add(root);
                SaveLocked();
                _cachedTelemetry = null;
                _telemetryCachedAt = DateTime.MinValue;
                dto = ToDto(root);
            }
        }
        ShareRootsChanged?.Invoke();
        return dto;
    }

    public bool RemoveShareRoot(string id)
    {
        bool removed;
        lock (_lock)
        {
            removed = _data.ShareRoots.RemoveAll(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                SaveLocked();
                _cachedTelemetry = null;
                _telemetryCachedAt = DateTime.MinValue;
            }
        }
        if (removed) ShareRootsChanged?.Invoke();
        return removed;
    }

    public List<(string Id, string Path)> GetShareRootEntries()
    {
        lock (_lock)
        {
            return _data.ShareRoots.Select(r => (r.Id, r.Path)).ToList();
        }
    }

    public List<StorageShareRootDto> GetShareRootDtos()
    {
        List<StorageShareRootConfig> copy;
        lock (_lock)
        {
            copy = [.. _data.ShareRoots];
        }
        return copy.Select(ToDto).ToList();
    }

    public (string FfmpegPath, string FfprobePath) GetToolPaths()
    {
        var cfg = GetConfigSnapshot();
        var ffmpeg = !string.IsNullOrWhiteSpace(cfg.CustomFfmpegPath)
            ? cfg.CustomFfmpegPath
            : ResolveBundledTool("ffmpeg", "ffmpeg.exe") ?? "ffmpeg";
        var ffprobe = !string.IsNullOrWhiteSpace(cfg.CustomFfprobePath)
            ? cfg.CustomFfprobePath
            : ResolveBundledTool("ffmpeg", "ffprobe.exe") ?? "ffprobe";
        return (ffmpeg, ffprobe);
    }

    public StorageTelemetryDto GetTelemetry(long latestChangeSeq)
    {
        if (_cachedTelemetry is not null && DateTime.UtcNow - _telemetryCachedAt < TimeSpan.FromSeconds(30))
        {
            return _cachedTelemetry with
            {
                ActiveTransfers = ActiveTransfers,
                LatestChangeSeq = latestChangeSeq
            };
        }

        var cfg = GetConfigSnapshot();
        var roots = GetShareRootDtos();
        var drives = StorageMediaInspector.ProbeDrives();
        var (ffmpegPath, ffprobePath) = GetToolPaths();

        var totalFree = drives.Sum(d => d.FreeBytes);
        var totalCap = drives.Sum(d => d.TotalBytes);

        var telemetry = new StorageTelemetryDto(
            NodeId: cfg.NodeId,
            NodeName: cfg.NodeName,
            Version: "1.0.0",
            Online: true,
            FfprobeAvailable: IsToolAvailable(ffprobePath),
            FfmpegAvailable: IsToolAvailable(ffmpegPath),
            TotalFreeBytes: totalFree,
            TotalCapacityBytes: totalCap,
            ShareRootCount: roots.Count,
            ActiveTransfers: ActiveTransfers,
            LatestChangeSeq: latestChangeSeq,
            Drives: drives,
            ShareRoots: roots,
            LanUrls: GetLanUrls());

        _cachedTelemetry = telemetry;
        _telemetryCachedAt = DateTime.UtcNow;
        return telemetry;
    }

    public List<string> GetLanUrls()
    {
        if (_cachedLanUrls is not null && DateTime.UtcNow - _lanUrlsCachedAt < TimeSpan.FromSeconds(60))
            return _cachedLanUrls;

        List<string> urls = [];
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                var desc = ni.Description.ToLowerInvariant();
                if (desc.Contains("virtual") || desc.Contains("vethernet") || desc.Contains("vpn") || desc.Contains("nordlynx"))
                    continue;

                foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr.Address))
                        urls.Add($"http://{addr.Address}:{HttpPort}");
                }
            }
        }
        catch { }

        if (urls.Count == 0)
            urls.Add($"http://localhost:{HttpPort}");

        _cachedLanUrls = urls.Distinct().ToList();
        _lanUrlsCachedAt = DateTime.UtcNow;
        return _cachedLanUrls;
    }

    private static StorageShareRootDto ToDto(StorageShareRootConfig r)
    {
        var (free, total) = StorageMediaInspector.TryGetDriveSpace(r.Path);
        return new StorageShareRootDto(r.Id, r.Name, r.Path, r.ReadOnly, free, total);
    }

    private StorageConfigData LoadOrInitialize()
    {
        StorageConfigData? loaded = null;
        if (File.Exists(ConfigFilePath))
        {
            try
            {
                loaded = JsonSerializer.Deserialize<StorageConfigData>(File.ReadAllText(ConfigFilePath), JsonOpts);
            }
            catch { }
        }

        loaded ??= new StorageConfigData();

        var configuredKey = _config["LuminaStorage:PairingKey"];
        if (!string.IsNullOrWhiteSpace(configuredKey))
            loaded.PairingKey = configuredKey.Trim();
        else if (string.IsNullOrWhiteSpace(loaded.PairingKey))
            loaded.PairingKey = GeneratePairingKey();

        if (string.IsNullOrWhiteSpace(loaded.ManagedOutputDir))
            loaded.ManagedOutputDir = DefaultManagedOutputDir;

        // Optional pre-configured ShareRoots from appsettings / test config
        var initRoot = _config["LuminaStorage:InitialShareRoot"];
        if (!string.IsNullOrWhiteSpace(initRoot) && Directory.Exists(initRoot) && loaded.ShareRoots.Count == 0)
        {
            loaded.ShareRoots.Add(new StorageShareRootConfig
            {
                Name = "Media",
                Path = StoragePathGuard.NormalizePath(initRoot),
                ReadOnly = false
            });
        }

        _data = loaded;
        SaveLocked();
        return _data;
    }

    private void SaveLocked()
    {
        File.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(_data, JsonOpts));
    }

    private string? ResolveBundledTool(string subDir, string exeName)
    {
        var baseName = Path.GetFileNameWithoutExtension(exeName);
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "tools", subDir, exeName),
            Path.Combine(AppContext.BaseDirectory, "tools", subDir, baseName),
            Path.Combine(AppRootDir, "tools", subDir, exeName),
            Path.Combine(AppRootDir, "tools", subDir, baseName)
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private bool IsToolAvailable(string pathOrName)
    {
        lock (_lock)
        {
            if (_toolAvailableCache.TryGetValue(pathOrName, out var cached))
                return cached;
        }

        var found = File.Exists(pathOrName);
        if (!found)
        {
            var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (File.Exists(Path.Combine(dir, pathOrName)) || File.Exists(Path.Combine(dir, pathOrName + ".exe")))
                {
                    found = true;
                    break;
                }
            }
        }

        lock (_lock)
        {
            _toolAvailableCache[pathOrName] = found;
        }
        return found;
    }

    private static string GeneratePairingKey() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static string? FindRepoRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Lumina.sln")))
                return dir.FullName;
        }
        return null;
    }

    private sealed class TransferLease(Action onDispose) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                onDispose();
        }
    }
}
