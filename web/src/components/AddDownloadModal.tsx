import React, { useEffect, useRef, useState } from 'react';
import {
  ChevronDown,
  ChevronRight,
  Download,
  FileArchive,
  Globe,
  Link2,
  Loader2,
  Magnet,
  ShieldAlert,
  ShieldCheck,
  Sparkles,
  Upload,
  Video,
  X
} from 'lucide-react';
import { api, formatBytes } from '../api';
import type {
  DownloadOverridesDto,
  DownloadPolicyDto,
  DownloadTransferMode,
  LibraryDto,
  TorrentInspectResponse,
  UpscalePresetDto,
  VpnStatusDto,
  YtDlpProbeResponse
} from '../types';

type TabMode = 'torrent' | 'ytdlp' | 'http' | 'upload';

interface Props {
  policy: DownloadPolicyDto;
  vpn: VpnStatusDto;
  libraries: LibraryDto[];
  presets: UpscalePresetDto[];
  onClose: () => void;
  onAdded: (msg: string) => void;
  onPolicyChanged: () => void;
}

export const AddDownloadModal: React.FC<Props> = ({
  policy,
  vpn,
  libraries,
  presets,
  onClose,
  onAdded,
  onPolicyChanged
}) => {
  const [tab, setTab] = useState<TabMode>('torrent');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // Torrent state
  const [magnetUri, setMagnetUri] = useState('');
  const [torrentFile, setTorrentFile] = useState<File | null>(null);
  const [inspected, setInspected] = useState<TorrentInspectResponse | null>(null);
  const [selectedFiles, setSelectedFiles] = useState<number[]>([]);
  const [torrentBackend, setTorrentBackend] = useState(policy.defaultTorrentBackend);
  const [sequential, setSequential] = useState(policy.sequentialByDefault);
  const torrentInputRef = useRef<HTMLInputElement | null>(null);

  // yt-dlp state
  const [ytUrl, setYtUrl] = useState('');
  const [ytQuality, setYtQuality] = useState(policy.ytDlpDefaultQuality);
  const [ytContainer, setYtContainer] = useState(policy.ytDlpPreferredContainer);
  const [ytProbe, setYtProbe] = useState<YtDlpProbeResponse | null>(null);
  const [probing, setProbing] = useState(false);
  const [installingYtDlp, setInstallingYtDlp] = useState(false);

  // Direct HTTP state
  const [httpUrl, setHttpUrl] = useState('');
  const [customFileName, setCustomFileName] = useState('');

  // LAN upload state
  const [uploadFile, setUploadFile] = useState<File | null>(null);
  const [uploadPct, setUploadPct] = useState(0);
  const uploadInputRef = useRef<HTMLInputElement | null>(null);

  // Shared destination & per-download automation overrides
  const [showAdvanced, setShowAdvanced] = useState(false);
  const [targetLibraryId, setTargetLibraryId] = useState<string>(
    policy.defaultTargetLibraryId || libraries[0]?.id || ''
  );
  const [targetSubfolder, setTargetSubfolder] = useState('');
  const [autoImport, setAutoImport] = useState<boolean>(policy.autoImportOnComplete);
  const [transferMode, setTransferMode] = useState<DownloadTransferMode>(policy.transferMode);
  const [autoScan, setAutoScan] = useState<boolean>(policy.autoScanLibrary);
  const [autoAiClassify, setAutoAiClassify] = useState<boolean>(policy.autoAiClassify);
  const [autoUpscalePreset, setAutoUpscalePreset] = useState<string>(
    policy.autoUpscaleEnabled ? policy.autoUpscalePresetId || '' : ''
  );
  const [maxSeedRatio, setMaxSeedRatio] = useState<string>(String(policy.maxSeedRatio));

  useEffect(() => {
    if (!targetLibraryId && libraries.length > 0) setTargetLibraryId(libraries[0].id);
  }, [libraries, targetLibraryId]);

  const torrentBlockedByVpn = policy.requireVpnForTorrents && !vpn.protected;

  const buildOverrides = (): DownloadOverridesDto => {
    const ratioNum = Number(maxSeedRatio);
    return {
      targetLibraryId: targetLibraryId || undefined,
      targetSubfolder: targetSubfolder.trim() || undefined,
      autoImportOverride: autoImport,
      transferModeOverride: transferMode,
      autoScanOverride: autoScan,
      autoAiClassifyOverride: autoAiClassify,
      autoUpscalePresetOverride: autoUpscalePreset || undefined,
      maxSeedRatioOverride: Number.isFinite(ratioNum) ? ratioNum : undefined,
      sequentialDownload: sequential,
      selectedFileIndices: inspected ? selectedFiles : undefined
    };
  };

  const handleTorrentFilePick = async (file: File) => {
    setError(null);
    setTorrentFile(file);
    setMagnetUri('');
    try {
      const info = await api.inspectTorrentFile(file);
      setInspected(info);
      setSelectedFiles(info.files.filter((f) => f.selected).map((f) => f.index));
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : 'Failed to parse .torrent file');
      setInspected(null);
    }
  };

  const handleProbeYtDlp = async () => {
    if (!ytUrl.trim()) return;
    setProbing(true);
    setError(null);
    setYtProbe(null);
    try {
      const res = await api.probeYtDlp(ytUrl.trim());
      setYtProbe(res);
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : 'Probe failed');
    } finally {
      setProbing(false);
    }
  };

  const handleInstallYtDlp = async () => {
    setInstallingYtDlp(true);
    setError(null);
    try {
      await api.installYtDlp();
      onPolicyChanged();
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : 'Failed to install yt-dlp');
    } finally {
      setInstallingYtDlp(false);
    }
  };

  const handleSubmit = async () => {
    setSubmitting(true);
    setError(null);
    try {
      const overrides = buildOverrides();
      if (tab === 'torrent') {
        if (torrentBlockedByVpn) {
          setError(`Blocked by VPN Kill-Switch: ${vpn.reason}`);
          return;
        }
        if (torrentFile) {
          const job = await api.addTorrentFileDownload(torrentFile, torrentBackend, overrides);
          onAdded(`Queued torrent "${job.name}"`);
        } else if (magnetUri.trim()) {
          const job = await api.addMagnetDownload(magnetUri.trim(), torrentBackend, overrides);
          onAdded(`Queued magnet "${job.name}"`);
        } else {
          setError('Paste a magnet link or select a .torrent file.');
          return;
        }
      } else if (tab === 'ytdlp') {
        if (!ytUrl.trim()) {
          setError('Enter a video URL.');
          return;
        }
        await api.addYtDlpDownload(ytUrl.trim(), ytQuality, ytContainer, overrides);
        onAdded('Queued web video download via yt-dlp');
      } else if (tab === 'http') {
        if (!httpUrl.trim()) {
          setError('Enter a direct HTTP(S) URL.');
          return;
        }
        const job = await api.addHttpDownload(httpUrl.trim(), customFileName.trim() || undefined, overrides);
        onAdded(`Queued direct download "${job.name}"`);
      } else if (tab === 'upload') {
        if (!uploadFile) {
          setError('Choose a video, subtitle, or .zip file to upload.');
          return;
        }
        setUploadPct(1);
        const job = await api.uploadLanFile(uploadFile, overrides, setUploadPct);
        onAdded(`Uploaded "${job.name}"`);
      }
      onClose();
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : 'Failed to add download');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4">
      <div className="w-full max-w-2xl rounded-2xl bg-surface border border-white/10 shadow-2xl overflow-hidden flex flex-col max-h-[90vh]">
        {/* Header */}
        <div className="flex items-center justify-between px-6 py-4 border-b border-white/10">
          <div className="flex items-center gap-2.5">
            <div className="rounded-lg bg-indigo-500/20 p-2 text-indigo-300">
              <Download className="h-4 w-4" />
            </div>
            <div>
              <h2 className="font-bold text-white leading-tight">Add Download</h2>
              <p className="text-xs text-slate-400">Torrent, Web Video, Direct URL, or LAN Upload</p>
            </div>
          </div>
          <button onClick={onClose} className="rounded-lg p-1.5 text-slate-400 hover:bg-white/10 hover:text-white">
            <X className="h-5 w-5" />
          </button>
        </div>

        {/* Method Tabs */}
        <div className="grid grid-cols-4 gap-1 px-6 pt-4">
          {([
            ['torrent', 'Torrent', Magnet],
            ['ytdlp', 'Web Video', Video],
            ['http', 'Direct URL', Globe],
            ['upload', 'LAN Upload', Upload]
          ] as const).map(([id, label, Icon]) => (
            <button
              key={id}
              onClick={() => {
                setTab(id);
                setError(null);
              }}
              className={`flex items-center justify-center gap-1.5 rounded-xl py-2.5 text-xs font-semibold border transition-colors ${
                tab === id
                  ? 'bg-indigo-600/20 border-indigo-400 text-indigo-200'
                  : 'bg-obsidian/60 border-white/10 text-slate-400 hover:text-white hover:border-white/20'
              }`}
            >
              <Icon className="h-3.5 w-3.5" /> {label}
            </button>
          ))}
        </div>

        {/* Body */}
        <div className="p-6 space-y-4 overflow-y-auto flex-1">
          {tab === 'torrent' && (
            <div className="space-y-3.5">
              {/* Live VPN Guard Status Strip */}
              <div
                className={`rounded-xl border px-3.5 py-2.5 text-xs flex items-center justify-between gap-2 ${
                  vpn.protected
                    ? 'bg-emerald-500/10 border-emerald-500/30 text-emerald-200'
                    : policy.requireVpnForTorrents
                      ? 'bg-red-500/15 border-red-500/40 text-red-200'
                      : 'bg-amber-500/15 border-amber-500/30 text-amber-200'
                }`}
              >
                <div className="flex items-center gap-2 min-w-0">
                  {vpn.protected ? (
                    <ShieldCheck className="h-4 w-4 shrink-0 text-emerald-400" />
                  ) : (
                    <ShieldAlert className="h-4 w-4 shrink-0 text-red-400" />
                  )}
                  <span className="truncate font-medium">
                    {vpn.protected
                      ? `VPN Protected (${vpn.activeInterfaceName || vpn.detectedVpnFamily || 'Tunnel'})`
                      : vpn.reason}
                  </span>
                </div>
                {vpn.externalIp && <span className="font-mono text-[11px] opacity-80 shrink-0">{vpn.externalIp}</span>}
              </div>

              <div>
                <label className="block text-xs text-slate-400 mb-1">Magnet Link</label>
                <textarea
                  rows={2}
                  value={magnetUri}
                  onChange={(e) => {
                    setMagnetUri(e.target.value);
                    if (e.target.value.trim()) {
                      setTorrentFile(null);
                      setInspected(null);
                    }
                  }}
                  placeholder="magnet:?xt=urn:btih:..."
                  className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-xs text-white font-mono placeholder:text-slate-600"
                />
              </div>

              <div className="flex items-center gap-3">
                <div className="h-px flex-1 bg-white/10" />
                <span className="text-[11px] text-slate-500 uppercase">or .torrent file</span>
                <div className="h-px flex-1 bg-white/10" />
              </div>

              <input
                ref={torrentInputRef}
                type="file"
                accept=".torrent"
                className="hidden"
                onChange={(e) => {
                  const f = e.target.files?.[0];
                  if (f) handleTorrentFilePick(f);
                }}
              />
              <button
                type="button"
                onClick={() => torrentInputRef.current?.click()}
                className="w-full rounded-xl border border-dashed border-white/20 hover:border-indigo-400 bg-obsidian/50 py-3.5 px-4 text-xs text-slate-300 flex items-center justify-center gap-2"
              >
                <FileArchive className="h-4 w-4 text-indigo-400" />
                {torrentFile ? `${torrentFile.name} (${formatBytes(torrentFile.size)})` : 'Choose .torrent file to inspect & queue'}
              </button>

              {inspected && (
                <div className="rounded-xl bg-obsidian/80 border border-white/10 p-3 space-y-2">
                  <div className="flex items-center justify-between text-xs">
                    <span className="font-semibold text-white truncate">{inspected.name}</span>
                    <span className="text-slate-400 shrink-0">{formatBytes(inspected.totalBytes)}</span>
                  </div>
                  <div className="flex items-center gap-2 text-[11px]">
                    <button
                      type="button"
                      onClick={() => setSelectedFiles(inspected.files.filter((f) => f.isMediaOrSubtitle && !f.isBlockedDangerous).map((f) => f.index))}
                      className="rounded bg-indigo-500/20 text-indigo-300 px-2 py-0.5 hover:bg-indigo-500/30"
                    >
                      Videos & Subs Only
                    </button>
                    <button
                      type="button"
                      onClick={() => setSelectedFiles(inspected.files.filter((f) => !f.isBlockedDangerous).map((f) => f.index))}
                      className="rounded bg-white/10 text-slate-300 px-2 py-0.5 hover:bg-white/15"
                    >
                      Select All Safe
                    </button>
                  </div>
                  <div className="max-h-36 overflow-y-auto space-y-1 pr-1">
                    {inspected.files.map((f) => (
                      <label
                        key={f.index}
                        className={`flex items-center justify-between gap-2 text-xs px-2 py-1 rounded ${
                          f.isBlockedDangerous ? 'opacity-45 bg-red-500/10' : 'hover:bg-white/5 cursor-pointer'
                        }`}
                      >
                        <span className="flex items-center gap-2 min-w-0">
                          <input
                            type="checkbox"
                            disabled={f.isBlockedDangerous && policy.blockDangerousExtensions}
                            checked={selectedFiles.includes(f.index)}
                            onChange={(e) => {
                              setSelectedFiles((prev) =>
                                e.target.checked ? [...prev, f.index] : prev.filter((i) => i !== f.index)
                              );
                            }}
                            className="accent-indigo-500"
                          />
                          <span className="truncate text-slate-200">{f.path}</span>
                          {f.isBlockedDangerous && (
                            <span className="text-[10px] rounded bg-red-500/25 text-red-300 px-1.5 py-0.5 shrink-0">Blocked</span>
                          )}
                        </span>
                        <span className="text-[11px] text-slate-500 shrink-0">{formatBytes(f.sizeBytes)}</span>
                      </label>
                    ))}
                  </div>
                </div>
              )}

              <div className="grid grid-cols-2 gap-3 text-xs">
                <div>
                  <label className="block text-slate-400 mb-1">Torrent Engine</label>
                  <select
                    value={torrentBackend}
                    onChange={(e) => setTorrentBackend(e.target.value)}
                    className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
                  >
                    <option value="BuiltIn">Built-in Engine (MonoTorrent)</option>
                    <option value="QBittorrent">qBittorrent WebUI Bridge</option>
                  </select>
                </div>
                <label className="flex items-center gap-2 self-end pb-2 cursor-pointer text-slate-300">
                  <input
                    type="checkbox"
                    checked={sequential}
                    onChange={(e) => setSequential(e.target.checked)}
                    className="accent-indigo-500"
                  />
                  Sequential download order
                </label>
              </div>
            </div>
          )}

          {tab === 'ytdlp' && (
            <div className="space-y-3.5">
              {!policy.ytDlpAvailable && (
                <div className="rounded-xl bg-amber-500/15 border border-amber-500/30 p-3 flex items-center justify-between gap-3 text-xs text-amber-200">
                  <span>Portable <code className="font-mono">yt-dlp.exe</code> is not installed yet.</span>
                  <button
                    type="button"
                    disabled={installingYtDlp}
                    onClick={handleInstallYtDlp}
                    className="rounded-lg bg-amber-500 hover:bg-amber-400 text-black font-semibold px-3 py-1.5 shrink-0 inline-flex items-center gap-1.5"
                  >
                    {installingYtDlp && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
                    {installingYtDlp ? 'Installing...' : 'Install yt-dlp (Free)'}
                  </button>
                </div>
              )}

              <div>
                <label className="block text-xs text-slate-400 mb-1">Video Page URL (YouTube, Vimeo, Twitch VOD, etc.)</label>
                <div className="flex gap-2">
                  <input
                    value={ytUrl}
                    onChange={(e) => setYtUrl(e.target.value)}
                    placeholder="https://www.youtube.com/watch?v=..."
                    className="flex-1 rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-xs text-white"
                  />
                  <button
                    type="button"
                    disabled={!ytUrl.trim() || !policy.ytDlpAvailable || probing}
                    onClick={handleProbeYtDlp}
                    className="rounded-xl bg-white/10 hover:bg-white/20 disabled:opacity-40 px-3.5 py-2 text-xs font-semibold text-white inline-flex items-center gap-1.5"
                  >
                    {probing ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Link2 className="h-3.5 w-3.5" />}
                    Inspect
                  </button>
                </div>
              </div>

              {ytProbe && (
                <div className="flex items-center gap-3 rounded-xl bg-obsidian/80 border border-white/10 p-3">
                  {ytProbe.thumbnailUrl && (
                    <img src={ytProbe.thumbnailUrl} alt="" className="w-24 aspect-video object-cover rounded-lg shrink-0" />
                  )}
                  <div className="min-w-0 text-xs">
                    <div className="font-semibold text-white truncate">{ytProbe.title}</div>
                    {ytProbe.uploader && <div className="text-slate-400 mt-0.5">{ytProbe.uploader}</div>}
                    <div className="text-slate-500 mt-0.5">
                      Formats: {ytProbe.availableHeights.join(', ')}
                    </div>
                  </div>
                </div>
              )}

              <div className="grid grid-cols-2 gap-3 text-xs">
                <div>
                  <label className="block text-slate-400 mb-1">Max Quality</label>
                  <select
                    value={ytQuality}
                    onChange={(e) => setYtQuality(e.target.value)}
                    className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
                  >
                    <option value="best">Best Available</option>
                    <option value="2160p">4K (2160p)</option>
                    <option value="1080p">1080p HD</option>
                    <option value="720p">720p</option>
                  </select>
                </div>
                <div>
                  <label className="block text-slate-400 mb-1">Container</label>
                  <select
                    value={ytContainer}
                    onChange={(e) => setYtContainer(e.target.value)}
                    className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
                  >
                    <option value="mp4">MP4 (Best compatibility)</option>
                    <option value="mkv">MKV</option>
                  </select>
                </div>
              </div>
            </div>
          )}

          {tab === 'http' && (
            <div className="space-y-3.5">
              <div>
                <label className="block text-xs text-slate-400 mb-1">Direct File URL (HTTP/HTTPS · SSRF-protected)</label>
                <input
                  value={httpUrl}
                  onChange={(e) => setHttpUrl(e.target.value)}
                  placeholder="https://example.com/movie.mp4"
                  className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-xs text-white"
                />
              </div>
              <div>
                <label className="block text-xs text-slate-400 mb-1">Custom Filename (optional)</label>
                <input
                  value={customFileName}
                  onChange={(e) => setCustomFileName(e.target.value)}
                  placeholder="e.g. Big Buck Bunny (2008).mp4"
                  className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-xs text-white"
                />
              </div>
            </div>
          )}

          {tab === 'upload' && (
            <div className="space-y-3.5">
              <input
                ref={uploadInputRef}
                type="file"
                accept=".mp4,.mkv,.avi,.mov,.m4v,.webm,.ts,.srt,.ass,.vtt,.zip"
                className="hidden"
                onChange={(e) => setUploadFile(e.target.files?.[0] || null)}
              />
              <button
                type="button"
                onClick={() => uploadInputRef.current?.click()}
                className="w-full rounded-xl border border-dashed border-white/20 hover:border-indigo-400 bg-obsidian/50 py-8 px-4 text-xs text-slate-300 flex flex-col items-center justify-center gap-2"
              >
                <Upload className="h-6 w-6 text-indigo-400" />
                {uploadFile ? (
                  <span className="font-semibold text-white">
                    {uploadFile.name} ({formatBytes(uploadFile.size)})
                  </span>
                ) : (
                  <span>Click to select a video, subtitle, or .zip file from this device</span>
                )}
              </button>
              {uploadPct > 0 && submitting && (
                <div className="space-y-1">
                  <div className="flex justify-between text-xs text-slate-400">
                    <span>Uploading to Lumina...</span>
                    <span>{uploadPct}%</span>
                  </div>
                  <div className="h-2 rounded-full bg-white/10 overflow-hidden">
                    <div className="h-full bg-indigo-500 transition-all" style={{ width: `${uploadPct}%` }} />
                  </div>
                </div>
              )}
            </div>
          )}

          {/* Target Library + Collapsible Automation Overrides */}
          <div className="rounded-xl bg-obsidian/60 border border-white/10 p-3.5 space-y-3">
            <div className="grid grid-cols-1 sm:grid-cols-2 gap-3 text-xs">
              <div>
                <label className="block text-slate-400 mb-1">Target Library</label>
                <select
                  value={targetLibraryId}
                  onChange={(e) => setTargetLibraryId(e.target.value)}
                  className="w-full rounded-lg bg-surface border border-white/15 px-2.5 py-2 text-white"
                >
                  <option value="">Stage only (choose later)</option>
                  {libraries.map((l) => (
                    <option key={l.id} value={l.id}>
                      {l.name} ({l.type})
                    </option>
                  ))}
                </select>
              </div>
              <div>
                <label className="block text-slate-400 mb-1">Subfolder (optional)</label>
                <input
                  value={targetSubfolder}
                  onChange={(e) => setTargetSubfolder(e.target.value)}
                  placeholder="e.g. Show Name/Season 01"
                  className="w-full rounded-lg bg-surface border border-white/15 px-2.5 py-2 text-white"
                />
              </div>
            </div>

            <button
              type="button"
              onClick={() => setShowAdvanced((s) => !s)}
              className="flex items-center gap-1.5 text-xs font-semibold text-indigo-300 hover:text-indigo-200"
            >
              {showAdvanced ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
              Per-Download Automation Overrides
            </button>

            {showAdvanced && (
              <div className="grid grid-cols-1 sm:grid-cols-2 gap-3 pt-1 text-xs border-t border-white/10">
                <label className="flex items-center gap-2 text-slate-300 cursor-pointer pt-2">
                  <input type="checkbox" checked={autoImport} onChange={(e) => setAutoImport(e.target.checked)} className="accent-indigo-500" />
                  Auto-import into library on completion
                </label>
                <label className="flex items-center gap-2 text-slate-300 cursor-pointer pt-2">
                  <input type="checkbox" checked={autoScan} onChange={(e) => setAutoScan(e.target.checked)} className="accent-indigo-500" />
                  Auto-scan library after import
                </label>
                <label className="flex items-center gap-2 text-slate-300 cursor-pointer">
                  <input type="checkbox" checked={autoAiClassify} onChange={(e) => setAutoAiClassify(e.target.checked)} className="accent-indigo-500" />
                  Run AI Smart Classify (TV Shows)
                </label>
                <div>
                  <label className="block text-slate-400 mb-1">Transfer Mode</label>
                  <select
                    value={transferMode}
                    onChange={(e) => setTransferMode(e.target.value as DownloadTransferMode)}
                    className="w-full rounded-lg bg-surface border border-white/15 px-2.5 py-1.5 text-white"
                  >
                    <option value="Hardlink">Hardlink (0 extra space, seeding-safe)</option>
                    <option value="Move">Move (cleans staging)</option>
                    <option value="Copy">Copy (cross-drive safe)</option>
                  </select>
                </div>
                <div>
                  <label className="block text-slate-400 mb-1 flex items-center gap-1">
                    <Sparkles className="h-3 w-3 text-fuchsia-400" /> Auto-Upscale After Import
                  </label>
                  <select
                    value={autoUpscalePreset}
                    onChange={(e) => setAutoUpscalePreset(e.target.value)}
                    className="w-full rounded-lg bg-surface border border-white/15 px-2.5 py-1.5 text-white"
                  >
                    <option value="">Off</option>
                    {presets.filter((p) => p.isAvailable).map((p) => (
                      <option key={p.id} value={p.id}>
                        {p.name}
                      </option>
                    ))}
                  </select>
                </div>
                {tab === 'torrent' && (
                  <div>
                    <label className="block text-slate-400 mb-1">Max Seed Ratio (0 = stop immediately, -1 = ∞)</label>
                    <input
                      type="number"
                      step="0.1"
                      value={maxSeedRatio}
                      onChange={(e) => setMaxSeedRatio(e.target.value)}
                      className="w-full rounded-lg bg-surface border border-white/15 px-2.5 py-1.5 text-white"
                    />
                  </div>
                )}
              </div>
            )}
          </div>

          {error && (
            <div className="rounded-xl bg-red-500/15 border border-red-500/30 px-3.5 py-2.5 text-xs text-red-200">
              {error}
            </div>
          )}
        </div>

        {/* Footer */}
        <div className="flex items-center justify-end gap-2 px-6 py-4 bg-black/25 border-t border-white/10">
          <button onClick={onClose} className="rounded-lg px-4 py-2 text-xs text-slate-300 hover:bg-white/10">
            Cancel
          </button>
          <button
            disabled={submitting || (tab === 'torrent' && torrentBlockedByVpn)}
            onClick={handleSubmit}
            className="inline-flex items-center gap-1.5 rounded-xl bg-indigo-600 hover:bg-indigo-500 disabled:opacity-45 px-5 py-2 text-xs font-semibold text-white"
          >
            {submitting && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
            {tab === 'upload' ? 'Upload & Import' : 'Start Download'}
          </button>
        </div>
      </div>
    </div>
  );
};
