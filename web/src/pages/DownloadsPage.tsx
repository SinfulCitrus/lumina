import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  AlertTriangle,
  ArrowDown,
  ArrowUp,
  CheckCircle2,
  ChevronDown,
  ChevronUp,
  Download,
  FileCheck,
  FolderInput,
  HardDrive,
  Pause,
  Play,
  Plus,
  RefreshCw,
  Settings,
  ShieldAlert,
  ShieldCheck,
  Trash2,
  X
} from 'lucide-react';
import { api, formatBytes, isOfflineError } from '../api';
import { AddDownloadModal } from '../components/AddDownloadModal';
import { ServerOfflineState } from '../components/ServerOfflineState';
import { useEvents } from '../context/EventsContext';
import type {
  DownloadFileEntryDto,
  DownloadJobDto,
  DownloadPolicyDto,
  DownloadsOverviewDto,
  LibraryDto,
  UpscalePresetDto
} from '../types';

type FilterTab = 'all' | 'active' | 'seeding' | 'awaiting' | 'completed' | 'failed';

function formatSpeed(bps: number): string {
  if (!bps || bps <= 0) return '0 B/s';
  return `${formatBytes(bps)}/s`;
}

function formatEta(sec?: number): string {
  if (!sec || sec <= 0 || !Number.isFinite(sec)) return '—';
  const h = Math.floor(sec / 3600);
  const m = Math.floor((sec % 3600) / 60);
  const s = Math.floor(sec % 60);
  if (h > 0) return `${h}h ${m}m`;
  if (m > 0) return `${m}m ${s}s`;
  return `${s}s`;
}

export const DownloadsPage: React.FC = () => {
  const { reconnectCount, offline: eventsOffline, downloadProgress, lastDownloadUpdate, vpnStatusEvent } = useEvents();
  const [overview, setOverview] = useState<DownloadsOverviewDto | null>(null);
  const [policy, setPolicy] = useState<DownloadPolicyDto | null>(null);
  const [libraries, setLibraries] = useState<LibraryDto[]>([]);
  const [presets, setPresets] = useState<UpscalePresetDto[]>([]);
  const [offlineError, setOfflineError] = useState(false);
  const [filter, setFilter] = useState<FilterTab>('all');
  const [showAdd, setShowAdd] = useState(false);
  const [showChecklist, setShowChecklist] = useState(false);
  const [toast, setToast] = useState<string | null>(null);

  // Selective file picker modal for an active torrent
  const [filesJob, setFilesJob] = useState<DownloadJobDto | null>(null);
  const [jobFiles, setJobFiles] = useState<DownloadFileEntryDto[]>([]);
  const [selectedIndices, setSelectedIndices] = useState<number[]>([]);

  const loadStatic = async () => {
    try {
      const [pol, libs, pres] = await Promise.all([
        api.getDownloadPolicy(),
        api.getLibraries(),
        api.getPresets()
      ]);
      setPolicy(pol);
      setLibraries(libs);
      setPresets(pres);
      setOfflineError(false);
    } catch (err) {
      if (isOfflineError(err)) setOfflineError(true);
    }
  };

  const loadOverview = async () => {
    try {
      const ov = await api.getDownloads();
      setOverview(ov);
      setOfflineError(false);
    } catch (err) {
      if (isOfflineError(err)) setOfflineError(true);
    }
  };

  const loadAll = async () => {
    await Promise.all([loadOverview(), loadStatic()]);
  };

  useEffect(() => {
    loadStatic();
  }, [reconnectCount]);

  useEffect(() => {
    loadOverview();
  }, [lastDownloadUpdate, reconnectCount]);

  // Slow visibility-gated background refresh (25s, skipped when tab is hidden)
  useEffect(() => {
    const t = window.setInterval(() => {
      if (!document.hidden) loadOverview();
    }, 25000);
    const onVis = () => {
      if (!document.hidden) loadOverview();
    };
    document.addEventListener('visibilitychange', onVis);
    return () => {
      window.clearInterval(t);
      document.removeEventListener('visibilitychange', onVis);
    };
  }, []);

  if ((!overview || !policy) && (offlineError || eventsOffline)) {
    return <ServerOfflineState onRetry={loadAll} />;
  }

  if (!overview || !policy) {
    return <div className="p-8 text-slate-400">Loading Downloads Hub...</div>;
  }

  const vpn = vpnStatusEvent ?? overview.vpn;

  // Merge live SignalR progress into jobs
  const mergedJobs: DownloadJobDto[] = overview.jobs.map((j) => {
    const live = downloadProgress[j.id];
    if (!live) return j;
    return {
      ...j,
      name: live.name || j.name,
      status: live.status,
      progressPercent: live.progressPercent,
      downloadedBytes: live.downloadedBytes,
      totalBytes: Math.max(j.totalBytes, live.totalBytes),
      uploadedBytes: live.uploadedBytes,
      downloadSpeedBytesPerSec: live.downloadSpeedBytesPerSec,
      uploadSpeedBytesPerSec: live.uploadSpeedBytesPerSec,
      seeders: live.seeders,
      leechers: live.leechers,
      etaSeconds: live.etaSeconds,
      ratio: live.ratio,
      statusMessage: live.statusMessage ?? j.statusMessage,
      errorMessage: live.errorMessage ?? j.errorMessage
    };
  });

  const totalDl = mergedJobs.reduce((acc, j) => acc + (j.downloadSpeedBytesPerSec || 0), 0);
  const totalUl = mergedJobs.reduce((acc, j) => acc + (j.uploadSpeedBytesPerSec || 0), 0);

  const filteredJobs = mergedJobs.filter((j) => {
    if (filter === 'active') return ['Queued', 'ResolvingMetadata', 'Downloading', 'PostProcessing', 'Paused', 'PausedVpn'].includes(j.status);
    if (filter === 'seeding') return j.status === 'Seeding';
    if (filter === 'awaiting') return j.status === 'AwaitingImport';
    if (filter === 'completed') return j.status === 'Completed';
    if (filter === 'failed') return j.status === 'Failed' || j.status === 'Cancelled';
    return true;
  });

  const openFilesModal = async (job: DownloadJobDto) => {
    setFilesJob(job);
    const files = await api.getDownloadFiles(job.id);
    setJobFiles(files);
    setSelectedIndices(files.filter((f) => f.selected).map((f) => f.index));
  };

  const saveSelectedFiles = async () => {
    if (!filesJob) return;
    await api.setDownloadFiles(filesJob.id, selectedIndices);
    setFilesJob(null);
    setToast('Updated torrent file selection');
  };

  const toggleQueuePause = async () => {
    const updated = await api.updateDownloadPolicy({ isQueuePaused: !policy.isQueuePaused });
    setPolicy(updated);
    loadAll();
  };

  const methodBadge = (m: DownloadJobDto['method']) => {
    if (m === 'TorrentBuiltIn') return ['Torrent', 'bg-fuchsia-500/20 text-fuchsia-300'];
    if (m === 'TorrentQBittorrent') return ['qBit', 'bg-sky-500/20 text-sky-300'];
    if (m === 'YtDlp') return ['yt-dlp', 'bg-rose-500/20 text-rose-300'];
    if (m === 'DirectHttp') return ['HTTP', 'bg-indigo-500/20 text-indigo-300'];
    return ['Upload', 'bg-emerald-500/20 text-emerald-300'];
  };

  return (
    <div className="p-6 md:p-8 max-w-6xl mx-auto space-y-6">
      {/* Header */}
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-extrabold text-white flex items-center gap-2.5">
            <Download className="h-6 w-6 text-indigo-400" /> Downloads Hub
          </h1>
          <p className="text-xs text-slate-400 mt-1">
            VPN-protected torrents, web video, direct URLs & LAN uploads with automated library import
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <button
            onClick={() => setShowAdd(true)}
            className="inline-flex items-center gap-1.5 rounded-xl bg-indigo-600 hover:bg-indigo-500 px-4 py-2.5 text-xs font-semibold text-white shadow-lg shadow-indigo-600/25"
          >
            <Plus className="h-4 w-4" /> Add Download
          </button>
          <button
            onClick={toggleQueuePause}
            className={`inline-flex items-center gap-1.5 rounded-xl px-3.5 py-2.5 text-xs font-semibold border ${
              policy.isQueuePaused
                ? 'bg-emerald-600/20 border-emerald-400/40 text-emerald-200 hover:bg-emerald-600/30'
                : 'bg-white/10 border-white/10 text-slate-200 hover:bg-white/15'
            }`}
          >
            {policy.isQueuePaused ? <Play className="h-3.5 w-3.5" /> : <Pause className="h-3.5 w-3.5" />}
            {policy.isQueuePaused ? 'Resume Queue' : 'Pause Queue'}
          </button>
          <Link
            to="/settings#settings-downloads"
            className="inline-flex items-center gap-1.5 rounded-xl bg-white/10 hover:bg-white/15 border border-white/10 px-3.5 py-2.5 text-xs font-semibold text-white"
          >
            <Settings className="h-3.5 w-3.5" /> Download Settings
          </Link>
          <button
            onClick={async () => {
              const res = await api.clearCompletedDownloads();
              setToast(`Cleared ${res.removed} finished item(s)`);
              loadAll();
            }}
            className="rounded-xl bg-white/5 hover:bg-white/10 px-3 py-2.5 text-xs text-slate-300"
          >
            Clear Finished
          </button>
        </div>
      </div>

      {/* Live VPN Shield & Pre-Flight Anonymity Banner */}
      <div
        className={`rounded-2xl border overflow-hidden transition-colors ${
          vpn.protected
            ? 'bg-emerald-950/25 border-emerald-500/30'
            : vpn.requireVpnForTorrents
              ? 'bg-red-950/30 border-red-500/40'
              : 'bg-amber-950/25 border-amber-500/35'
        }`}
      >
        <div className="px-5 py-3.5 flex flex-wrap items-center justify-between gap-3">
          <div className="flex items-center gap-3 min-w-0">
            {vpn.protected ? (
              <div className="rounded-xl bg-emerald-500/20 p-2 text-emerald-400">
                <ShieldCheck className="h-5 w-5" />
              </div>
            ) : (
              <div className="rounded-xl bg-red-500/20 p-2 text-red-400">
                <ShieldAlert className="h-5 w-5" />
              </div>
            )}
            <div className="min-w-0">
              <div className="text-sm font-bold text-white flex flex-wrap items-center gap-2">
                <span>{vpn.protected ? 'VPN Protected' : vpn.requireVpnForTorrents ? 'VPN Disconnected — Torrents Blocked' : 'VPN Unprotected'}</span>
                {vpn.activeInterfaceName && (
                  <span className="rounded-full bg-white/10 px-2.5 py-0.5 text-[11px] font-mono text-emerald-200">
                    {vpn.activeInterfaceName}
                  </span>
                )}
                {vpn.externalIp && (
                  <span className="rounded-full bg-black/40 px-2.5 py-0.5 text-[11px] font-mono text-slate-200">
                    Exit IP: {vpn.externalIp}
                  </span>
                )}
              </div>
              <div className="text-xs text-slate-300 mt-0.5">
                {vpn.protected
                  ? vpn.requireVpnForTorrents
                    ? 'Encrypted tunnel active · fail-closed kill-switch armed'
                    : 'Tunnel active · kill-switch is disabled in Settings'
                  : vpn.reason}
              </div>
            </div>
          </div>

          <div className="flex items-center gap-2">
            <button
              onClick={async () => {
                await api.getVpnStatus(true);
                loadAll();
              }}
              className="rounded-lg bg-white/10 hover:bg-white/20 p-2 text-slate-200"
              title="Refresh VPN & Exit IP"
            >
              <RefreshCw className="h-3.5 w-3.5" />
            </button>
            <button
              onClick={() => setShowChecklist((s) => !s)}
              className="inline-flex items-center gap-1.5 rounded-lg bg-white/10 hover:bg-white/20 px-3 py-1.5 text-xs font-semibold text-white"
            >
              Anonymity Checklist ({vpn.checks.filter((c) => c.passed).length}/{vpn.checks.length})
              {showChecklist ? <ChevronUp className="h-3.5 w-3.5" /> : <ChevronDown className="h-3.5 w-3.5" />}
            </button>
          </div>
        </div>

        {showChecklist && (
          <div className="border-t border-white/10 bg-black/25 px-5 py-3.5 grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-2.5">
            {vpn.checks.map((chk) => (
              <div key={chk.id} className="flex items-start gap-2 rounded-xl bg-black/30 border border-white/5 p-2.5 text-xs">
                {chk.passed ? (
                  <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-400 mt-0.5" />
                ) : (
                  <AlertTriangle className={`h-4 w-4 shrink-0 mt-0.5 ${chk.severity === 'block' ? 'text-red-400' : 'text-amber-400'}`} />
                )}
                <div className="min-w-0">
                  <div className="font-semibold text-white">{chk.label}</div>
                  <div className="text-[11px] text-slate-400">{chk.detail}</div>
                </div>
              </div>
            ))}
          </div>
        )}
      </div>

      {/* Telemetry Strip */}
      <div className="grid grid-cols-2 md:grid-cols-4 gap-3">
        <div className="rounded-2xl bg-surface border border-white/10 p-4">
          <div className="text-[11px] text-slate-400 flex items-center gap-1">
            <ArrowDown className="h-3.5 w-3.5 text-emerald-400" /> Download Speed
          </div>
          <div className="text-lg font-bold text-white mt-1">{formatSpeed(totalDl)}</div>
        </div>
        <div className="rounded-2xl bg-surface border border-white/10 p-4">
          <div className="text-[11px] text-slate-400 flex items-center gap-1">
            <ArrowUp className="h-3.5 w-3.5 text-indigo-400" /> Upload Speed
          </div>
          <div className="text-lg font-bold text-white mt-1">{formatSpeed(totalUl)}</div>
        </div>
        <div className="rounded-2xl bg-surface border border-white/10 p-4">
          <div className="text-[11px] text-slate-400">Queue State</div>
          <div className="text-sm font-bold text-white mt-1.5 truncate">{overview.queueStateReason}</div>
        </div>
        <div
          className={`rounded-2xl border p-4 ${
            overview.diskLowWarning ? 'bg-red-500/15 border-red-500/35' : 'bg-surface border-white/10'
          }`}
        >
          <div className="text-[11px] text-slate-400 flex items-center gap-1">
            <HardDrive className="h-3.5 w-3.5 text-sky-400" /> Free Staging Disk
          </div>
          <div className="text-lg font-bold text-white mt-1">{formatBytes(overview.freeDiskBytes)}</div>
        </div>
      </div>

      {toast && (
        <div className="rounded-xl bg-indigo-500/20 border border-indigo-400/40 px-4 py-2.5 text-xs text-indigo-200 flex items-center justify-between">
          <span>{toast}</span>
          <button onClick={() => setToast(null)} className="text-indigo-300 hover:text-white">
            <X className="h-4 w-4" />
          </button>
        </div>
      )}

      {/* Filter Tabs */}
      <div className="flex flex-wrap gap-1.5">
        {([
          ['all', `All (${mergedJobs.length})`],
          ['active', `Active (${overview.activeCount})`],
          ['seeding', `Seeding (${overview.seedingCount})`],
          ['awaiting', `Awaiting Import (${overview.awaitingImportCount})`],
          ['completed', 'Completed'],
          ['failed', 'Failed']
        ] as [FilterTab, string][]).map(([id, label]) => (
          <button
            key={id}
            onClick={() => setFilter(id)}
            className={`rounded-xl px-3.5 py-1.5 text-xs font-semibold transition-colors ${
              filter === id ? 'bg-indigo-600 text-white' : 'bg-surface border border-white/10 text-slate-400 hover:text-white'
            }`}
          >
            {label}
          </button>
        ))}
      </div>

      {/* Job Cards */}
      {filteredJobs.length === 0 ? (
        <div className="rounded-2xl bg-surface/60 border border-white/10 p-12 text-center space-y-3">
          <Download className="h-10 w-10 text-slate-600 mx-auto" />
          <div className="text-sm font-semibold text-slate-300">No downloads in this view</div>
          <p className="text-xs text-slate-500">
            Click <span className="text-indigo-300 font-semibold">Add Download</span> to queue a torrent, web video, direct URL, or upload from another device.
          </p>
        </div>
      ) : (
        <div className="space-y-3">
          {filteredJobs.map((job) => {
            const [mLabel, mCls] = methodBadge(job.method);
            const isTorrent = job.method === 'TorrentBuiltIn' || job.method === 'TorrentQBittorrent';
            const canPause = ['Downloading', 'ResolvingMetadata', 'Seeding', 'Queued'].includes(job.status);
            const canResume = ['Paused', 'PausedVpn', 'Failed'].includes(job.status);

            return (
              <div key={job.id} className="rounded-2xl bg-surface border border-white/10 p-4 space-y-3">
                <div className="flex flex-wrap items-start justify-between gap-3">
                  <div className="min-w-0 flex-1">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className={`rounded-full px-2 py-0.5 text-[10px] font-bold uppercase ${mCls}`}>{mLabel}</span>
                      <span className="font-semibold text-sm text-white truncate">{job.name}</span>
                      {job.targetLibraryName && (
                        <span className="rounded-full bg-white/10 px-2 py-0.5 text-[10px] text-slate-300">
                          → {job.targetLibraryName}
                        </span>
                      )}
                      <span
                        className={`rounded-full px-2 py-0.5 text-[10px] font-semibold ${
                          job.status === 'Completed'
                            ? 'bg-emerald-500/20 text-emerald-300'
                            : job.status === 'PausedVpn' || job.status === 'Failed'
                              ? 'bg-red-500/20 text-red-300'
                              : job.status === 'AwaitingImport'
                                ? 'bg-amber-500/20 text-amber-200'
                                : 'bg-indigo-500/20 text-indigo-200'
                        }`}
                      >
                        {job.status === 'PausedVpn' ? 'Kill-Switch Paused' : job.status}
                      </span>
                    </div>

                    <div className="mt-1.5 flex flex-wrap gap-x-4 gap-y-1 text-xs text-slate-400">
                      <span>
                        {formatBytes(job.downloadedBytes)}
                        {job.totalBytes > 0 ? ` / ${formatBytes(job.totalBytes)}` : ''} ({job.progressPercent.toFixed(1)}%)
                      </span>
                      {job.downloadSpeedBytesPerSec > 0 && (
                        <span className="text-emerald-300 font-medium">↓ {formatSpeed(job.downloadSpeedBytesPerSec)}</span>
                      )}
                      {job.uploadSpeedBytesPerSec > 0 && (
                        <span className="text-indigo-300">↑ {formatSpeed(job.uploadSpeedBytesPerSec)}</span>
                      )}
                      {isTorrent && (
                        <span>
                          S:{job.seeders} / L:{job.leechers} · Ratio {job.ratio.toFixed(2)}
                        </span>
                      )}
                      {job.etaSeconds && job.status === 'Downloading' && <span>ETA {formatEta(job.etaSeconds)}</span>}
                    </div>
                  </div>

                  {/* Actions */}
                  <div className="flex items-center gap-1.5 shrink-0">
                    {isTorrent && (
                      <button
                        onClick={() => openFilesModal(job)}
                        title="Select files in torrent"
                        className="rounded-lg bg-white/10 hover:bg-white/20 p-2 text-slate-200"
                      >
                        <FileCheck className="h-4 w-4" />
                      </button>
                    )}
                    {(job.status === 'AwaitingImport' || (job.status === 'Seeding' && !job.importedAt)) && (
                      <button
                        onClick={async () => {
                          try {
                            const res = await api.importDownload(job.id);
                            setToast(res.message);
                            loadAll();
                          } catch (e: unknown) {
                            setToast(e instanceof Error ? e.message : 'Import failed');
                          }
                        }}
                        className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 hover:bg-emerald-500 px-3 py-1.5 text-xs font-semibold text-white"
                      >
                        <FolderInput className="h-3.5 w-3.5" /> Import Now
                      </button>
                    )}
                    {canPause && (
                      <button
                        onClick={async () => {
                          await api.pauseDownload(job.id);
                          loadAll();
                        }}
                        title="Pause"
                        className="rounded-lg bg-white/10 hover:bg-white/20 p-2 text-slate-200"
                      >
                        <Pause className="h-4 w-4" />
                      </button>
                    )}
                    {canResume && (
                      <button
                        onClick={async () => {
                          try {
                            await api.resumeDownload(job.id);
                            loadAll();
                          } catch (e: unknown) {
                            setToast(e instanceof Error ? e.message : 'Cannot resume');
                          }
                        }}
                        title="Resume / Retry"
                        className="rounded-lg bg-indigo-600/80 hover:bg-indigo-500 p-2 text-white"
                      >
                        <Play className="h-4 w-4" />
                      </button>
                    )}
                    <button
                      onClick={async () => {
                        const delFiles = window.confirm('Also delete staged download files from disk? Click Cancel to remove from list only.');
                        await api.deleteDownload(job.id, delFiles);
                        loadAll();
                      }}
                      title="Remove"
                      className="rounded-lg bg-white/5 hover:bg-red-500/20 p-2 text-slate-400 hover:text-red-300"
                    >
                      <Trash2 className="h-4 w-4" />
                    </button>
                  </div>
                </div>

                {/* Progress bar */}
                <div className="h-1.5 w-full rounded-full bg-white/10 overflow-hidden">
                  <div
                    className={`h-full transition-all duration-500 ${
                      job.status === 'Completed'
                        ? 'bg-emerald-400'
                        : job.status === 'Failed' || job.status === 'PausedVpn'
                          ? 'bg-red-400'
                          : 'bg-indigo-500'
                    }`}
                    style={{ width: `${Math.min(100, Math.max(0, job.progressPercent))}%` }}
                  />
                </div>

                {(job.errorMessage || job.statusMessage) && (
                  <div className={`text-xs ${job.errorMessage ? 'text-red-300' : 'text-slate-400'}`}>
                    {job.errorMessage || job.statusMessage}
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}

      {showAdd && (
        <AddDownloadModal
          policy={policy}
          vpn={vpn}
          libraries={libraries}
          presets={presets}
          onClose={() => setShowAdd(false)}
          onAdded={(m) => {
            setToast(m);
            loadAll();
          }}
          onPolicyChanged={loadAll}
        />
      )}

      {/* Selective File Picker Modal for Active Torrent */}
      {filesJob && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4">
          <div className="w-full max-w-xl rounded-2xl bg-surface border border-white/10 p-5 space-y-4 shadow-2xl">
            <div className="flex items-center justify-between">
              <h3 className="font-semibold text-white truncate pr-3">Files — {filesJob.name}</h3>
              <button onClick={() => setFilesJob(null)} className="text-slate-400 hover:text-white">
                <X className="h-4 w-4" />
              </button>
            </div>
            {jobFiles.length === 0 ? (
              <div className="text-xs text-slate-400 py-6 text-center">Metadata not resolved yet — check back in a moment.</div>
            ) : (
              <div className="max-h-72 overflow-y-auto space-y-1.5 pr-1">
                {jobFiles.map((f) => (
                  <label
                    key={f.index}
                    className={`flex items-center justify-between gap-2 text-xs px-2.5 py-1.5 rounded-lg ${
                      f.isBlockedDangerous ? 'opacity-45 bg-red-500/10' : 'bg-obsidian/60 hover:bg-white/5 cursor-pointer'
                    }`}
                  >
                    <span className="flex items-center gap-2 min-w-0">
                      <input
                        type="checkbox"
                        disabled={f.isBlockedDangerous && policy.blockDangerousExtensions}
                        checked={selectedIndices.includes(f.index)}
                        onChange={(e) =>
                          setSelectedIndices((prev) =>
                            e.target.checked ? [...prev, f.index] : prev.filter((i) => i !== f.index)
                          )
                        }
                        className="accent-indigo-500"
                      />
                      <span className="truncate text-slate-200">{f.path}</span>
                    </span>
                    <span className="text-slate-400 shrink-0">
                      {formatBytes(f.sizeBytes)} · {f.progressPercent}%
                    </span>
                  </label>
                ))}
              </div>
            )}
            <div className="flex justify-end gap-2">
              <button onClick={() => setFilesJob(null)} className="rounded-lg px-3.5 py-1.5 text-xs text-slate-300 hover:bg-white/10">
                Cancel
              </button>
              <button
                onClick={saveSelectedFiles}
                className="rounded-lg bg-indigo-600 hover:bg-indigo-500 px-4 py-1.5 text-xs font-semibold text-white"
              >
                Apply Selection
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
};
