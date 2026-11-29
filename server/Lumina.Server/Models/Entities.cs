using System.ComponentModel.DataAnnotations;

namespace Lumina.Server.Models;

public enum LibraryType
{
    Movies = 0,
    TvShows = 1
}

public enum UpscaleEngineType
{
    FfmpegNvenc = 0,
    RealEsrganVulkan = 1
}

public enum UpscaleJobStatus
{
    Queued = 0,
    Running = 1,
    Completed = 2,
    Failed = 3,
    Cancelled = 4
}

public enum DownloadMethod
{
    TorrentBuiltIn = 0,
    TorrentQBittorrent = 1,
    DirectHttp = 2,
    YtDlp = 3,
    LanUpload = 4
}

public enum DownloadStatus
{
    Queued = 0,
    ResolvingMetadata = 1,
    Downloading = 2,
    Seeding = 3,
    PostProcessing = 4,
    AwaitingImport = 5,
    Completed = 6,
    Paused = 7,
    PausedVpn = 8,
    Failed = 9,
    Cancelled = 10
}

public enum DownloadTransferMode
{
    Move = 0,
    Hardlink = 1,
    Copy = 2
}

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(64)] public string Username { get; set; } = string.Empty;
    [MaxLength(100)] public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public bool IsAdmin { get; set; }
    [MaxLength(16)] public string AvatarColor { get; set; } = "#6366f1";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<WatchProgress> WatchProgresses { get; set; } = [];
}

public class Library
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(120)] public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public Guid? StorageNodeId { get; set; }
    public LibraryType Type { get; set; } = LibraryType.Movies;
    public bool AutoUpscaleEnabled { get; set; }
    [MaxLength(64)] public string? DefaultUpscalePreset { get; set; }
    public int AutoUpscaleMaxSourceHeight { get; set; } = 720;
    public DateTime? LastScannedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<Series> SeriesList { get; set; } = [];
    public List<MediaItem> MediaItems { get; set; } = [];
}

public class Series
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LibraryId { get; set; }
    public Library Library { get; set; } = null!;

    [MaxLength(256)] public string Title { get; set; } = string.Empty;
    public string? Overview { get; set; }
    public int? Year { get; set; }
    public int? TmdbId { get; set; }
    public double? Rating { get; set; }
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
    public string GenresJson { get; set; } = "[]";
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;

    public List<MediaItem> Episodes { get; set; } = [];
}

public class MediaItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LibraryId { get; set; }
    public Library Library { get; set; } = null!;

    public Guid? SeriesId { get; set; }
    public Series? Series { get; set; }
    public int? SeasonNumber { get; set; }
    public int? EpisodeNumber { get; set; }

    [MaxLength(256)] public string Title { get; set; } = string.Empty;
    public string? Overview { get; set; }
    public int? Year { get; set; }
    public int? TmdbId { get; set; }
    public double? Rating { get; set; }
    public double DurationSeconds { get; set; }
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
    public string GenresJson { get; set; } = "[]";
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;

    public List<MediaVersion> Versions { get; set; } = [];
    public List<WatchProgress> WatchProgresses { get; set; } = [];
    public List<UpscaleJob> UpscaleJobs { get; set; } = [];
}

public class MediaVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MediaItemId { get; set; }
    public MediaItem MediaItem { get; set; } = null!;

    [MaxLength(160)] public string Label { get; set; } = "Original";
    public string FilePath { get; set; } = string.Empty;
    public Guid? StorageNodeId { get; set; }
    public bool IsOriginal { get; set; } = true;
    [MaxLength(64)] public string? UpscalePreset { get; set; }

    public int Width { get; set; }
    public int Height { get; set; }
    public double FrameRate { get; set; } = 24.0;
    [MaxLength(64)] public string VideoCodec { get; set; } = string.Empty;
    [MaxLength(64)] public string AudioCodec { get; set; } = string.Empty;
    public long Bitrate { get; set; }
    public long FileSizeBytes { get; set; }

    public string SubtitlesJson { get; set; } = "[]";
    public string AudioTracksJson { get; set; } = "[]";
    public string ChaptersJson { get; set; } = "[]";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class WatchProgress
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    public Guid MediaItemId { get; set; }
    public MediaItem MediaItem { get; set; } = null!;

    public Guid? PreferredVersionId { get; set; }
    public double PositionSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public bool IsCompleted { get; set; }
    public DateTime LastWatchedAt { get; set; } = DateTime.UtcNow;
}

public class UpscaleJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MediaItemId { get; set; }
    public MediaItem MediaItem { get; set; } = null!;

    public Guid SourceVersionId { get; set; }
    public Guid? ResultVersionId { get; set; }

    public UpscaleEngineType Engine { get; set; }
    [MaxLength(64)] public string PresetId { get; set; } = string.Empty;
    public int TargetHeight { get; set; }
    public UpscaleJobStatus Status { get; set; } = UpscaleJobStatus.Queued;

    public double ProgressPercent { get; set; }
    [MaxLength(200)] public string CurrentStage { get; set; } = "Queued";
    public double CurrentFps { get; set; }
    public double? EtaSeconds { get; set; }
    [MaxLength(120)] public string? AssignedNodeName { get; set; }
    public string? ErrorMessage { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public class AppSetting
{
    [Key, MaxLength(128)] public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public class UserFavorite
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid? MediaItemId { get; set; }
    public Guid? SeriesId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Collection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    [MaxLength(160)] public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool PinnedToHome { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<CollectionItem> Items { get; set; } = [];
}

public class CollectionItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CollectionId { get; set; }
    public Collection Collection { get; set; } = null!;
    public Guid? MediaItemId { get; set; }
    public Guid? SeriesId { get; set; }
    public int SortOrder { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}

public class DownloadJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(260)] public string Name { get; set; } = string.Empty;
    public DownloadMethod Method { get; set; }
    public string SourceUri { get; set; } = string.Empty;
    [MaxLength(128)] public string? InfoHash { get; set; }
    [MaxLength(128)] public string? ExternalId { get; set; }
    public string? TorrentFilePath { get; set; }

    public Guid? TargetLibraryId { get; set; }
    [MaxLength(260)] public string? TargetSubfolder { get; set; }

    // Per-download automation overrides (null = inherit global DownloadPolicy)
    public bool? AutoImportOverride { get; set; }
    public DownloadTransferMode? TransferModeOverride { get; set; }
    public bool? AutoScanOverride { get; set; }
    public bool? AutoAiClassifyOverride { get; set; }
    [MaxLength(64)] public string? AutoUpscalePresetOverride { get; set; }
    public int? AutoUpscaleMaxHeightOverride { get; set; }
    public double? MaxSeedRatioOverride { get; set; }
    public int? MaxSeedMinutesOverride { get; set; }
    public bool SequentialDownload { get; set; }
    [MaxLength(32)] public string? YtDlpQuality { get; set; }
    [MaxLength(16)] public string? YtDlpContainer { get; set; }

    // Live telemetry
    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    public double ProgressPercent { get; set; }
    public long DownloadedBytes { get; set; }
    public long TotalBytes { get; set; }
    public long UploadedBytes { get; set; }
    public long DownloadSpeedBytesPerSec { get; set; }
    public long UploadSpeedBytesPerSec { get; set; }
    public int Seeders { get; set; }
    public int Leechers { get; set; }
    public double? EtaSeconds { get; set; }
    public double Ratio { get; set; }

    public string StagingPath { get; set; } = string.Empty;
    public string ImportedPathsJson { get; set; } = "[]";
    public string SelectedFilesJson { get; set; } = "[]";
    public string? StatusMessage { get; set; }
    public string? ErrorMessage { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? DownloadCompletedAt { get; set; }
    public DateTime? ImportedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public class ComputeNode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(120)] public string Name { get; set; } = string.Empty;
    [MaxLength(256)] public string BaseUrl { get; set; } = string.Empty;
    public string EncryptedApiKey { get; set; } = string.Empty;
    public int Priority { get; set; } = 1;
    public bool IsEnabled { get; set; } = true;
    public bool EnableUpscaling { get; set; } = true;
    public bool EnableHlsTranscoding { get; set; } = true;
    public bool EnableSlm { get; set; } = true;
    public string PathMappingsJson { get; set; } = "[]";
    [MaxLength(32)] public string? MacAddress { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class StorageNode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(120)] public string Name { get; set; } = string.Empty;
    [MaxLength(256)] public string BaseUrl { get; set; } = string.Empty;
    public string EncryptedApiKey { get; set; } = string.Empty;
    public int Priority { get; set; } = 1;
    public bool IsEnabled { get; set; } = true;
    public bool AllowUpscaleOutputs { get; set; } = true;
    public bool AllowDownloadImports { get; set; } = true;
    [MaxLength(32)] public string? MacAddress { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
