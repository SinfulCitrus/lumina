namespace Lumina.Storage.Core;

public enum StorageWritePlacementMode
{
    SameAsSource = 0,
    MostFreeSpace = 1,
    PinnedNode = 2,
    LocalServer = 3
}

public record StorageShareRootDto(
    string Id,
    string Name,
    string Path,
    bool ReadOnly,
    long? FreeBytes,
    long? TotalBytes);

public record StorageDriveDto(
    string Name,
    string Label,
    string RootPath,
    long FreeBytes,
    long TotalBytes);

public record StorageTelemetryDto(
    string NodeId,
    string NodeName,
    string Version,
    bool Online,
    bool FfprobeAvailable,
    bool FfmpegAvailable,
    long TotalFreeBytes,
    long TotalCapacityBytes,
    int ShareRootCount,
    int ActiveTransfers,
    long LatestChangeSeq,
    List<StorageDriveDto> Drives,
    List<StorageShareRootDto> ShareRoots,
    List<string> LanUrls);

public record DiscoveredStorageNodeDto(
    string NodeId,
    string NodeName,
    string BaseUrl,
    long TotalFreeBytes,
    int ShareRootCount);

public record StorageFileEntryDto(
    string RelativePath,
    string FullPath,
    long SizeBytes,
    DateTime LastWriteUtc);

public record StorageBrowseEntryDto(
    string Name,
    string FullPath,
    int? VideoCount = null,
    bool IsDrive = false,
    long? FreeBytes = null,
    long? TotalBytes = null);

public record StorageBrowseResponseDto(
    string? CurrentPath,
    string? ParentPath,
    List<StorageBrowseEntryDto> Directories,
    List<StorageBrowseEntryDto>? Shortcuts = null,
    int CurrentVideoCount = 0,
    List<string>? SampleVideos = null);

public record StorageProbeSubtitleDto(
    int Index,
    string Language,
    string Title,
    string Codec,
    bool IsExternal,
    string? ExternalPath);

public record StorageProbeAudioDto(
    int Index,
    string Language,
    string Title,
    string Codec,
    int Channels);

public record StorageProbeChapterDto(
    string Title,
    double StartSeconds,
    double EndSeconds);

public record StorageProbeResultDto(
    double DurationSeconds,
    int Width,
    int Height,
    double FrameRate,
    string VideoCodec,
    string AudioCodec,
    long Bitrate,
    long FileSizeBytes,
    List<StorageProbeSubtitleDto> Subtitles,
    List<StorageProbeAudioDto> AudioTracks,
    List<StorageProbeChapterDto> Chapters);

public record StorageFileChangeDto(
    long Seq,
    string RootPath,
    string FullPath,
    string EventType,
    DateTime TimestampUtc);

public record StorageChangesResponseDto(
    long LatestSeq,
    List<StorageFileChangeDto> Events);
