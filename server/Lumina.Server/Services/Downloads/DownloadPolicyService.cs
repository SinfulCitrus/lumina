using System.Globalization;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Services.Downloads;

public class DownloadPolicyService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SettingsService _settings;
    private DownloadPolicyDto? _cachedPolicy;
    private string? _cachedHomeIpHash;
    private bool _homeIpHashLoaded;

    public string DefaultStagingDir { get; }
    public string TorrentsMetaDir { get; }
    public string EngineCacheDir { get; }

    public DownloadPolicyService(IServiceScopeFactory scopeFactory, SettingsService settings)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;

        var downloadsRoot = Path.Combine(settings.DataDir, "downloads");
        DefaultStagingDir = Path.Combine(downloadsRoot, "staging");
        TorrentsMetaDir = Path.Combine(downloadsRoot, "torrents");
        EngineCacheDir = Path.Combine(downloadsRoot, "engine");

        Directory.CreateDirectory(DefaultStagingDir);
        Directory.CreateDirectory(TorrentsMetaDir);
        Directory.CreateDirectory(EngineCacheDir);
    }

    public async Task<DownloadPolicyDto> GetPolicyAsync(CancellationToken ct = default)
    {
        if (_cachedPolicy is not null)
            return _cachedPolicy;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var map = await db.AppSettings
            .AsNoTracking()
            .Where(s => s.Key.StartsWith("Dl"))
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);

        string Str(string k, string fallback) =>
            map.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
        bool Bool(string k, bool fallback) =>
            map.TryGetValue(k, out var v) && bool.TryParse(v, out var b) ? b : fallback;
        int Int(string k, int fallback) =>
            map.TryGetValue(k, out var v) && int.TryParse(v, out var n) ? n : fallback;
        double Dbl(string k, double fallback) =>
            map.TryGetValue(k, out var v) && double.TryParse(v, CultureInfo.InvariantCulture, out var d) ? d : fallback;

        Guid? defaultLibId = map.TryGetValue("DlDefaultTargetLibraryId", out var libStr) && Guid.TryParse(libStr, out var g)
            ? g
            : null;

        var transferMode = map.TryGetValue("DlTransferMode", out var tmStr) && Enum.TryParse<DownloadTransferMode>(tmStr, true, out var tm)
            ? tm
            : DownloadTransferMode.Hardlink;

        var defaultYtDlp = ResolveBundledYtDlp();
        var ytDlpPath = Str("DlYtDlpPath", defaultYtDlp);
        var ytDlpAvailable = File.Exists(ytDlpPath);

        var stagingDir = Str("DlStagingDir", DefaultStagingDir);
        try { Directory.CreateDirectory(stagingDir); } catch { /* validated on use */ }

        _cachedPolicy = new DownloadPolicyDto(
            // Security & Privacy (Priority #1 — safe fail-closed defaults)
            RequireVpnForTorrents: Bool("DlRequireVpnForTorrents", true),
            VpnInterfaceName: Str("DlVpnInterfaceName", "auto"),
            EnableExternalIpCheck: Bool("DlEnableExternalIpCheck", true),
            HasHomeIpGuard: map.TryGetValue("DlHomeIpHash", out var h) && !string.IsNullOrWhiteSpace(h),
            ForceTorrentEncryption: Bool("DlForceTorrentEncryption", true),
            DisableUpnpOnVpn: Bool("DlDisableUpnpOnVpn", true),
            DisableLpdOnVpn: Bool("DlDisableLpdOnVpn", true),
            DisableIpv6Torrents: Bool("DlDisableIpv6Torrents", true),
            RandomizeListenPort: Bool("DlRandomizeListenPort", true),
            BlockDangerousExtensions: Bool("DlBlockDangerousExtensions", true),
            ScanWithDefenderBeforeImport: Bool("DlScanWithDefenderBeforeImport", false),
            ZeroHistoryMode: Bool("DlZeroHistoryMode", false),

            // Queue & Storage
            StagingDir: stagingDir,
            DefaultTargetLibraryId: defaultLibId,
            MaxConcurrentDownloads: Math.Clamp(Int("DlMaxConcurrentDownloads", 3), 1, 10),
            MinFreeDiskGb: Math.Clamp(Int("DlMinFreeDiskGb", 10), 1, 500),
            WatchFolderPath: map.TryGetValue("DlWatchFolderPath", out var wf) ? wf : string.Empty,
            WatchFolderEnabled: Bool("DlWatchFolderEnabled", false),

            // Bandwidth & Schedule
            IsQueuePaused: Bool("DlIsQueuePaused", false),
            MaxDownloadSpeedKbps: Math.Max(0, Int("DlMaxDownloadSpeedKbps", 0)),
            MaxUploadSpeedKbps: Math.Max(0, Int("DlMaxUploadSpeedKbps", 0)),
            ScheduleEnabled: Bool("DlScheduleEnabled", false),
            ScheduleStart: Str("DlScheduleStart", "01:00"),
            ScheduleEnd: Str("DlScheduleEnd", "07:00"),
            DaytimeThrottleKbps: Math.Max(0, Int("DlDaytimeThrottleKbps", 0)),

            // Torrent Engine & Seeding
            DefaultTorrentBackend: Str("DlDefaultTorrentBackend", "BuiltIn"),
            ListenPort: Math.Clamp(Int("DlListenPort", 55123), 1024, 65535),
            EnableDht: Bool("DlEnableDht", true),
            MaxSeedRatio: Dbl("DlMaxSeedRatio", 0.0),
            MaxSeedMinutes: Int("DlMaxSeedMinutes", 0),
            AutoDeleteStagingAfterSeed: Bool("DlAutoDeleteStagingAfterSeed", true),
            SequentialByDefault: Bool("DlSequentialByDefault", false),

            // qBittorrent Bridge
            QBittorrentUrl: Str("DlQBittorrentUrl", "http://127.0.0.1:8080"),
            QBittorrentUsername: Str("DlQBittorrentUsername", "admin"),
            HasQBittorrentPassword: map.TryGetValue("DlQBittorrentPassword", out var qp) && !string.IsNullOrWhiteSpace(qp),
            QBittorrentCategory: Str("DlQBittorrentCategory", "lumina"),
            QBittorrentPathMappingFrom: map.TryGetValue("DlQBittorrentPathMappingFrom", out var pf) ? pf : string.Empty,
            QBittorrentPathMappingTo: map.TryGetValue("DlQBittorrentPathMappingTo", out var pt) ? pt : string.Empty,

            // Post-Download Automation
            AutoImportOnComplete: Bool("DlAutoImportOnComplete", true),
            TransferMode: transferMode,
            CreateSubfolderPerDownload: Bool("DlCreateSubfolderPerDownload", true),
            FilterJunkFiles: Bool("DlFilterJunkFiles", true),
            MinVideoSizeMb: Math.Clamp(Int("DlMinVideoSizeMb", 25), 0, 2048),
            KeepSubtitles: Bool("DlKeepSubtitles", true),
            ExtractZipArchives: Bool("DlExtractZipArchives", true),
            CleanEmptyStagingDirs: Bool("DlCleanEmptyStagingDirs", true),
            AutoScanLibrary: Bool("DlAutoScanLibrary", true),
            AutoAiClassify: Bool("DlAutoAiClassify", false),
            AutoUpscaleEnabled: Bool("DlAutoUpscaleEnabled", false),
            AutoUpscalePresetId: map.TryGetValue("DlAutoUpscalePresetId", out var up) && !string.IsNullOrWhiteSpace(up) ? up : null,
            AutoUpscaleMaxSourceHeight: Math.Clamp(Int("DlAutoUpscaleMaxSourceHeight", 720), 360, 2160),

            // Web Video (yt-dlp)
            YtDlpPath: ytDlpPath,
            YtDlpAvailable: ytDlpAvailable,
            YtDlpDefaultQuality: Str("DlYtDlpDefaultQuality", "best"),
            YtDlpPreferredContainer: Str("DlYtDlpPreferredContainer", "mp4"));
        return _cachedPolicy;
    }

    public async Task<string?> GetHomeIpHashAsync(CancellationToken ct = default)
    {
        if (_homeIpHashLoaded)
            return _cachedHomeIpHash;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var row = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == "DlHomeIpHash", ct);
        _cachedHomeIpHash = string.IsNullOrWhiteSpace(row?.Value) ? null : row.Value;
        _homeIpHashLoaded = true;
        return _cachedHomeIpHash;
    }

    public async Task SetHomeIpHashAsync(string? plainIp, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var row = await db.AppSettings.FindAsync(["DlHomeIpHash"], ct);
        var hashed = string.IsNullOrWhiteSpace(plainIp) ? string.Empty : SecretProtector.HashIp(plainIp);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = "DlHomeIpHash", Value = hashed });
        else row.Value = hashed;
        await db.SaveChangesAsync(ct);
        _cachedHomeIpHash = string.IsNullOrWhiteSpace(hashed) ? null : hashed;
        _homeIpHashLoaded = true;
        _cachedPolicy = null;
    }

    public async Task<string> GetQBittorrentPasswordAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
        var row = await db.AppSettings.FindAsync(["DlQBittorrentPassword"], ct);
        return SecretProtector.Unprotect(row?.Value);
    }

    public async Task<DownloadPolicyDto> UpdatePolicyAsync(UpdateDownloadPolicyRequest req, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();

        async Task Set(string key, string value)
        {
            var row = await db.AppSettings.FindAsync([key], ct);
            if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = value });
            else row.Value = value;
        }

        if (req.RequireVpnForTorrents.HasValue) await Set("DlRequireVpnForTorrents", req.RequireVpnForTorrents.Value.ToString());
        if (req.VpnInterfaceName is not null) await Set("DlVpnInterfaceName", string.IsNullOrWhiteSpace(req.VpnInterfaceName) ? "auto" : req.VpnInterfaceName.Trim());
        if (req.EnableExternalIpCheck.HasValue) await Set("DlEnableExternalIpCheck", req.EnableExternalIpCheck.Value.ToString());
        if (req.ForceTorrentEncryption.HasValue) await Set("DlForceTorrentEncryption", req.ForceTorrentEncryption.Value.ToString());
        if (req.DisableUpnpOnVpn.HasValue) await Set("DlDisableUpnpOnVpn", req.DisableUpnpOnVpn.Value.ToString());
        if (req.DisableLpdOnVpn.HasValue) await Set("DlDisableLpdOnVpn", req.DisableLpdOnVpn.Value.ToString());
        if (req.DisableIpv6Torrents.HasValue) await Set("DlDisableIpv6Torrents", req.DisableIpv6Torrents.Value.ToString());
        if (req.RandomizeListenPort.HasValue) await Set("DlRandomizeListenPort", req.RandomizeListenPort.Value.ToString());
        if (req.BlockDangerousExtensions.HasValue) await Set("DlBlockDangerousExtensions", req.BlockDangerousExtensions.Value.ToString());
        if (req.ScanWithDefenderBeforeImport.HasValue) await Set("DlScanWithDefenderBeforeImport", req.ScanWithDefenderBeforeImport.Value.ToString());
        if (req.ZeroHistoryMode.HasValue) await Set("DlZeroHistoryMode", req.ZeroHistoryMode.Value.ToString());

        if (!string.IsNullOrWhiteSpace(req.StagingDir))
        {
            var dir = req.StagingDir.Trim();
            Directory.CreateDirectory(dir);
            await Set("DlStagingDir", dir);
        }
        if (req.ClearDefaultTargetLibrary) await Set("DlDefaultTargetLibraryId", string.Empty);
        else if (req.DefaultTargetLibraryId.HasValue) await Set("DlDefaultTargetLibraryId", req.DefaultTargetLibraryId.Value.ToString());
        if (req.MaxConcurrentDownloads.HasValue) await Set("DlMaxConcurrentDownloads", Math.Clamp(req.MaxConcurrentDownloads.Value, 1, 10).ToString());
        if (req.MinFreeDiskGb.HasValue) await Set("DlMinFreeDiskGb", Math.Clamp(req.MinFreeDiskGb.Value, 1, 500).ToString());
        if (req.WatchFolderPath is not null) await Set("DlWatchFolderPath", req.WatchFolderPath.Trim());
        if (req.WatchFolderEnabled.HasValue) await Set("DlWatchFolderEnabled", req.WatchFolderEnabled.Value.ToString());

        if (req.IsQueuePaused.HasValue) await Set("DlIsQueuePaused", req.IsQueuePaused.Value.ToString());
        if (req.MaxDownloadSpeedKbps.HasValue) await Set("DlMaxDownloadSpeedKbps", Math.Max(0, req.MaxDownloadSpeedKbps.Value).ToString());
        if (req.MaxUploadSpeedKbps.HasValue) await Set("DlMaxUploadSpeedKbps", Math.Max(0, req.MaxUploadSpeedKbps.Value).ToString());
        if (req.ScheduleEnabled.HasValue) await Set("DlScheduleEnabled", req.ScheduleEnabled.Value.ToString());
        if (!string.IsNullOrWhiteSpace(req.ScheduleStart)) await Set("DlScheduleStart", req.ScheduleStart.Trim());
        if (!string.IsNullOrWhiteSpace(req.ScheduleEnd)) await Set("DlScheduleEnd", req.ScheduleEnd.Trim());
        if (req.DaytimeThrottleKbps.HasValue) await Set("DlDaytimeThrottleKbps", Math.Max(0, req.DaytimeThrottleKbps.Value).ToString());

        if (!string.IsNullOrWhiteSpace(req.DefaultTorrentBackend)) await Set("DlDefaultTorrentBackend", req.DefaultTorrentBackend.Trim());
        if (req.ListenPort.HasValue) await Set("DlListenPort", Math.Clamp(req.ListenPort.Value, 1024, 65535).ToString());
        if (req.EnableDht.HasValue) await Set("DlEnableDht", req.EnableDht.Value.ToString());
        if (req.MaxSeedRatio.HasValue) await Set("DlMaxSeedRatio", req.MaxSeedRatio.Value.ToString(CultureInfo.InvariantCulture));
        if (req.MaxSeedMinutes.HasValue) await Set("DlMaxSeedMinutes", req.MaxSeedMinutes.Value.ToString());
        if (req.AutoDeleteStagingAfterSeed.HasValue) await Set("DlAutoDeleteStagingAfterSeed", req.AutoDeleteStagingAfterSeed.Value.ToString());
        if (req.SequentialByDefault.HasValue) await Set("DlSequentialByDefault", req.SequentialByDefault.Value.ToString());

        if (req.QBittorrentUrl is not null) await Set("DlQBittorrentUrl", req.QBittorrentUrl.Trim().TrimEnd('/'));
        if (req.QBittorrentUsername is not null) await Set("DlQBittorrentUsername", req.QBittorrentUsername.Trim());
        if (req.QBittorrentPassword is not null) await Set("DlQBittorrentPassword", SecretProtector.Protect(req.QBittorrentPassword));
        if (req.QBittorrentCategory is not null) await Set("DlQBittorrentCategory", req.QBittorrentCategory.Trim());
        if (req.QBittorrentPathMappingFrom is not null) await Set("DlQBittorrentPathMappingFrom", req.QBittorrentPathMappingFrom.Trim());
        if (req.QBittorrentPathMappingTo is not null) await Set("DlQBittorrentPathMappingTo", req.QBittorrentPathMappingTo.Trim());

        if (req.AutoImportOnComplete.HasValue) await Set("DlAutoImportOnComplete", req.AutoImportOnComplete.Value.ToString());
        if (req.TransferMode.HasValue) await Set("DlTransferMode", req.TransferMode.Value.ToString());
        if (req.CreateSubfolderPerDownload.HasValue) await Set("DlCreateSubfolderPerDownload", req.CreateSubfolderPerDownload.Value.ToString());
        if (req.FilterJunkFiles.HasValue) await Set("DlFilterJunkFiles", req.FilterJunkFiles.Value.ToString());
        if (req.MinVideoSizeMb.HasValue) await Set("DlMinVideoSizeMb", Math.Clamp(req.MinVideoSizeMb.Value, 0, 2048).ToString());
        if (req.KeepSubtitles.HasValue) await Set("DlKeepSubtitles", req.KeepSubtitles.Value.ToString());
        if (req.ExtractZipArchives.HasValue) await Set("DlExtractZipArchives", req.ExtractZipArchives.Value.ToString());
        if (req.CleanEmptyStagingDirs.HasValue) await Set("DlCleanEmptyStagingDirs", req.CleanEmptyStagingDirs.Value.ToString());
        if (req.AutoScanLibrary.HasValue) await Set("DlAutoScanLibrary", req.AutoScanLibrary.Value.ToString());
        if (req.AutoAiClassify.HasValue) await Set("DlAutoAiClassify", req.AutoAiClassify.Value.ToString());
        if (req.AutoUpscaleEnabled.HasValue) await Set("DlAutoUpscaleEnabled", req.AutoUpscaleEnabled.Value.ToString());
        if (req.AutoUpscalePresetId is not null) await Set("DlAutoUpscalePresetId", req.AutoUpscalePresetId.Trim());
        if (req.AutoUpscaleMaxSourceHeight.HasValue) await Set("DlAutoUpscaleMaxSourceHeight", Math.Clamp(req.AutoUpscaleMaxSourceHeight.Value, 360, 2160).ToString());

        if (!string.IsNullOrWhiteSpace(req.YtDlpPath)) await Set("DlYtDlpPath", req.YtDlpPath.Trim());
        if (!string.IsNullOrWhiteSpace(req.YtDlpDefaultQuality)) await Set("DlYtDlpDefaultQuality", req.YtDlpDefaultQuality.Trim());
        if (!string.IsNullOrWhiteSpace(req.YtDlpPreferredContainer)) await Set("DlYtDlpPreferredContainer", req.YtDlpPreferredContainer.Trim());

        await db.SaveChangesAsync(ct);
        _cachedPolicy = null;
        return await GetPolicyAsync(ct);
    }

    public string ResolveBundledYtDlp()
    {
        var candidate = Path.Combine(_settings.AppRootDir, "tools", "yt-dlp", "yt-dlp.exe");
        return candidate;
    }
}
