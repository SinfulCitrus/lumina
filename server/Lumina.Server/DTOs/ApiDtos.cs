using Lumina.Server.Models;

namespace Lumina.Server.DTOs;

// Auth
public record SetupRequest(string Username, string DisplayName, string Password, string? ServerName);
public record LoginRequest(string Username, string Password);
public record CreateUserRequest(string Username, string DisplayName, string Password, bool IsAdmin, string? AvatarColor);
public record UpdateProfileRequest(string? DisplayName = null, string? AvatarColor = null, string? CurrentPassword = null, string? NewPassword = null);
public record UserDto(Guid Id, string Username, string DisplayName, bool IsAdmin, string AvatarColor, DateTime CreatedAt);
public record AuthResponse(string Token, UserDto User);
public record AuthStatusResponse(bool NeedsSetup, string ServerName, List<ProfileSummaryDto> Profiles);
public record ProfileSummaryDto(Guid Id, string Username, string DisplayName, string AvatarColor, bool IsAdmin);

// System & Settings
public record SystemInfoDto(
    string ServerId,
    string ServerName,
    string Version,
    int HttpPort,
    int DiscoveryUdpPort,
    List<string> LanUrls,
    ToolStatusDto Tools,
    long UpscaledStorageBytes,
    int TotalMediaItems,
    int UpscaledVersionsCount);

public record ToolStatusDto(
    bool FfmpegAvailable,
    string FfmpegPath,
    bool FfprobeAvailable,
    bool NvencAvailable,
    bool RealEsrganAvailable,
    string RealEsrganPath,
    List<string> AvailableModels,
    string? GpuName,
    bool SlmAvailable,
    string SlmStatusLabel);

public record SettingsDto(
    string ServerName,
    string ManagedOutputDir,
    string FfmpegPath,
    string FfprobePath,
    string RealEsrganPath,
    string TmdbApiKey,
    string HardwareAccelMode,
    int AiChunkSeconds,
    bool SlmEnabled,
    string SlmServerPath,
    string SlmModelPath,
    string SlmEndpointUrl,
    string SlmModelName);

public record UpdateSettingsRequest(
    string? ServerName = null,
    string? ManagedOutputDir = null,
    string? FfmpegPath = null,
    string? FfprobePath = null,
    string? RealEsrganPath = null,
    string? TmdbApiKey = null,
    string? HardwareAccelMode = null,
    int? AiChunkSeconds = null,
    bool? SlmEnabled = null,
    string? SlmServerPath = null,
    string? SlmModelPath = null,
    string? SlmEndpointUrl = null,
    string? SlmModelName = null);

// Libraries
public record LibraryDto(
    Guid Id,
    string Name,
    string Path,
    LibraryType Type,
    bool AutoUpscaleEnabled,
    string? DefaultUpscalePreset,
    int AutoUpscaleMaxSourceHeight,
    DateTime? LastScannedAt,
    int ItemCount,
    Guid? StorageNodeId = null,
    string? StorageNodeName = null);

public record CreateLibraryRequest(
    string Name,
    string Path,
    LibraryType Type,
    bool AutoUpscaleEnabled = false,
    string? DefaultUpscalePreset = null,
    int AutoUpscaleMaxSourceHeight = 720,
    Guid? StorageNodeId = null);

public record UpdateLibraryRequest(
    string? Name,
    string? Path,
    bool? AutoUpscaleEnabled,
    string? DefaultUpscalePreset,
    int? AutoUpscaleMaxSourceHeight,
    Guid? StorageNodeId = null);

public record SwitchLibraryTypeRequest(LibraryType Type);

public record DirectoryEntryDto(
    string Name,
    string FullPath,
    int? VideoCount = null,
    bool IsDrive = false,
    long? FreeBytes = null,
    long? TotalBytes = null);

public record BrowseFsResponse(
    string? CurrentPath,
    string? ParentPath,
    List<DirectoryEntryDto> Directories,
    List<DirectoryEntryDto>? Shortcuts = null,
    int CurrentVideoCount = 0,
    List<string>? SampleVideos = null);

public record CreateDirectoryRequest(string ParentPath, string Name, Guid? StorageNodeId = null);

// Media
public record SubtitleTrackDto(int Index, string Language, string Title, string Codec, bool IsExternal, string? ExternalPath);
public record AudioTrackDto(int Index, string Language, string Title, string Codec, int Channels);
public record ChapterDto(string Title, double StartSeconds, double EndSeconds);

public record MediaVersionDto(
    Guid Id,
    string Label,
    bool IsOriginal,
    string? UpscalePreset,
    int Width,
    int Height,
    double FrameRate,
    string VideoCodec,
    string AudioCodec,
    long Bitrate,
    long FileSizeBytes,
    List<SubtitleTrackDto> Subtitles,
    List<AudioTrackDto> AudioTracks,
    List<ChapterDto> Chapters,
    DateTime CreatedAt,
    Guid? StorageNodeId = null,
    string? StorageNodeName = null);

public record WatchProgressDto(
    double PositionSeconds,
    double DurationSeconds,
    bool IsCompleted,
    Guid? PreferredVersionId,
    DateTime LastWatchedAt);

public record MediaItemSummaryDto(
    Guid Id,
    Guid LibraryId,
    LibraryType LibraryType,
    string FolderPath,
    Guid? SeriesId,
    string? SeriesTitle,
    int? SeasonNumber,
    int? EpisodeNumber,
    string Title,
    int? Year,
    double? Rating,
    double DurationSeconds,
    string? PosterUrl,
    string? BackdropUrl,
    bool HasUpscaledVersion,
    int MaxHeight,
    WatchProgressDto? Progress);

public record MediaItemDetailDto(
    Guid Id,
    Guid LibraryId,
    LibraryType LibraryType,
    Guid? SeriesId,
    string? SeriesTitle,
    int? SeasonNumber,
    int? EpisodeNumber,
    string Title,
    string? Overview,
    int? Year,
    double? Rating,
    double DurationSeconds,
    string? PosterUrl,
    string? BackdropUrl,
    List<string> Genres,
    List<MediaVersionDto> Versions,
    WatchProgressDto? Progress,
    Guid? NextEpisodeId);

public record SeriesSummaryDto(
    Guid Id,
    Guid LibraryId,
    string Title,
    int? Year,
    double? Rating,
    string? PosterUrl,
    string? BackdropUrl,
    int SeasonCount,
    int EpisodeCount,
    bool HasUpscaledEpisodes);

public record SeasonGroupDto(int SeasonNumber, List<MediaItemSummaryDto> Episodes);

public record SeriesDetailDto(
    Guid Id,
    Guid LibraryId,
    string Title,
    string? Overview,
    int? Year,
    double? Rating,
    string? PosterUrl,
    string? BackdropUrl,
    List<string> Genres,
    List<SeasonGroupDto> Seasons);

public record HomeFeedDto(
    MediaItemDetailDto? Hero,
    List<MediaItemSummaryDto> ContinueWatching,
    List<MediaItemSummaryDto> NextUp,
    List<MediaItemSummaryDto> RecentlyAddedMovies,
    List<SeriesSummaryDto> RecentlyAddedSeries);

public record UpdateProgressRequest(double PositionSeconds, double DurationSeconds, bool? IsCompleted, Guid? PreferredVersionId);
public record CreateSeriesRequest(string Title, Guid? LibraryId = null, string? Overview = null);
public record UpdateSeriesRequest(string Title, string? Overview = null);
public record MergeSeriesRequest(Guid TargetSeriesId);
public record UpdateMediaItemRequest(string? Title = null, Guid? SeriesId = null, string? NewSeriesTitle = null, int? SeasonNumber = null, int? EpisodeNumber = null);

// Upscaling
public record UpscalePresetDto(
    string Id,
    string Name,
    string Description,
    UpscaleEngineType Engine,
    string? ModelName,
    int? ScaleFactor,
    int? TargetHeight,
    string Badge,
    bool IsAvailable);

public record EnqueueUpscaleRequest(Guid MediaItemId, string PresetId, Guid? SourceVersionId = null);
public record BatchUpscaleRequest(Guid? SeriesId, int? SeasonNumber, Guid? LibraryId, string PresetId, int? MaxSourceHeight = null, List<Guid>? MediaItemIds = null);
public record UpscalePreviewRequest(Guid MediaItemId, string PresetId, double StartSeconds = 10, double DurationSeconds = 2);
public record UpscalePreviewResponse(string PreviewId, string OriginalClipUrl, string UpscaledClipUrl, string PresetName, double ElapsedSeconds);
public record UpscaleQueueStatusDto(
    bool IsPaused,
    bool ScheduleEnabled,
    string ScheduleStart,
    string ScheduleEnd,
    bool PauseWhenGpuBusy,
    int GpuBusyThresholdPercent,
    int? CurrentGpuUtilization,
    string ActiveStateReason);
public record UpdateUpscaleQueuePolicyRequest(
    bool? IsPaused = null,
    bool? ScheduleEnabled = null,
    string? ScheduleStart = null,
    string? ScheduleEnd = null,
    bool? PauseWhenGpuBusy = null,
    int? GpuBusyThresholdPercent = null);

// Posters, Bulk, Collections & Stats
public record PosterFromFrameRequest(double TimestampSeconds, bool ApplyToSeries = false);
public record BulkActionRequest(List<Guid> MediaItemIds, string Action, Guid? TargetSeriesId = null, string? NewSeriesTitle = null, Guid? CollectionId = null, string? PresetId = null);
public record ToggleFavoriteRequest(Guid? MediaItemId = null, Guid? SeriesId = null);
public record FavoritesResponse(List<Guid> MediaItemIds, List<Guid> SeriesIds);
public record CreateCollectionRequest(string Name, string? Description = null, bool PinnedToHome = false);
public record UpdateCollectionRequest(string? Name = null, string? Description = null, bool? PinnedToHome = null);
public record CollectionItemModifyRequest(Guid? MediaItemId = null, Guid? SeriesId = null);
public record CollectionSummaryDto(Guid Id, string Name, string? Description, bool PinnedToHome, int ItemCount, string? CoverUrl, DateTime CreatedAt);
public record CollectionDetailDto(Guid Id, string Name, string? Description, bool PinnedToHome, List<MediaItemSummaryDto> Items, List<SeriesSummaryDto> Series);

public record WatchStatsDto(
    double TotalHoursWatched,
    int CompletedItemsCount,
    int TotalMediaItems,
    int TotalSeriesCount,
    int CompletedUpscaleJobs,
    double AverageUpscaleFps,
    long UpscaledStorageBytes,
    long OriginalStorageBytes,
    List<TopWatchedSeriesDto> TopSeries);
public record TopWatchedSeriesDto(Guid SeriesId, string Title, int WatchedEpisodes, int TotalEpisodes, string? PosterUrl);

public record UpscaleJobDto(
    Guid Id,
    Guid MediaItemId,
    string MediaTitle,
    string? SeriesTitle,
    int? SeasonNumber,
    int? EpisodeNumber,
    string? PosterUrl,
    Guid SourceVersionId,
    Guid? ResultVersionId,
    UpscaleEngineType Engine,
    string PresetId,
    string PresetName,
    int TargetHeight,
    UpscaleJobStatus Status,
    double ProgressPercent,
    string CurrentStage,
    double CurrentFps,
    double? EtaSeconds,
    string? ErrorMessage,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    string? AssignedNodeName = null);

// ── Downloads Hub DTOs ──

public record NetworkInterfaceInfoDto(
    string Name,
    string Description,
    string Status,
    string? Ipv4Address,
    bool HasIpv6,
    bool IsLikelyVpn,
    string? DetectedVpnFamily);

public record AnonymityCheckItemDto(
    string Id,
    string Label,
    bool Passed,
    string Detail,
    string Severity); // "ok" | "warn" | "block"

public record VpnStatusDto(
    bool Protected,
    bool RequireVpnForTorrents,
    string? ActiveInterfaceName,
    string? ActiveInterfaceIp,
    string? DetectedVpnFamily,
    string? ExternalIp,
    bool MatchesHomeIp,
    bool HomeIpConfigured,
    string Reason,
    List<AnonymityCheckItemDto> Checks);

public record DownloadPolicyDto(
    // Security & Privacy (Priority #1)
    bool RequireVpnForTorrents,
    string VpnInterfaceName, // "auto" or exact interface name
    bool EnableExternalIpCheck,
    bool HasHomeIpGuard,
    bool ForceTorrentEncryption,
    bool DisableUpnpOnVpn,
    bool DisableLpdOnVpn,
    bool DisableIpv6Torrents,
    bool RandomizeListenPort,
    bool BlockDangerousExtensions,
    bool ScanWithDefenderBeforeImport,
    bool ZeroHistoryMode,

    // Queue & Storage
    string StagingDir,
    Guid? DefaultTargetLibraryId,
    int MaxConcurrentDownloads,
    int MinFreeDiskGb,
    string WatchFolderPath,
    bool WatchFolderEnabled,

    // Bandwidth & Schedule
    bool IsQueuePaused,
    int MaxDownloadSpeedKbps,
    int MaxUploadSpeedKbps,
    bool ScheduleEnabled,
    string ScheduleStart,
    string ScheduleEnd,
    int DaytimeThrottleKbps,

    // Torrent Engine & Seeding
    string DefaultTorrentBackend, // "BuiltIn" | "QBittorrent"
    int ListenPort,
    bool EnableDht,
    double MaxSeedRatio,
    int MaxSeedMinutes,
    bool AutoDeleteStagingAfterSeed,
    bool SequentialByDefault,

    // qBittorrent Bridge
    string QBittorrentUrl,
    string QBittorrentUsername,
    bool HasQBittorrentPassword,
    string QBittorrentCategory,
    string QBittorrentPathMappingFrom,
    string QBittorrentPathMappingTo,

    // Post-Download Automation
    bool AutoImportOnComplete,
    DownloadTransferMode TransferMode,
    bool CreateSubfolderPerDownload,
    bool FilterJunkFiles,
    int MinVideoSizeMb,
    bool KeepSubtitles,
    bool ExtractZipArchives,
    bool CleanEmptyStagingDirs,
    bool AutoScanLibrary,
    bool AutoAiClassify,
    bool AutoUpscaleEnabled,
    string? AutoUpscalePresetId,
    int AutoUpscaleMaxSourceHeight,

    // Web Video (yt-dlp)
    string YtDlpPath,
    bool YtDlpAvailable,
    string YtDlpDefaultQuality,
    string YtDlpPreferredContainer);

public record UpdateDownloadPolicyRequest(
    bool? RequireVpnForTorrents = null,
    string? VpnInterfaceName = null,
    bool? EnableExternalIpCheck = null,
    bool? ForceTorrentEncryption = null,
    bool? DisableUpnpOnVpn = null,
    bool? DisableLpdOnVpn = null,
    bool? DisableIpv6Torrents = null,
    bool? RandomizeListenPort = null,
    bool? BlockDangerousExtensions = null,
    bool? ScanWithDefenderBeforeImport = null,
    bool? ZeroHistoryMode = null,

    string? StagingDir = null,
    Guid? DefaultTargetLibraryId = null,
    bool ClearDefaultTargetLibrary = false,
    int? MaxConcurrentDownloads = null,
    int? MinFreeDiskGb = null,
    string? WatchFolderPath = null,
    bool? WatchFolderEnabled = null,

    bool? IsQueuePaused = null,
    int? MaxDownloadSpeedKbps = null,
    int? MaxUploadSpeedKbps = null,
    bool? ScheduleEnabled = null,
    string? ScheduleStart = null,
    string? ScheduleEnd = null,
    int? DaytimeThrottleKbps = null,

    string? DefaultTorrentBackend = null,
    int? ListenPort = null,
    bool? EnableDht = null,
    double? MaxSeedRatio = null,
    int? MaxSeedMinutes = null,
    bool? AutoDeleteStagingAfterSeed = null,
    bool? SequentialByDefault = null,

    string? QBittorrentUrl = null,
    string? QBittorrentUsername = null,
    string? QBittorrentPassword = null,
    string? QBittorrentCategory = null,
    string? QBittorrentPathMappingFrom = null,
    string? QBittorrentPathMappingTo = null,

    bool? AutoImportOnComplete = null,
    DownloadTransferMode? TransferMode = null,
    bool? CreateSubfolderPerDownload = null,
    bool? FilterJunkFiles = null,
    int? MinVideoSizeMb = null,
    bool? KeepSubtitles = null,
    bool? ExtractZipArchives = null,
    bool? CleanEmptyStagingDirs = null,
    bool? AutoScanLibrary = null,
    bool? AutoAiClassify = null,
    bool? AutoUpscaleEnabled = null,
    string? AutoUpscalePresetId = null,
    int? AutoUpscaleMaxSourceHeight = null,

    string? YtDlpPath = null,
    string? YtDlpDefaultQuality = null,
    string? YtDlpPreferredContainer = null);

public record DownloadJobDto(
    Guid Id,
    string Name,
    DownloadMethod Method,
    string? InfoHash,
    Guid? TargetLibraryId,
    string? TargetLibraryName,
    string? TargetSubfolder,
    DownloadStatus Status,
    double ProgressPercent,
    long DownloadedBytes,
    long TotalBytes,
    long UploadedBytes,
    long DownloadSpeedBytesPerSec,
    long UploadSpeedBytesPerSec,
    int Seeders,
    int Leechers,
    double? EtaSeconds,
    double Ratio,
    string? StatusMessage,
    string? ErrorMessage,
    List<string> ImportedPaths,
    bool SequentialDownload,
    bool? AutoImportOverride,
    DownloadTransferMode? TransferModeOverride,
    string? AutoUpscalePresetOverride,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? DownloadCompletedAt,
    DateTime? ImportedAt,
    DateTime? CompletedAt);

public record DownloadsOverviewDto(
    List<DownloadJobDto> Jobs,
    long TotalDownloadSpeedBytesPerSec,
    long TotalUploadSpeedBytesPerSec,
    int ActiveCount,
    int SeedingCount,
    int AwaitingImportCount,
    long FreeDiskBytes,
    int MinFreeDiskGb,
    bool DiskLowWarning,
    bool IsQueuePaused,
    string QueueStateReason,
    VpnStatusDto Vpn);

public record DownloadFileEntryDto(
    int Index,
    string Path,
    long SizeBytes,
    double ProgressPercent,
    bool Selected,
    bool IsBlockedDangerous,
    bool IsMediaOrSubtitle);

public record TorrentInspectResponse(
    string Name,
    string InfoHash,
    long TotalBytes,
    List<DownloadFileEntryDto> Files);

public record YtDlpProbeResponse(
    string Title,
    string? Uploader,
    double? DurationSeconds,
    string? ThumbnailUrl,
    List<string> AvailableHeights);

public record DownloadOverridesDto(
    Guid? TargetLibraryId = null,
    string? TargetSubfolder = null,
    bool? AutoImportOverride = null,
    DownloadTransferMode? TransferModeOverride = null,
    bool? AutoScanOverride = null,
    bool? AutoAiClassifyOverride = null,
    string? AutoUpscalePresetOverride = null,
    int? AutoUpscaleMaxHeightOverride = null,
    double? MaxSeedRatioOverride = null,
    int? MaxSeedMinutesOverride = null,
    bool SequentialDownload = false,
    List<int>? SelectedFileIndices = null);

public record AddMagnetRequest(
    string MagnetUri,
    string? Backend = null, // "BuiltIn" | "QBittorrent" | null (use policy default)
    DownloadOverridesDto? Overrides = null);

public record AddHttpDownloadRequest(
    string Url,
    string? CustomFileName = null,
    DownloadOverridesDto? Overrides = null);

public record AddYtDlpDownloadRequest(
    string Url,
    string? Quality = null,
    string? Container = null,
    DownloadOverridesDto? Overrides = null);

public record ManualImportRequest(
    Guid? TargetLibraryId = null,
    string? TargetSubfolder = null,
    DownloadTransferMode? TransferMode = null,
    bool? AutoScan = null,
    bool? AutoAiClassify = null,
    string? AutoUpscalePresetId = null);

public record QBittorrentTestResultDto(
    bool Connected,
    string? Version,
    string? BoundInterface,
    bool AnonymousModeEnabled,
    bool ProxyEnabled,
    string Message);

// ── Distributed GPU Compute Node DTOs ──

public record ComputeNodeDto(
    Guid Id,
    string Name,
    string BaseUrl,
    bool HasApiKey,
    int Priority,
    bool IsEnabled,
    bool EnableUpscaling,
    bool EnableHlsTranscoding,
    bool EnableSlm,
    List<Lumina.Compute.Core.PathMappingDto> PathMappings,
    string? MacAddress,
    DateTime CreatedAt,
    Lumina.Compute.Core.NodeTelemetryDto? Telemetry,
    DateTime? LastSeenUtc);

public record ComputeNodesOverviewDto(
    Lumina.Compute.Core.NodeTelemetryDto LocalNode,
    List<ComputeNodeDto> RemoteNodes,
    bool AllowLocalFallback,
    string? AdvertiseServerUrl);

public record CreateComputeNodeRequest(
    string Name,
    string BaseUrl,
    string ApiKey,
    int Priority = 1,
    bool IsEnabled = true,
    bool EnableUpscaling = true,
    bool EnableHlsTranscoding = true,
    bool EnableSlm = true,
    List<Lumina.Compute.Core.PathMappingDto>? PathMappings = null,
    string? MacAddress = null);

public record UpdateComputeNodeRequest(
    string? Name = null,
    string? BaseUrl = null,
    string? ApiKey = null,
    int? Priority = null,
    bool? IsEnabled = null,
    bool? EnableUpscaling = null,
    bool? EnableHlsTranscoding = null,
    bool? EnableSlm = null,
    List<Lumina.Compute.Core.PathMappingDto>? PathMappings = null,
    string? MacAddress = null);

public record TestComputeNodeRequest(string BaseUrl, string ApiKey);

public record UpdateComputeSettingsRequest(
    bool? AllowLocalFallback = null,
    string? AdvertiseServerUrl = null);

// ── Distributed Storage Node DTOs ──

public record StorageNodeDto(
    Guid Id,
    string Name,
    string BaseUrl,
    bool HasApiKey,
    int Priority,
    bool IsEnabled,
    bool AllowUpscaleOutputs,
    bool AllowDownloadImports,
    string? MacAddress,
    DateTime CreatedAt,
    Lumina.Storage.Core.StorageTelemetryDto? Telemetry,
    DateTime? LastSeenUtc);

public record StorageNodesOverviewDto(
    Lumina.Storage.Core.StorageTelemetryDto LocalStorage,
    List<StorageNodeDto> RemoteNodes,
    Lumina.Storage.Core.StorageWritePlacementMode UpscalePlacementMode,
    Guid? PinnedStorageNodeId,
    bool DirectStreamRedirect);

public record CreateStorageNodeRequest(
    string Name,
    string BaseUrl,
    string ApiKey,
    int Priority = 1,
    bool IsEnabled = true,
    bool AllowUpscaleOutputs = true,
    bool AllowDownloadImports = true,
    string? MacAddress = null);

public record UpdateStorageNodeRequest(
    string? Name = null,
    string? BaseUrl = null,
    string? ApiKey = null,
    int? Priority = null,
    bool? IsEnabled = null,
    bool? AllowUpscaleOutputs = null,
    bool? AllowDownloadImports = null,
    string? MacAddress = null);

public record TestStorageNodeRequest(string BaseUrl, string ApiKey);

public record UpdateStorageSettingsRequest(
    Lumina.Storage.Core.StorageWritePlacementMode? UpscalePlacementMode = null,
    Guid? PinnedStorageNodeId = null,
    bool ClearPinnedStorageNode = false,
    bool? DirectStreamRedirect = null);
