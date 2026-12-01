export type LibraryType = 'Movies' | 'TvShows';
export type UpscaleEngineType = 'FfmpegNvenc' | 'RealEsrganVulkan';
export type UpscaleJobStatus = 'Queued' | 'Running' | 'Completed' | 'Failed' | 'Cancelled';

export interface UserDto {
  id: string;
  username: string;
  displayName: string;
  isAdmin: boolean;
  avatarColor: string;
  createdAt: string;
}

export interface ProfileSummaryDto {
  id: string;
  username: string;
  displayName: string;
  avatarColor: string;
  isAdmin: boolean;
}

export interface AuthStatusResponse {
  needsSetup: boolean;
  serverName: string;
  profiles: ProfileSummaryDto[];
}

export interface AuthResponse {
  token: string;
  user: UserDto;
}

export interface ToolStatusDto {
  ffmpegAvailable: boolean;
  ffmpegPath: string;
  ffprobeAvailable: boolean;
  nvencAvailable: boolean;
  realEsrganAvailable: boolean;
  realEsrganPath: string;
  availableModels: string[];
  gpuName?: string;
  slmAvailable: boolean;
  slmStatusLabel: string;
}

export interface SystemInfoDto {
  serverId: string;
  serverName: string;
  version: string;
  httpPort: number;
  discoveryUdpPort: number;
  lanUrls: string[];
  tools: ToolStatusDto;
  upscaledStorageBytes: number;
  totalMediaItems: number;
  upscaledVersionsCount: number;
}

export interface SettingsDto {
  serverName: string;
  managedOutputDir: string;
  ffmpegPath: string;
  ffprobePath: string;
  realEsrganPath: string;
  tmdbApiKey: string;
  hardwareAccelMode: string;
  aiChunkSeconds: number;
  slmEnabled: boolean;
  slmServerPath: string;
  slmModelPath: string;
  slmEndpointUrl: string;
  slmModelName: string;
}

export interface LibraryDto {
  id: string;
  name: string;
  path: string;
  type: LibraryType;
  autoUpscaleEnabled: boolean;
  defaultUpscalePreset?: string;
  autoUpscaleMaxSourceHeight: number;
  lastScannedAt?: string;
  itemCount: number;
  storageNodeId?: string;
  storageNodeName?: string;
}

export interface SubtitleTrackDto {
  index: number;
  language: string;
  title: string;
  codec: string;
  isExternal: boolean;
  externalPath?: string;
}

export interface AudioTrackDto {
  index: number;
  language: string;
  title: string;
  codec: string;
  channels: number;
}

export interface ChapterDto {
  title: string;
  startSeconds: number;
  endSeconds: number;
}

export interface MediaVersionDto {
  id: string;
  label: string;
  isOriginal: boolean;
  upscalePreset?: string;
  width: number;
  height: number;
  frameRate: number;
  videoCodec: string;
  audioCodec: string;
  bitrate: number;
  fileSizeBytes: number;
  subtitles: SubtitleTrackDto[];
  audioTracks: AudioTrackDto[];
  chapters: ChapterDto[];
  createdAt: string;
  storageNodeId?: string;
  storageNodeName?: string;
}

export interface WatchProgressDto {
  positionSeconds: number;
  durationSeconds: number;
  isCompleted: boolean;
  preferredVersionId?: string;
  lastWatchedAt: string;
}

export interface MediaItemSummaryDto {
  id: string;
  libraryId: string;
  libraryType: LibraryType;
  folderPath: string;
  seriesId?: string;
  seriesTitle?: string;
  seasonNumber?: number;
  episodeNumber?: number;
  title: string;
  year?: number;
  rating?: number;
  durationSeconds: number;
  posterUrl?: string;
  backdropUrl?: string;
  hasUpscaledVersion: boolean;
  maxHeight: number;
  progress?: WatchProgressDto;
}

export interface MediaItemDetailDto {
  id: string;
  libraryId: string;
  libraryType: LibraryType;
  seriesId?: string;
  seriesTitle?: string;
  seasonNumber?: number;
  episodeNumber?: number;
  title: string;
  overview?: string;
  year?: number;
  rating?: number;
  durationSeconds: number;
  posterUrl?: string;
  backdropUrl?: string;
  genres: string[];
  versions: MediaVersionDto[];
  progress?: WatchProgressDto;
  nextEpisodeId?: string;
}

export interface SeriesSummaryDto {
  id: string;
  libraryId: string;
  title: string;
  year?: number;
  rating?: number;
  posterUrl?: string;
  backdropUrl?: string;
  seasonCount: number;
  episodeCount: number;
  hasUpscaledEpisodes: boolean;
}

export interface SeasonGroupDto {
  seasonNumber: number;
  episodes: MediaItemSummaryDto[];
}

export interface SeriesDetailDto {
  id: string;
  libraryId: string;
  title: string;
  overview?: string;
  year?: number;
  rating?: number;
  posterUrl?: string;
  backdropUrl?: string;
  genres: string[];
  seasons: SeasonGroupDto[];
}

export interface HomeFeedDto {
  hero?: MediaItemDetailDto;
  continueWatching: MediaItemSummaryDto[];
  nextUp: MediaItemSummaryDto[];
  recentlyAddedMovies: MediaItemSummaryDto[];
  recentlyAddedSeries: SeriesSummaryDto[];
}

export interface UpscalePresetDto {
  id: string;
  name: string;
  description: string;
  engine: UpscaleEngineType;
  modelName?: string;
  scaleFactor?: number;
  targetHeight?: number;
  badge: string;
  isAvailable: boolean;
}

export interface UpscaleJobDto {
  id: string;
  mediaItemId: string;
  mediaTitle: string;
  seriesTitle?: string;
  seasonNumber?: number;
  episodeNumber?: number;
  posterUrl?: string;
  sourceVersionId: string;
  resultVersionId?: string;
  engine: UpscaleEngineType;
  presetId: string;
  presetName: string;
  targetHeight: number;
  status: UpscaleJobStatus;
  progressPercent: number;
  currentStage: string;
  currentFps: number;
  etaSeconds?: number;
  errorMessage?: string;
  createdAt: string;
  startedAt?: string;
  completedAt?: string;
  assignedNodeName?: string;
}

export interface DirectoryEntryDto {
  name: string;
  fullPath: string;
  videoCount?: number;
  isDrive?: boolean;
  freeBytes?: number;
  totalBytes?: number;
}

export interface BrowseFsResponse {
  currentPath?: string;
  parentPath?: string;
  directories: DirectoryEntryDto[];
  shortcuts?: DirectoryEntryDto[];
  currentVideoCount?: number;
  sampleVideos?: string[];
}

export interface UpscalePreviewResponse {
  previewId: string;
  originalClipUrl: string;
  upscaledClipUrl: string;
  presetName: string;
  elapsedSeconds: number;
}

export interface UpscaleQueueStatusDto {
  isPaused: boolean;
  scheduleEnabled: boolean;
  scheduleStart: string;
  scheduleEnd: string;
  pauseWhenGpuBusy: boolean;
  gpuBusyThresholdPercent: number;
  currentGpuUtilization?: number;
  activeStateReason: string;
}

export interface FavoritesResponse {
  mediaItemIds: string[];
  seriesIds: string[];
}

export interface CollectionSummaryDto {
  id: string;
  name: string;
  description?: string;
  pinnedToHome: boolean;
  itemCount: number;
  coverUrl?: string;
  createdAt: string;
}

export interface CollectionDetailDto {
  id: string;
  name: string;
  description?: string;
  pinnedToHome: boolean;
  items: MediaItemSummaryDto[];
  series: SeriesSummaryDto[];
}

export interface TopWatchedSeriesDto {
  seriesId: string;
  title: string;
  watchedEpisodes: number;
  totalEpisodes: number;
  posterUrl?: string;
}

export interface WatchStatsDto {
  totalHoursWatched: number;
  completedItemsCount: number;
  totalMediaItems: number;
  totalSeriesCount: number;
  completedUpscaleJobs: number;
  averageUpscaleFps: number;
  upscaledStorageBytes: number;
  originalStorageBytes: number;
  topSeries: TopWatchedSeriesDto[];
}

// ── Downloads Hub Types ──

export type DownloadMethod = 'TorrentBuiltIn' | 'TorrentQBittorrent' | 'DirectHttp' | 'YtDlp' | 'LanUpload';

export type DownloadStatus =
  | 'Queued'
  | 'ResolvingMetadata'
  | 'Downloading'
  | 'Seeding'
  | 'PostProcessing'
  | 'AwaitingImport'
  | 'Completed'
  | 'Paused'
  | 'PausedVpn'
  | 'Failed'
  | 'Cancelled';

export type DownloadTransferMode = 'Move' | 'Hardlink' | 'Copy';

export interface NetworkInterfaceInfoDto {
  name: string;
  description: string;
  status: string;
  ipv4Address?: string;
  hasIpv6: boolean;
  isLikelyVpn: boolean;
  detectedVpnFamily?: string;
}

export interface AnonymityCheckItemDto {
  id: string;
  label: string;
  passed: boolean;
  detail: string;
  severity: 'ok' | 'warn' | 'block';
}

export interface VpnStatusDto {
  protected: boolean;
  requireVpnForTorrents: boolean;
  activeInterfaceName?: string;
  activeInterfaceIp?: string;
  detectedVpnFamily?: string;
  externalIp?: string;
  matchesHomeIp: boolean;
  homeIpConfigured: boolean;
  reason: string;
  checks: AnonymityCheckItemDto[];
}

export interface DownloadPolicyDto {
  requireVpnForTorrents: boolean;
  vpnInterfaceName: string;
  enableExternalIpCheck: boolean;
  hasHomeIpGuard: boolean;
  forceTorrentEncryption: boolean;
  disableUpnpOnVpn: boolean;
  disableLpdOnVpn: boolean;
  disableIpv6Torrents: boolean;
  randomizeListenPort: boolean;
  blockDangerousExtensions: boolean;
  scanWithDefenderBeforeImport: boolean;
  zeroHistoryMode: boolean;

  stagingDir: string;
  defaultTargetLibraryId?: string;
  maxConcurrentDownloads: number;
  minFreeDiskGb: number;
  watchFolderPath: string;
  watchFolderEnabled: boolean;

  isQueuePaused: boolean;
  maxDownloadSpeedKbps: number;
  maxUploadSpeedKbps: number;
  scheduleEnabled: boolean;
  scheduleStart: string;
  scheduleEnd: string;
  daytimeThrottleKbps: number;

  defaultTorrentBackend: string;
  listenPort: number;
  enableDht: boolean;
  maxSeedRatio: number;
  maxSeedMinutes: number;
  autoDeleteStagingAfterSeed: boolean;
  sequentialByDefault: boolean;

  qBittorrentUrl: string;
  qBittorrentUsername: string;
  hasQBittorrentPassword: boolean;
  qBittorrentCategory: string;
  qBittorrentPathMappingFrom: string;
  qBittorrentPathMappingTo: string;

  autoImportOnComplete: boolean;
  transferMode: DownloadTransferMode;
  createSubfolderPerDownload: boolean;
  filterJunkFiles: boolean;
  minVideoSizeMb: number;
  keepSubtitles: boolean;
  extractZipArchives: boolean;
  cleanEmptyStagingDirs: boolean;
  autoScanLibrary: boolean;
  autoAiClassify: boolean;
  autoUpscaleEnabled: boolean;
  autoUpscalePresetId?: string;
  autoUpscaleMaxSourceHeight: number;

  ytDlpPath: string;
  ytDlpAvailable: boolean;
  ytDlpDefaultQuality: string;
  ytDlpPreferredContainer: string;
}

export interface DownloadJobDto {
  id: string;
  name: string;
  method: DownloadMethod;
  infoHash?: string;
  targetLibraryId?: string;
  targetLibraryName?: string;
  targetSubfolder?: string;
  status: DownloadStatus;
  progressPercent: number;
  downloadedBytes: number;
  totalBytes: number;
  uploadedBytes: number;
  downloadSpeedBytesPerSec: number;
  uploadSpeedBytesPerSec: number;
  seeders: number;
  leechers: number;
  etaSeconds?: number;
  ratio: number;
  statusMessage?: string;
  errorMessage?: string;
  importedPaths: string[];
  sequentialDownload: boolean;
  autoImportOverride?: boolean;
  transferModeOverride?: DownloadTransferMode;
  autoUpscalePresetOverride?: string;
  createdAt: string;
  startedAt?: string;
  downloadCompletedAt?: string;
  importedAt?: string;
  completedAt?: string;
}

export interface DownloadsOverviewDto {
  jobs: DownloadJobDto[];
  totalDownloadSpeedBytesPerSec: number;
  totalUploadSpeedBytesPerSec: number;
  activeCount: number;
  seedingCount: number;
  awaitingImportCount: number;
  freeDiskBytes: number;
  minFreeDiskGb: number;
  diskLowWarning: boolean;
  isQueuePaused: boolean;
  queueStateReason: string;
  vpn: VpnStatusDto;
}

export interface DownloadFileEntryDto {
  index: number;
  path: string;
  sizeBytes: number;
  progressPercent: number;
  selected: boolean;
  isBlockedDangerous: boolean;
  isMediaOrSubtitle: boolean;
}

export interface TorrentInspectResponse {
  name: string;
  infoHash: string;
  totalBytes: number;
  files: DownloadFileEntryDto[];
}

export interface YtDlpProbeResponse {
  title: string;
  uploader?: string;
  durationSeconds?: number;
  thumbnailUrl?: string;
  availableHeights: string[];
}

export interface DownloadOverridesDto {
  targetLibraryId?: string;
  targetSubfolder?: string;
  autoImportOverride?: boolean;
  transferModeOverride?: DownloadTransferMode;
  autoScanOverride?: boolean;
  autoAiClassifyOverride?: boolean;
  autoUpscalePresetOverride?: string;
  autoUpscaleMaxHeightOverride?: number;
  maxSeedRatioOverride?: number;
  maxSeedMinutesOverride?: number;
  sequentialDownload?: boolean;
  selectedFileIndices?: number[];
}

export interface QBittorrentTestResultDto {
  connected: boolean;
  version?: string;
  boundInterface?: string;
  anonymousModeEnabled: boolean;
  proxyEnabled: boolean;
  message: string;
}

// ── Distributed GPU Compute Node Types ──

export interface GpuTelemetryDto {
  gpuName?: string;
  gpuUtilizationPercent?: number;
  vramUsedMb?: number;
  vramTotalMb?: number;
  temperatureC?: number;
  nvencAvailable: boolean;
  ffmpegAvailable: boolean;
  ffprobeAvailable: boolean;
  realEsrganAvailable: boolean;
  slmAvailable: boolean;
  availableModels: string[];
}

export interface NodeCapabilitiesDto {
  upscaling: boolean;
  hlsTranscoding: boolean;
  slm: boolean;
}

export interface NodeTelemetryDto {
  nodeId: string;
  nodeName: string;
  version: string;
  online: boolean;
  isPaused: boolean;
  gamingPaused: boolean;
  activeStateReason: string;
  activeJobs: number;
  maxConcurrentJobs: number;
  gpu: GpuTelemetryDto;
  capabilities: NodeCapabilitiesDto;
}

export interface PathMappingDto {
  storagePrefix: string;
  computePrefix: string;
}

export interface ComputeNodeDto {
  id: string;
  name: string;
  baseUrl: string;
  hasApiKey: boolean;
  priority: number;
  isEnabled: boolean;
  enableUpscaling: boolean;
  enableHlsTranscoding: boolean;
  enableSlm: boolean;
  pathMappings: PathMappingDto[];
  macAddress?: string;
  createdAt: string;
  telemetry?: NodeTelemetryDto;
  lastSeenUtc?: string;
}

export interface ComputeNodesOverviewDto {
  localNode: NodeTelemetryDto;
  remoteNodes: ComputeNodeDto[];
  allowLocalFallback: boolean;
  advertiseServerUrl?: string;
}

export interface DiscoveredComputeNodeDto {
  nodeId: string;
  nodeName: string;
  baseUrl: string;
  gpuName?: string;
  nvencAvailable: boolean;
  realEsrganAvailable: boolean;
  slmAvailable: boolean;
}

export type StorageWritePlacementMode = 'SameAsSource' | 'MostFreeSpace' | 'PinnedNode' | 'LocalServer';

export interface StorageShareRootDto {
  id: string;
  name: string;
  path: string;
  readOnly: boolean;
  freeBytes?: number;
  totalBytes?: number;
}

export interface StorageDriveDto {
  name: string;
  label: string;
  rootPath: string;
  freeBytes: number;
  totalBytes: number;
}

export interface StorageTelemetryDto {
  nodeId: string;
  nodeName: string;
  version: string;
  online: boolean;
  ffprobeAvailable: boolean;
  ffmpegAvailable: boolean;
  totalFreeBytes: number;
  totalCapacityBytes: number;
  shareRootCount: number;
  activeTransfers: number;
  latestChangeSeq: number;
  drives: StorageDriveDto[];
  shareRoots: StorageShareRootDto[];
  lanUrls: string[];
}

export interface StorageNodeDto {
  id: string;
  name: string;
  baseUrl: string;
  hasApiKey: boolean;
  priority: number;
  isEnabled: boolean;
  allowUpscaleOutputs: boolean;
  allowDownloadImports: boolean;
  macAddress?: string;
  createdAt: string;
  telemetry?: StorageTelemetryDto;
  lastSeenUtc?: string;
}

export interface StorageNodesOverviewDto {
  localStorage: StorageTelemetryDto;
  remoteNodes: StorageNodeDto[];
  upscalePlacementMode: StorageWritePlacementMode;
  pinnedStorageNodeId?: string;
  directStreamRedirect: boolean;
}

export interface DiscoveredStorageNodeDto {
  nodeId: string;
  nodeName: string;
  baseUrl: string;
  totalFreeBytes: number;
  shareRootCount: number;
}
