import type {
  AuthResponse,
  AuthStatusResponse,
  BrowseFsResponse,
  CollectionDetailDto,
  CollectionSummaryDto,
  ComputeNodeDto,
  ComputeNodesOverviewDto,
  DiscoveredComputeNodeDto,
  DiscoveredStorageNodeDto,
  DownloadFileEntryDto,
  DownloadJobDto,
  DownloadOverridesDto,
  DownloadPolicyDto,
  DownloadsOverviewDto,
  DownloadTransferMode,
  DirectoryEntryDto,
  FavoritesResponse,
  HomeFeedDto,
  LibraryDto,
  LibraryType,
  MediaItemDetailDto,
  MediaItemSummaryDto,
  NetworkInterfaceInfoDto,
  QBittorrentTestResultDto,
  SeriesDetailDto,
  SeriesSummaryDto,
  SettingsDto,
  StorageNodeDto,
  StorageNodesOverviewDto,
  StorageWritePlacementMode,
  SystemInfoDto,
  TorrentInspectResponse,
  UpscaleJobDto,
  UpscalePresetDto,
  UpscalePreviewResponse,
  UpscaleQueueStatusDto,
  UserDto,
  VpnStatusDto,
  WatchStatsDto,
  YtDlpProbeResponse
} from './types';

const TOKEN_KEY = 'lumina_token';

export class ApiError extends Error {
  status?: number;
  isNetworkError: boolean;

  constructor(message: string, status?: number, isNetworkError = false) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.isNetworkError = isNetworkError;
  }
}

export function isOfflineError(err: unknown): boolean {
  if (typeof navigator !== 'undefined' && navigator.onLine === false) return true;
  if (err instanceof ApiError) {
    return err.isNetworkError || err.status === 502 || err.status === 503 || err.status === 504;
  }
  return err instanceof TypeError;
}

export function getToken(): string | null {
  return localStorage.getItem(TOKEN_KEY);
}

export function setToken(token: string | null) {
  if (token) localStorage.setItem(TOKEN_KEY, token);
  else localStorage.removeItem(TOKEN_KEY);
}

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  const token = getToken();
  const headers: Record<string, string> = {
    ...(init.body ? { 'Content-Type': 'application/json' } : {}),
    ...(init.headers as Record<string, string> | undefined)
  };
  if (token) headers['Authorization'] = `Bearer ${token}`;

  let resp: Response;
  try {
    resp = await fetch(path, { ...init, headers });
  } catch {
    throw new ApiError('Cannot reach Lumina Server', undefined, true);
  }

  if (resp.status === 204) return undefined as T;

  const text = await resp.text();
  let data: { error?: string } | undefined;
  if (text) {
    try {
      data = JSON.parse(text);
    } catch {
      // ignore non-JSON error body
    }
  }
  if (!resp.ok) {
    throw new ApiError(
      data?.error || `Request failed (${resp.status})`,
      resp.status,
      resp.status === 502 || resp.status === 503 || resp.status === 504
    );
  }
  return data as T;
}

export const api = {
  // Auth
  getAuthStatus: () => request<AuthStatusResponse>('/api/v1/auth/status'),
  setup: (body: { username: string; displayName: string; password: string; serverName?: string }) =>
    request<AuthResponse>('/api/v1/auth/setup', { method: 'POST', body: JSON.stringify(body) }),
  login: (username: string, password: string) =>
    request<AuthResponse>('/api/v1/auth/login', { method: 'POST', body: JSON.stringify({ username, password }) }),
  me: () => request<UserDto>('/api/v1/auth/me'),
  updateMe: (body: { displayName?: string; avatarColor?: string; currentPassword?: string; newPassword?: string }) =>
    request<UserDto>('/api/v1/auth/me', { method: 'PATCH', body: JSON.stringify(body) }),
  listUsers: () => request<UserDto[]>('/api/v1/auth/users'),
  createUser: (body: { username: string; displayName: string; password: string; isAdmin: boolean; avatarColor?: string }) =>
    request<UserDto>('/api/v1/auth/users', { method: 'POST', body: JSON.stringify(body) }),
  deleteUser: (id: string) => request<void>(`/api/v1/auth/users/${id}`, { method: 'DELETE' }),

  // System
  getSystemInfo: (refreshTools = false) => request<SystemInfoDto>(`/api/v1/system/info?refreshTools=${refreshTools}`),
  getSettings: () => request<SettingsDto>('/api/v1/system/settings'),
  updateSettings: (body: Partial<SettingsDto>) =>
    request<SettingsDto>('/api/v1/system/settings', { method: 'PUT', body: JSON.stringify(body) }),
  testTools: () => request('/api/v1/system/test-tools', { method: 'POST' }),

  // Libraries
  getLibraries: () => request<LibraryDto[]>('/api/v1/libraries'),
  createLibrary: (body: {
    name: string;
    path: string;
    type: LibraryType;
    autoUpscaleEnabled?: boolean;
    defaultUpscalePreset?: string;
    autoUpscaleMaxSourceHeight?: number;
    storageNodeId?: string;
  }) => request<LibraryDto>('/api/v1/libraries', { method: 'POST', body: JSON.stringify(body) }),
  deleteLibrary: (id: string) => request<void>(`/api/v1/libraries/${id}`, { method: 'DELETE' }),
  switchLibraryType: (id: string, type: LibraryType) =>
    request<LibraryDto>(`/api/v1/libraries/${id}/switch-type`, { method: 'POST', body: JSON.stringify({ type }) }),
  aiReclassifyLibrary: (id: string) =>
    request<{ status: string; reclassifiedCount: number }>(`/api/v1/libraries/${id}/ai-reclassify`, { method: 'POST' }),
  scanLibrary: (id: string) => request<{ status: string }>(`/api/v1/libraries/${id}/scan`, { method: 'POST' }),
  browseFs: (path?: string, storageNodeId?: string) => {
    const q = new URLSearchParams();
    if (path) q.set('path', path);
    if (storageNodeId) q.set('storageNodeId', storageNodeId);
    const qs = q.toString();
    return request<BrowseFsResponse>(`/api/v1/libraries/browse-fs${qs ? `?${qs}` : ''}`);
  },
  createDirectory: (parentPath: string, name: string, storageNodeId?: string) =>
    request<DirectoryEntryDto>('/api/v1/libraries/mkdir', {
      method: 'POST',
      body: JSON.stringify({ parentPath, name, storageNodeId })
    }),

  // Media
  getHome: () => request<HomeFeedDto>('/api/v1/media/home'),
  getItems: (params?: { libraryId?: string; type?: LibraryType; search?: string; upscaledOnly?: boolean; sort?: string }) => {
    const q = new URLSearchParams();
    if (params?.libraryId) q.set('libraryId', params.libraryId);
    if (params?.type) q.set('type', params.type);
    if (params?.search) q.set('search', params.search);
    if (params?.upscaledOnly) q.set('upscaledOnly', 'true');
    if (params?.sort) q.set('sort', params.sort);
    const qs = q.toString();
    return request<MediaItemSummaryDto[]>(`/api/v1/media/items${qs ? `?${qs}` : ''}`);
  },
  getSeries: (params?: { libraryId?: string; search?: string }) => {
    const q = new URLSearchParams();
    if (params?.libraryId) q.set('libraryId', params.libraryId);
    if (params?.search) q.set('search', params.search);
    const qs = q.toString();
    return request<SeriesSummaryDto[]>(`/api/v1/media/series${qs ? `?${qs}` : ''}`);
  },
  getSeriesDetail: (id: string) => request<SeriesDetailDto>(`/api/v1/media/series/${id}`),
  createSeries: (body: { title: string; libraryId?: string; overview?: string }) =>
    request<SeriesSummaryDto>('/api/v1/media/series', { method: 'POST', body: JSON.stringify(body) }),
  updateSeries: (id: string, body: { title: string; overview?: string }) =>
    request<SeriesSummaryDto>(`/api/v1/media/series/${id}`, { method: 'PATCH', body: JSON.stringify(body) }),
  mergeSeries: (id: string, targetSeriesId: string) =>
    request<SeriesSummaryDto>(`/api/v1/media/series/${id}/merge`, { method: 'POST', body: JSON.stringify({ targetSeriesId }) }),
  deleteSeries: (id: string) => request<void>(`/api/v1/media/series/${id}`, { method: 'DELETE' }),
  cleanupEmptySeries: () => request<{ removed: number }>('/api/v1/media/series/cleanup-empty', { method: 'POST' }),
  getItemDetail: (id: string) => request<MediaItemDetailDto>(`/api/v1/media/items/${id}`),
  updateItem: (id: string, body: { title?: string; seriesId?: string; newSeriesTitle?: string; seasonNumber?: number; episodeNumber?: number }) =>
    request<void>(`/api/v1/media/items/${id}`, { method: 'PATCH', body: JSON.stringify(body) }),
  updateProgress: (id: string, body: { positionSeconds: number; durationSeconds: number; isCompleted?: boolean; preferredVersionId?: string }) =>
    request(`/api/v1/media/items/${id}/progress`, { method: 'POST', body: JSON.stringify(body) }),
  clearProgress: (id: string) => request<void>(`/api/v1/media/items/${id}/progress`, { method: 'DELETE' }),
  deleteVersion: (versionId: string) => request<void>(`/api/v1/media/versions/${versionId}`, { method: 'DELETE' }),

  // Upscale
  getPresets: () => request<UpscalePresetDto[]>('/api/v1/upscale/presets'),
  getJobs: () => request<UpscaleJobDto[]>('/api/v1/upscale/jobs'),
  enqueueUpscale: (mediaItemId: string, presetId: string, sourceVersionId?: string) =>
    request<UpscaleJobDto>('/api/v1/upscale/jobs', {
      method: 'POST',
      body: JSON.stringify({ mediaItemId, presetId, sourceVersionId })
    }),
  batchUpscale: (body: { seriesId?: string; seasonNumber?: number; libraryId?: string; presetId: string; maxSourceHeight?: number }) =>
    request<{ enqueued: number }>('/api/v1/upscale/jobs/batch', { method: 'POST', body: JSON.stringify(body) }),
  cancelJob: (id: string) => request(`/api/v1/upscale/jobs/${id}/cancel`, { method: 'POST' }),
  retryJob: (id: string) => request(`/api/v1/upscale/jobs/${id}/retry`, { method: 'POST' }),
  deleteJob: (id: string) => request<void>(`/api/v1/upscale/jobs/${id}`, { method: 'DELETE' }),
  getUpscaleQueueStatus: () => request<UpscaleQueueStatusDto>('/api/v1/upscale/queue/status'),
  updateUpscaleQueuePolicy: (body: Partial<UpscaleQueueStatusDto>) =>
    request<UpscaleQueueStatusDto>('/api/v1/upscale/queue/policy', { method: 'PUT', body: JSON.stringify(body) }),
  generateUpscalePreview: (mediaItemId: string, presetId: string, startSeconds = 10, durationSeconds = 4) =>
    request<UpscalePreviewResponse>('/api/v1/upscale/preview', {
      method: 'POST',
      body: JSON.stringify({ mediaItemId, presetId, startSeconds, durationSeconds })
    }),
  purgeWatchedUpscales: () =>
    request<{ removedCount: number; freedBytes: number }>('/api/v1/upscale/purge-watched', { method: 'POST' }),

  // Posters, Bulk, Surprise Me, Collections, Favorites & Stats
  surpriseMe: () => request<MediaItemSummaryDto>('/api/v1/media/surprise'),
  framePreviewUrl: (itemId: string, ts: number) =>
    `/api/v1/media/items/${itemId}/frame-preview?ts=${ts.toFixed(1)}&token=${encodeURIComponent(getToken() || '')}`,
  setPosterFromFrame: (itemId: string, timestampSeconds: number, applyToSeries = false) =>
    request<{ posterUrl: string }>(`/api/v1/media/items/${itemId}/poster/from-frame`, {
      method: 'POST',
      body: JSON.stringify({ timestampSeconds, applyToSeries })
    }),
  uploadSeriesPoster: async (seriesId: string, file: File) => {
    const fd = new FormData();
    fd.append('file', file);
    const resp = await fetch(`/api/v1/media/series/${seriesId}/poster/upload`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${getToken() || ''}` },
      body: fd
    });
    if (!resp.ok) throw new Error('Poster upload failed');
    return resp.json() as Promise<{ posterUrl: string }>;
  },
  bulkMediaAction: (body: {
    mediaItemIds: string[];
    action: 'move' | 'mark-watched' | 'mark-unwatched' | 'add-to-collection';
    targetSeriesId?: string;
    newSeriesTitle?: string;
    collectionId?: string;
  }) => request<{ affected: number }>('/api/v1/media/bulk', { method: 'POST', body: JSON.stringify(body) }),

  getFavorites: () => request<FavoritesResponse>('/api/v1/collections/favorites'),
  toggleFavorite: (body: { mediaItemId?: string; seriesId?: string }) =>
    request<{ isFavorite: boolean }>('/api/v1/collections/favorites/toggle', { method: 'POST', body: JSON.stringify(body) }),
  getCollections: (pinnedOnly = false) =>
    request<CollectionSummaryDto[]>(`/api/v1/collections${pinnedOnly ? '?pinnedOnly=true' : ''}`),
  getCollectionDetail: (id: string) => request<CollectionDetailDto>(`/api/v1/collections/${id}`),
  createCollection: (body: { name: string; description?: string; pinnedToHome?: boolean }) =>
    request<CollectionSummaryDto>('/api/v1/collections', { method: 'POST', body: JSON.stringify(body) }),
  updateCollection: (id: string, body: { name?: string; description?: string; pinnedToHome?: boolean }) =>
    request<CollectionSummaryDto>(`/api/v1/collections/${id}`, { method: 'PATCH', body: JSON.stringify(body) }),
  deleteCollection: (id: string) => request<void>(`/api/v1/collections/${id}`, { method: 'DELETE' }),
  addToCollection: (id: string, body: { mediaItemId?: string; seriesId?: string }) =>
    request(`/api/v1/collections/${id}/items`, { method: 'POST', body: JSON.stringify(body) }),
  removeFromCollection: (id: string, params: { mediaItemId?: string; seriesId?: string }) => {
    const q = new URLSearchParams();
    if (params.mediaItemId) q.set('mediaItemId', params.mediaItemId);
    if (params.seriesId) q.set('seriesId', params.seriesId);
    return request<void>(`/api/v1/collections/${id}/items?${q.toString()}`, { method: 'DELETE' });
  },
  getWatchStats: () => request<WatchStatsDto>('/api/v1/system/stats'),

  // Streaming URL helpers
  directStreamUrl: (versionId: string) => `/api/v1/stream/${versionId}/direct?token=${encodeURIComponent(getToken() || '')}`,
  hlsStreamUrl: (versionId: string, quality = '1080p', audioTrack = 0) =>
    `/api/v1/stream/${versionId}/hls/master.m3u8?quality=${encodeURIComponent(quality)}&audioTrack=${audioTrack}&token=${encodeURIComponent(getToken() || '')}`,
  subtitleUrl: (versionId: string, index: number) =>
    `/api/v1/stream/${versionId}/subtitles/${index}.vtt?token=${encodeURIComponent(getToken() || '')}`,
  uploadSubtitle: async (versionId: string, file: File) => {
    const fd = new FormData();
    fd.append('file', file);
    const resp = await fetch(`/api/v1/stream/${versionId}/subtitles/upload`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${getToken() || ''}` },
      body: fd
    });
    if (!resp.ok) throw new Error('Subtitle upload failed');
    return resp.json() as Promise<{ index: number; language: string; title: string; codec: string; isExternal: boolean }>;
  },
  getStoryboard: (versionId: string) =>
    request<{
      imageUrl: string;
      columns: number;
      rows: number;
      tileWidth: number;
      tileHeight: number;
      intervalSeconds: number;
      totalTiles: number;
      durationSeconds: number;
    }>(`/api/v1/stream/${versionId}/storyboard`),

  // Downloads Hub (Admin-only)
  getDownloads: () => request<DownloadsOverviewDto>('/api/v1/downloads'),
  getVpnStatus: (refresh = false) => request<VpnStatusDto>(`/api/v1/downloads/vpn/status?refresh=${refresh}`),
  getNetworkInterfaces: () => request<NetworkInterfaceInfoDto[]>('/api/v1/downloads/vpn/interfaces'),
  rememberHomeIp: (clear = false) =>
    request<{ message: string }>(`/api/v1/downloads/vpn/home-ip?clear=${clear}`, { method: 'POST' }),
  getDownloadPolicy: () => request<DownloadPolicyDto>('/api/v1/downloads/policy'),
  updateDownloadPolicy: (patch: Record<string, unknown>) =>
    request<DownloadPolicyDto>('/api/v1/downloads/policy', {
      method: 'PUT',
      body: JSON.stringify(patch)
    }),
  testQBittorrent: () => request<QBittorrentTestResultDto>('/api/v1/downloads/qbittorrent/test', { method: 'POST' }),
  addMagnetDownload: (magnetUri: string, backend?: string, overrides?: DownloadOverridesDto) =>
    request<DownloadJobDto>('/api/v1/downloads/torrent/magnet', {
      method: 'POST',
      body: JSON.stringify({ magnetUri, backend, overrides })
    }),
  inspectTorrentFile: async (file: File) => {
    const fd = new FormData();
    fd.append('file', file);
    const resp = await fetch('/api/v1/downloads/torrent/inspect', {
      method: 'POST',
      headers: { Authorization: `Bearer ${getToken() || ''}` },
      body: fd
    });
    if (!resp.ok) {
      const body = await resp.json().catch(() => ({}));
      throw new Error(body.error || 'Could not inspect .torrent file');
    }
    return resp.json() as Promise<TorrentInspectResponse>;
  },
  addTorrentFileDownload: async (file: File, backend?: string, overrides?: DownloadOverridesDto) => {
    const fd = new FormData();
    fd.append('file', file);
    if (backend) fd.append('backend', backend);
    if (overrides) fd.append('overridesJson', JSON.stringify(overrides));
    const resp = await fetch('/api/v1/downloads/torrent/file', {
      method: 'POST',
      headers: { Authorization: `Bearer ${getToken() || ''}` },
      body: fd
    });
    if (!resp.ok) {
      const body = await resp.json().catch(() => ({}));
      throw new Error(body.error || 'Failed to add .torrent file');
    }
    return resp.json() as Promise<DownloadJobDto>;
  },
  addHttpDownload: (url: string, customFileName?: string, overrides?: DownloadOverridesDto) =>
    request<DownloadJobDto>('/api/v1/downloads/http', {
      method: 'POST',
      body: JSON.stringify({ url, customFileName, overrides })
    }),
  probeYtDlp: (url: string) =>
    request<YtDlpProbeResponse>('/api/v1/downloads/ytdlp/probe', {
      method: 'POST',
      body: JSON.stringify({ url })
    }),
  addYtDlpDownload: (url: string, quality?: string, container?: string, overrides?: DownloadOverridesDto) =>
    request<DownloadJobDto>('/api/v1/downloads/ytdlp', {
      method: 'POST',
      body: JSON.stringify({ url, quality, container, overrides })
    }),
  installYtDlp: () => request<{ installed: boolean; path: string }>('/api/v1/downloads/tools/install-ytdlp', { method: 'POST' }),
  uploadLanFile: (
    file: File,
    overrides?: DownloadOverridesDto,
    onProgress?: (pct: number) => void
  ): Promise<DownloadJobDto> =>
    new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open('POST', '/api/v1/downloads/upload');
      xhr.setRequestHeader('Authorization', `Bearer ${getToken() || ''}`);
      xhr.upload.onprogress = (ev) => {
        if (ev.lengthComputable && onProgress) {
          onProgress(Math.round((ev.loaded / ev.total) * 100));
        }
      };
      xhr.onload = () => {
        if (xhr.status >= 200 && xhr.status < 300) {
          resolve(JSON.parse(xhr.responseText));
        } else {
          try {
            const err = JSON.parse(xhr.responseText);
            reject(new Error(err.error || `Upload failed (${xhr.status})`));
          } catch {
            reject(new Error(`Upload failed (${xhr.status})`));
          }
        }
      };
      xhr.onerror = () => reject(new Error('Network error during upload'));
      const fd = new FormData();
      fd.append('file', file);
      if (overrides) fd.append('overridesJson', JSON.stringify(overrides));
      xhr.send(fd);
    }),
  getDownloadFiles: (id: string) => request<DownloadFileEntryDto[]>(`/api/v1/downloads/${id}/files`),
  setDownloadFiles: (id: string, selectedIndices: number[]) =>
    request<void>(`/api/v1/downloads/${id}/files`, {
      method: 'PUT',
      body: JSON.stringify(selectedIndices)
    }),
  pauseDownload: (id: string) => request<void>(`/api/v1/downloads/${id}/pause`, { method: 'POST' }),
  resumeDownload: (id: string) => request<void>(`/api/v1/downloads/${id}/resume`, { method: 'POST' }),
  importDownload: (
    id: string,
    body: {
      targetLibraryId?: string;
      targetSubfolder?: string;
      transferMode?: DownloadTransferMode;
      autoScan?: boolean;
      autoAiClassify?: boolean;
      autoUpscalePresetId?: string;
    } = {}
  ) =>
    request<{ success: boolean; importedPaths: string[]; message: string }>(`/api/v1/downloads/${id}/import`, {
      method: 'POST',
      body: JSON.stringify(body)
    }),
  deleteDownload: (id: string, deleteFiles = false) =>
    request<void>(`/api/v1/downloads/${id}?deleteFiles=${deleteFiles}`, { method: 'DELETE' }),
  clearCompletedDownloads: () => request<{ removed: number }>('/api/v1/downloads/clear-completed', { method: 'POST' }),

  // Distributed GPU Compute Nodes (Admin-only)
  getComputeNodes: () => request<ComputeNodesOverviewDto>('/api/v1/compute/nodes'),
  discoverComputeNodes: () => request<DiscoveredComputeNodeDto[]>('/api/v1/compute/nodes/discover', { method: 'POST' }),
  testComputeNode: (baseUrl: string, apiKey: string) =>
    request<{ connected: boolean; message: string }>('/api/v1/compute/nodes/test', {
      method: 'POST',
      body: JSON.stringify({ baseUrl, apiKey })
    }),
  createComputeNode: (body: {
    name: string;
    baseUrl: string;
    apiKey: string;
    priority?: number;
    enableUpscaling?: boolean;
    enableHlsTranscoding?: boolean;
    enableSlm?: boolean;
    macAddress?: string;
    pathMappings?: { storagePrefix: string; computePrefix: string }[];
  }) =>
    request<ComputeNodeDto>('/api/v1/compute/nodes', {
      method: 'POST',
      body: JSON.stringify(body)
    }),
  updateComputeNode: (id: string, patch: Record<string, unknown>) =>
    request<ComputeNodeDto>(`/api/v1/compute/nodes/${id}`, {
      method: 'PUT',
      body: JSON.stringify(patch)
    }),
  deleteComputeNode: (id: string) => request<void>(`/api/v1/compute/nodes/${id}`, { method: 'DELETE' }),
  wakeComputeNode: (id: string) =>
    request<{ sent: boolean; message: string }>(`/api/v1/compute/nodes/${id}/wake`, { method: 'POST' }),
  updateComputeSettings: (patch: { allowLocalFallback?: boolean; advertiseServerUrl?: string }) =>
    request<void>('/api/v1/compute/settings', {
      method: 'PUT',
      body: JSON.stringify(patch)
    }),

  // Distributed Storage Nodes (Admin-only)
  getStorageNodes: () => request<StorageNodesOverviewDto>('/api/v1/storage-nodes'),
  discoverStorageNodes: () => request<DiscoveredStorageNodeDto[]>('/api/v1/storage-nodes/discover', { method: 'POST' }),
  testStorageNode: (baseUrl: string, apiKey: string) =>
    request<{ connected: boolean; message: string }>('/api/v1/storage-nodes/test', {
      method: 'POST',
      body: JSON.stringify({ baseUrl, apiKey })
    }),
  createStorageNode: (body: {
    name: string;
    baseUrl: string;
    apiKey: string;
    priority?: number;
    allowUpscaleOutputs?: boolean;
    allowDownloadImports?: boolean;
    macAddress?: string;
  }) =>
    request<StorageNodeDto>('/api/v1/storage-nodes', {
      method: 'POST',
      body: JSON.stringify(body)
    }),
  updateStorageNode: (id: string, patch: Record<string, unknown>) =>
    request<StorageNodeDto>(`/api/v1/storage-nodes/${id}`, {
      method: 'PUT',
      body: JSON.stringify(patch)
    }),
  deleteStorageNode: (id: string) => request<void>(`/api/v1/storage-nodes/${id}`, { method: 'DELETE' }),
  wakeStorageNode: (id: string) =>
    request<{ sent: boolean; message: string }>(`/api/v1/storage-nodes/${id}/wake`, { method: 'POST' }),
  updateStorageSettings: (patch: {
    upscalePlacementMode?: StorageWritePlacementMode;
    pinnedStorageNodeId?: string;
    clearPinnedStorageNode?: boolean;
    directStreamRedirect?: boolean;
  }) =>
    request<void>('/api/v1/storage-nodes/settings', {
      method: 'PUT',
      body: JSON.stringify(patch)
    })
};

export function formatDuration(seconds: number): string {
  if (!seconds || seconds <= 0) return '0m';
  const h = Math.floor(seconds / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  if (h > 0) return `${h}h ${m}m`;
  return `${Math.max(1, m)}m`;
}

export function formatBytes(bytes: number): string {
  if (!bytes) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let val = bytes;
  let i = 0;
  while (val >= 1024 && i < units.length - 1) {
    val /= 1024;
    i++;
  }
  return `${val.toFixed(i >= 2 ? 1 : 0)} ${units[i]}`;
}
