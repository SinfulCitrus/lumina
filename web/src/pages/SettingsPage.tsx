import React, { useEffect, useState } from 'react';
import { useLocation } from 'react-router-dom';
import { QRCodeSVG } from 'qrcode.react';
import {
  BarChart3,
  CheckCircle2,
  Cpu,
  FolderOpen,
  FolderPlus,
  RefreshCw,
  Save,
  Sparkles,
  Subtitles,
  Trash2,
  Tv,
  UserPlus,
  XCircle
} from 'lucide-react';
import { api, formatBytes, isOfflineError } from '../api';
import { getPlaybackPrefs, savePlaybackPrefs, type PlaybackPreferences, type SubtitleSizePref } from '../playbackPrefs';
import { DownloadSettingsSection } from '../components/DownloadSettingsSection';
import { ComputeNodesSection } from '../components/ComputeNodesSection';
import { StorageNodesSection } from '../components/StorageNodesSection';
import { FolderPickerModal } from '../components/FolderPickerModal';
import { ServerOfflineState } from '../components/ServerOfflineState';
import { UserAvatar } from '../components/UserAvatar';
import { useAuth } from '../context/AuthContext';
import { useEvents } from '../context/EventsContext';
import { useLightweightMode } from '../lightweightMode';
import type {
  LibraryDto,
  LibraryType,
  SettingsDto,
  StorageNodeDto,
  SystemInfoDto,
  UpscalePresetDto,
  UserDto,
  WatchStatsDto
} from '../types';

export const SettingsPage: React.FC = () => {
  const { user } = useAuth();
  const { reconnectCount, offline: eventsOffline } = useEvents();
  const location = useLocation();
  const [sysInfo, setSysInfo] = useState<SystemInfoDto | null>(null);
  const [settings, setSettings] = useState<SettingsDto | null>(null);
  const [libraries, setLibraries] = useState<LibraryDto[]>([]);
  const [presets, setPresets] = useState<UpscalePresetDto[]>([]);
  const [users, setUsers] = useState<UserDto[]>([]);
  const [stats, setStats] = useState<WatchStatsDto | null>(null);
  const [offlineError, setOfflineError] = useState(false);

  // New library form
  const [libName, setLibName] = useState('');
  const [libPath, setLibPath] = useState('');
  const [libStorageNodeId, setLibStorageNodeId] = useState('');
  const [storageNodes, setStorageNodes] = useState<StorageNodeDto[]>([]);
  const [libType, setLibType] = useState<LibraryType>('Movies');
  const [libAutoUpscale, setLibAutoUpscale] = useState(false);
  const [libPreset, setLibPreset] = useState('nvenc-fast-1080p');

  // Folder browser modal
  const [pickerTarget, setPickerTarget] = useState<'library' | 'output' | null>(null);

  // New user form
  const [newUsername, setNewUsername] = useState('');
  const [newDisplay, setNewDisplay] = useState('');
  const [newPassword, setNewPassword] = useState('');

  const [msg, setMsg] = useState<string | null>(null);
  const [activeSection, setActiveSection] = useState<string>('lan');
  const [playbackPrefs, setPlaybackPrefs] = useState<PlaybackPreferences>(() => getPlaybackPrefs());
  const [lightweightUi, setLightweightUi] = useLightweightMode();

  const updatePlayback = (patch: Partial<PlaybackPreferences>) => {
    setPlaybackPrefs(savePlaybackPrefs(patch));
  };

  const navSections = [
    { id: 'lan', label: 'LAN & Devices', show: true },
    { id: 'playback', label: 'Playback & Subtitles', show: true },
    { id: 'insights', label: 'Watch & GPU Insights', show: Boolean(stats) },
    { id: 'libraries', label: 'Media Libraries', show: Boolean(user?.isAdmin) },
    { id: 'server', label: 'Server & GPU', show: Boolean(user?.isAdmin && settings) },
    { id: 'storage', label: 'Storage Nodes', show: Boolean(user?.isAdmin) },
    { id: 'compute', label: 'GPU Compute Nodes', show: Boolean(user?.isAdmin) },
    { id: 'slm', label: 'AI Smart Classifier', show: Boolean(user?.isAdmin && settings) },
    { id: 'downloads', label: 'Downloads & VPN', show: Boolean(user?.isAdmin) },
    { id: 'profiles', label: 'Household Profiles', show: Boolean(user?.isAdmin) }
  ].filter((s) => s.show);

  useEffect(() => {
    const ids = ['lan', 'playback', 'insights', 'libraries', 'server', 'storage', 'compute', 'slm', 'downloads', 'profiles'];
    const els = ids.map((id) => document.getElementById(`settings-${id}`)).filter(Boolean) as HTMLElement[];
    if (els.length === 0) return;

    const observer = new IntersectionObserver(
      (entries) => {
        const visible = entries
          .filter((e) => e.isIntersecting)
          .sort((a, b) => a.boundingClientRect.top - b.boundingClientRect.top);
        if (visible.length > 0) {
          setActiveSection(visible[0].target.id.replace('settings-', ''));
        }
      },
      { rootMargin: '-15% 0px -65% 0px', threshold: 0 }
    );

    els.forEach((el) => observer.observe(el));
    return () => observer.disconnect();
  }, [sysInfo, stats, settings, user?.isAdmin]);

  const jumpTo = (id: string) => {
    setActiveSection(id);
    document.getElementById(`settings-${id}`)?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  };

  const loadAll = () => {
    const onErr = (err: unknown) => {
      if (isOfflineError(err)) setOfflineError(true);
    };
    Promise.all([
      api.getSystemInfo().then(setSysInfo),
      api.getLibraries().then(setLibraries),
      api.getPresets().then(setPresets),
      api.getWatchStats().then(setStats)
    ])
      .then(() => setOfflineError(false))
      .catch(onErr);
    if (user?.isAdmin) {
      api.getSettings().then(setSettings).catch(onErr);
      api.listUsers().then(setUsers).catch(onErr);
    }
  };

  useEffect(loadAll, [user?.isAdmin, reconnectCount]);

  useEffect(() => {
    if (!location.hash) return;
    const targetId = location.hash.replace(/^#/, '');
    const t = window.setTimeout(() => {
      const el = document.getElementById(targetId);
      if (el) {
        setActiveSection(targetId.replace('settings-', ''));
        el.scrollIntoView({ behavior: 'smooth', block: 'start' });
      }
    }, 150);
    return () => window.clearTimeout(t);
  }, [location.hash, settings, user?.isAdmin]);

  const handleAddLibrary = async (e: React.FormEvent) => {
    e.preventDefault();
    try {
      await api.createLibrary({
        name: libName,
        path: libPath,
        type: libType,
        autoUpscaleEnabled: libAutoUpscale,
        defaultUpscalePreset: libAutoUpscale ? libPreset : undefined,
        storageNodeId: libStorageNodeId || undefined
      });
      setLibName('');
      setLibPath('');
      setMsg('Library added and scan started!');
      loadAll();
    } catch (err: unknown) {
      setMsg(err instanceof Error ? err.message : 'Failed to add library');
    }
  };

  const handleSaveSettings = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!settings) return;
    const updated = await api.updateSettings(settings);
    setSettings(updated);
    setMsg('Settings saved!');
    api.getSystemInfo(true).then(setSysInfo);
  };

  const handleAddUser = async (e: React.FormEvent) => {
    e.preventDefault();
    await api.createUser({
      username: newUsername,
      displayName: newDisplay || newUsername,
      password: newPassword,
      isAdmin: false
    });
    setNewUsername('');
    setNewDisplay('');
    setNewPassword('');
    setMsg('User profile created!');
    loadAll();
  };

  const primaryLanUrl = sysInfo?.lanUrls[0] || window.location.origin;

  if (!sysInfo && (offlineError || eventsOffline)) {
    return <ServerOfflineState onRetry={loadAll} />;
  }

  return (
    <div className="p-6 md:p-8 max-w-6xl">
      <h1 className="text-2xl font-bold text-white mb-6">Settings & Local Network</h1>

      <div className="flex flex-col lg:flex-row gap-8 items-start">
        {/* Sticky Settings Section Index */}
        <aside className="w-full lg:w-52 shrink-0 lg:sticky lg:top-6">
          <nav className="flex lg:flex-col gap-1 overflow-x-auto lg:overflow-visible pb-2 lg:pb-0">
            {navSections.map((sec) => {
              const active = activeSection === sec.id;
              return (
                <button
                  key={sec.id}
                  type="button"
                  onClick={() => jumpTo(sec.id)}
                  className={`whitespace-nowrap text-left rounded-xl px-3.5 py-2 text-xs font-semibold transition-colors border ${
                    active
                      ? 'bg-indigo-600/20 text-indigo-200 border-indigo-500/40'
                      : 'border-transparent text-slate-400 hover:bg-white/5 hover:text-slate-100'
                  }`}
                >
                  {sec.label}
                </button>
              );
            })}
          </nav>
        </aside>

        <div className="flex-1 min-w-0 space-y-8 w-full">
          {msg && (
            <div className="rounded-xl bg-indigo-500/20 border border-indigo-400/40 px-4 py-3 text-sm text-indigo-200">
              {msg}
            </div>
          )}

          {/* LAN & Android TV Connection Card */}
          {sysInfo && (
            <section id="settings-lan" className="scroll-mt-6 rounded-2xl bg-surface border border-white/10 p-6 flex flex-col md:flex-row gap-6 items-start md:items-center justify-between">
          <div className="space-y-2">
            <h2 className="text-lg font-semibold text-white flex items-center gap-2">
              <Tv className="h-5 w-5 text-indigo-400" /> Connect Devices on Your Local Network
            </h2>
            <p className="text-xs text-slate-400 max-w-lg">
              Open any URL below on your phone, tablet, or laptop browser on the same Wi-Fi, or launch the{' '}
              <span className="text-white font-medium">Lumina Android TV</span> app (auto-discovers this PC via UDP port{' '}
              {sysInfo.discoveryUdpPort}).
            </p>
            <div className="flex flex-wrap gap-2 pt-1">
              {sysInfo.lanUrls.map((url) => (
                <code
                  key={url}
                  className="rounded-lg bg-obsidian border border-white/10 px-3 py-1.5 text-xs text-emerald-300 font-mono"
                >
                  {url}
                </code>
              ))}
            </div>
            <div className="pt-2 flex flex-wrap gap-4 text-xs">
              <span className="flex items-center gap-1">
                {sysInfo.tools.ffmpegAvailable ? (
                  <CheckCircle2 className="h-4 w-4 text-emerald-400" />
                ) : (
                  <XCircle className="h-4 w-4 text-red-400" />
                )}
                FFmpeg {sysInfo.tools.nvencAvailable ? '(NVENC GPU)' : '(CPU)'}
              </span>
              <span className="flex items-center gap-1">
                {sysInfo.tools.realEsrganAvailable ? (
                  <CheckCircle2 className="h-4 w-4 text-emerald-400" />
                ) : (
                  <XCircle className="h-4 w-4 text-red-400" />
                )}
                Real-ESRGAN Vulkan ({sysInfo.tools.availableModels.length} models)
              </span>
              <span className="flex items-center gap-1">
                {sysInfo.tools.slmAvailable ? (
                  <CheckCircle2 className="h-4 w-4 text-emerald-400" />
                ) : (
                  <XCircle className="h-4 w-4 text-slate-500" />
                )}
                SLM Classifier: {sysInfo.tools.slmStatusLabel}
              </span>
            </div>
          </div>

          <div className="rounded-xl bg-white p-3 shrink-0">
            <QRCodeSVG value={primaryLanUrl} size={112} />
          </div>
        </section>
      )}

      {/* Playback & Subtitles Preferences */}
      <section id="settings-playback" className="scroll-mt-6 rounded-2xl bg-surface border border-white/10 p-6 space-y-4">
        <div className="flex items-center justify-between">
          <h2 className="text-lg font-semibold text-white flex items-center gap-2">
            <Subtitles className="h-5 w-5 text-indigo-400" /> Playback & Subtitles
          </h2>
          <span className="text-[11px] text-slate-400">Saved automatically</span>
        </div>

        <label className="flex items-center justify-between gap-4 rounded-xl bg-obsidian/60 border border-white/5 px-4 py-3 cursor-pointer">
          <div>
            <div className="text-sm font-medium text-white">Auto-enable subtitles by default</div>
            <div className="text-xs text-slate-400">
              Automatically turns on matching subtitles whenever a video starts playing.
            </div>
          </div>
          <input
            type="checkbox"
            checked={playbackPrefs.autoSubtitles}
            onChange={(e) => updatePlayback({ autoSubtitles: e.target.checked })}
            className="h-4 w-4 accent-indigo-500 cursor-pointer"
          />
        </label>

        <label className="flex items-center justify-between gap-4 rounded-xl bg-obsidian/60 border border-white/5 px-4 py-3 cursor-pointer">
          <div>
            <div className="text-sm font-medium text-white">Lightweight UI Mode (this device)</div>
            <div className="text-xs text-slate-400">
              Disables glass blur, hover animations, seek storyboards, and WebGL sharpen to save CPU/GPU & battery.
            </div>
          </div>
          <input
            type="checkbox"
            checked={lightweightUi}
            onChange={(e) => setLightweightUi(e.target.checked)}
            className="h-4 w-4 accent-indigo-500 cursor-pointer"
          />
        </label>

        <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
          <div>
            <label className="block text-xs text-slate-400 mb-1">Preferred Subtitle Language</label>
            <select
              value={playbackPrefs.preferredSubtitleLang}
              disabled={!playbackPrefs.autoSubtitles}
              onChange={(e) => updatePlayback({ preferredSubtitleLang: e.target.value })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-sm text-white disabled:opacity-50"
            >
              <option value="en">English (falls back to first track)</option>
              <option value="ja">Japanese</option>
              <option value="pl">Polish</option>
              <option value="es">Spanish</option>
              <option value="fr">French</option>
              <option value="de">German</option>
              <option value="pt">Portuguese</option>
              <option value="it">Italian</option>
              <option value="any">Any (first available track)</option>
            </select>
          </div>

          <div>
            <label className="block text-xs text-slate-400 mb-1">Default Subtitle Size</label>
            <div className="grid grid-cols-4 gap-1.5">
              {(['auto', 'sm', 'md', 'lg'] as SubtitleSizePref[]).map((sz) => (
                <button
                  key={sz}
                  type="button"
                  onClick={() => updatePlayback({ subtitleSize: sz })}
                  className={`rounded-xl py-2 text-xs font-semibold uppercase transition-colors ${
                    playbackPrefs.subtitleSize === sz
                      ? 'bg-indigo-600 text-white'
                      : 'bg-obsidian border border-white/10 text-slate-300 hover:bg-white/5'
                  }`}
                >
                  {sz}
                </button>
              ))}
            </div>
          </div>
        </div>
      </section>

      {/* Watch & RTX GPU Insights */}
      {stats && (
        <section id="settings-insights" className="scroll-mt-6 rounded-2xl bg-surface border border-white/10 p-6 space-y-4">
          <h2 className="text-lg font-semibold text-white flex items-center gap-2">
            <BarChart3 className="h-5 w-5 text-indigo-400" /> Watch & GPU Insights
          </h2>
          <div className="grid grid-cols-2 sm:grid-cols-4 gap-3">
            <div className="rounded-xl bg-obsidian/70 border border-white/5 p-3.5">
              <div className="text-[11px] text-slate-400">Hours Watched</div>
              <div className="text-xl font-bold text-white mt-0.5">{stats.totalHoursWatched}h</div>
              <div className="text-[11px] text-slate-500">{stats.completedItemsCount} completed</div>
            </div>
            <div className="rounded-xl bg-obsidian/70 border border-white/5 p-3.5">
              <div className="text-[11px] text-slate-400">Library Size</div>
              <div className="text-xl font-bold text-white mt-0.5">{stats.totalMediaItems}</div>
              <div className="text-[11px] text-slate-500">{stats.totalSeriesCount} TV shows</div>
            </div>
            <div className="rounded-xl bg-obsidian/70 border border-white/5 p-3.5">
              <div className="text-[11px] text-slate-400">GPU Upscales</div>
              <div className="text-xl font-bold text-indigo-300 mt-0.5">{stats.completedUpscaleJobs}</div>
              <div className="text-[11px] text-slate-500">
                {stats.averageUpscaleFps > 0 ? `Avg ${stats.averageUpscaleFps} fps` : 'Ready'}
              </div>
            </div>
            <div className="rounded-xl bg-obsidian/70 border border-white/5 p-3.5">
              <div className="text-[11px] text-slate-400">Storage</div>
              <div className="text-xl font-bold text-emerald-300 mt-0.5">{formatBytes(stats.originalStorageBytes)}</div>
              <div className="text-[11px] text-slate-500">+{formatBytes(stats.upscaledStorageBytes)} upscaled</div>
            </div>
          </div>
        </section>
      )}

      {/* Libraries */}
      {user?.isAdmin && (
        <section id="settings-libraries" className="scroll-mt-6 rounded-2xl bg-surface border border-white/10 p-6 space-y-5">
          <h2 className="text-lg font-semibold text-white flex items-center gap-2">
            <FolderPlus className="h-5 w-5 text-indigo-400" /> Media Libraries
          </h2>

          <div className="space-y-2.5">
            {libraries.map((lib) => (
              <div
                key={lib.id}
                className="flex flex-wrap items-center justify-between gap-3 rounded-xl bg-obsidian/70 border border-white/5 px-4 py-3"
              >
                <div>
                  <div className="font-semibold text-sm text-white flex flex-wrap items-center gap-2">
                    <span>{lib.name}</span>
                    <span className="text-xs font-normal text-indigo-300">
                      ({lib.type} · {lib.itemCount} items)
                    </span>
                    <span
                      className={`rounded-full px-2 py-0.5 text-[10px] font-medium ${
                        lib.storageNodeName
                          ? 'bg-sky-500/20 text-sky-300'
                          : 'bg-white/10 text-slate-300'
                      }`}
                    >
                      {lib.storageNodeName ?? 'Local Server'}
                    </span>
                  </div>
                  <div className="text-xs text-slate-400 font-mono">{lib.path}</div>
                  {lib.autoUpscaleEnabled && (
                    <div className="text-[11px] text-fuchsia-300 mt-0.5">
                      Auto-upscale enabled: {lib.defaultUpscalePreset} (≤ {lib.autoUpscaleMaxSourceHeight}p)
                    </div>
                  )}
                </div>
                <div className="flex flex-wrap items-center gap-2">
                  <button
                    onClick={async () => {
                      const nextType: LibraryType = lib.type === 'Movies' ? 'TvShows' : 'Movies';
                      await api.switchLibraryType(lib.id, nextType);
                      setMsg(`Switched "${lib.name}" to ${nextType === 'TvShows' ? 'TV Shows' : 'Movies'} & reclassified items!`);
                      loadAll();
                    }}
                    className="inline-flex items-center gap-1.5 rounded-lg bg-white/10 hover:bg-white/20 px-3 py-1.5 text-xs font-semibold text-slate-200"
                  >
                    Switch to {lib.type === 'Movies' ? 'TV Shows' : 'Movies'}
                  </button>
                  <button
                    onClick={async () => {
                      try {
                        setMsg(`Running AI Smart Classifier on "${lib.name}"...`);
                        const res = await api.aiReclassifyLibrary(lib.id);
                        setMsg(`AI Smart Classifier updated ${res.reclassifiedCount} items in "${lib.name}"!`);
                        loadAll();
                      } catch (err: unknown) {
                        setMsg(err instanceof Error ? err.message : 'AI classification failed');
                      }
                    }}
                    className="inline-flex items-center gap-1.5 rounded-lg bg-fuchsia-600/20 hover:bg-fuchsia-600/30 border border-fuchsia-500/30 px-3 py-1.5 text-xs font-semibold text-fuchsia-200"
                  >
                    <Sparkles className="h-3.5 w-3.5" /> AI Classify
                  </button>
                  <button
                    onClick={async () => {
                      await api.scanLibrary(lib.id);
                      setMsg(`Scanning "${lib.name}"...`);
                    }}
                    className="inline-flex items-center gap-1.5 rounded-lg bg-indigo-600/20 hover:bg-indigo-600/30 border border-indigo-500/30 px-3 py-1.5 text-xs font-semibold text-indigo-200"
                  >
                    <RefreshCw className="h-3.5 w-3.5" /> Scan Now
                  </button>
                  <button
                    onClick={async () => {
                      await api.deleteLibrary(lib.id);
                      loadAll();
                    }}
                    className="rounded-lg p-1.5 text-slate-400 hover:bg-red-500/20 hover:text-red-300"
                  >
                    <Trash2 className="h-4 w-4" />
                  </button>
                </div>
              </div>
            ))}
          </div>

          <form onSubmit={handleAddLibrary} className="grid sm:grid-cols-2 gap-3 pt-2 border-t border-white/10">
            <div className="sm:col-span-2 grid sm:grid-cols-3 gap-2">
              <select
                value={libStorageNodeId}
                onChange={(e) => {
                  setLibStorageNodeId(e.target.value);
                  setLibPath('');
                }}
                className="rounded-xl bg-obsidian border border-white/10 px-3.5 py-2 text-sm text-white"
              >
                <option value="">Local Server (This PC)</option>
                {storageNodes.map((sn) => (
                  <option key={sn.id} value={sn.id}>
                    Storage Node: {sn.name}
                  </option>
                ))}
              </select>
              <div className="sm:col-span-2 flex gap-2">
                <input
                  required
                  value={libPath}
                  onChange={(e) => setLibPath(e.target.value)}
                  placeholder={libStorageNodeId ? 'Shared folder path on selected Storage Node' : 'Folder path on PC (e.g., D:\\Movies)'}
                  className="flex-1 rounded-xl bg-obsidian border border-white/10 px-3.5 py-2 text-sm text-white font-mono"
                />
                <button
                  type="button"
                  onClick={() => setPickerTarget('library')}
                  className="inline-flex items-center gap-1.5 rounded-xl bg-indigo-500/20 hover:bg-indigo-500/30 border border-indigo-400/30 px-4 py-2 text-xs font-semibold text-indigo-100 shrink-0"
                >
                  <FolderOpen className="h-3.5 w-3.5" />
                  {libStorageNodeId ? 'Browse Node' : 'Browse Folder'}
                </button>
              </div>
            </div>

            <input
              required
              value={libName}
              onChange={(e) => setLibName(e.target.value)}
              placeholder="Library name (auto-filled when browsing)"
              className="rounded-xl bg-obsidian border border-white/10 px-3.5 py-2 text-sm text-white"
            />
            <select
              value={libType}
              onChange={(e) => setLibType(e.target.value as LibraryType)}
              className="rounded-xl bg-obsidian border border-white/10 px-3.5 py-2 text-sm text-white"
            >
              <option value="Movies">Movies</option>
              <option value="TvShows">TV Shows</option>
            </select>

            <label className="flex items-center gap-2 text-xs text-slate-300">
              <input
                type="checkbox"
                checked={libAutoUpscale}
                onChange={(e) => setLibAutoUpscale(e.target.checked)}
              />
              Auto-upscale newly scanned videos (≤ 720p)
            </label>

            {libAutoUpscale && (
              <select
                value={libPreset}
                onChange={(e) => setLibPreset(e.target.value)}
                className="rounded-xl bg-obsidian border border-white/10 px-3 py-1.5 text-xs text-white"
              >
                {presets.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.name}
                  </option>
                ))}
              </select>
            )}

            <button
              type="submit"
              className="sm:col-span-2 rounded-xl bg-indigo-600 hover:bg-indigo-500 py-2.5 text-sm font-semibold text-white"
            >
              Add Library & Scan
            </button>
          </form>
        </section>
      )}

      {/* Server, Upscaling & TMDB Settings */}
      {user?.isAdmin && settings && (
        <form id="settings-server" onSubmit={handleSaveSettings} className="scroll-mt-6 rounded-2xl bg-surface border border-white/10 p-6 space-y-4">
          <h2 className="text-lg font-semibold text-white flex items-center gap-2">
            <Cpu className="h-5 w-5 text-indigo-400" /> Server, GPU & Metadata Settings
          </h2>

          <div className="grid sm:grid-cols-2 gap-4">
            <div>
              <label className="block text-xs text-slate-400 mb-1">Server Name</label>
              <input
                value={settings.serverName}
                onChange={(e) => setSettings({ ...settings, serverName: e.target.value })}
                className="w-full rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-sm text-white"
              />
            </div>
            <div>
              <label className="block text-xs text-slate-400 mb-1">Hardware Acceleration</label>
              <select
                value={settings.hardwareAccelMode}
                onChange={(e) => setSettings({ ...settings, hardwareAccelMode: e.target.value })}
                className="w-full rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-sm text-white"
              >
                <option value="nvenc">NVIDIA NVENC (RTX GPU)</option>
                <option value="cpu">CPU Only (libx264)</option>
              </select>
            </div>
            <div className="sm:col-span-2">
              <label className="block text-xs text-slate-400 mb-1">Managed Upscaled Output Folder</label>
              <div className="flex gap-2">
                <input
                  value={settings.managedOutputDir}
                  onChange={(e) => setSettings({ ...settings, managedOutputDir: e.target.value })}
                  className="flex-1 rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-sm text-white font-mono"
                />
                <button
                  type="button"
                  onClick={() => setPickerTarget('output')}
                  className="inline-flex items-center gap-1.5 rounded-xl bg-white/10 hover:bg-white/20 px-3.5 py-2 text-xs font-semibold text-white shrink-0"
                >
                  <FolderOpen className="h-3.5 w-3.5" /> Browse
                </button>
              </div>
            </div>
            <div>
              <label className="block text-xs text-slate-400 mb-1">TMDB API Key (optional, for posters & synopsis)</label>
              <input
                value={settings.tmdbApiKey}
                onChange={(e) => setSettings({ ...settings, tmdbApiKey: e.target.value })}
                placeholder="Paste TMDB v3 API key..."
                className="w-full rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-sm text-white"
              />
            </div>
            <div>
              <label className="block text-xs text-slate-400 mb-1">AI Upscale Chunk Duration (seconds)</label>
              <input
                type="number"
                min={5}
                max={120}
                value={settings.aiChunkSeconds}
                onChange={(e) => setSettings({ ...settings, aiChunkSeconds: Number(e.target.value) })}
                className="w-full rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-sm text-white"
              />
            </div>

            <div id="settings-slm" className="scroll-mt-6 sm:col-span-2 pt-3 border-t border-white/10 space-y-3">
              <div className="flex items-center justify-between">
                <span className="text-sm font-semibold text-white flex items-center gap-1.5">
                  <Sparkles className="h-4 w-4 text-indigo-400" /> AI Smart Classifier (Local SLM)
                </span>
                <label className="flex items-center gap-2 text-xs text-slate-200">
                  <input
                    type="checkbox"
                    checked={settings.slmEnabled}
                    onChange={(e) => setSettings({ ...settings, slmEnabled: e.target.checked })}
                  />
                  Enable SLM during scans & AI Classify
                </label>
              </div>
              <p className="text-xs text-slate-400">
                Uses portable <code className="text-slate-200">llama.cpp</code> (run <code className="text-slate-200">setup-slm.cmd</code> once) and automatically unloads VRAM when done, or leave local paths blank and enter an Ollama/LM Studio URL below.
              </p>
              <div className="grid sm:grid-cols-2 gap-3">
                <div>
                  <label className="block text-xs text-slate-400 mb-1">External Endpoint URL (optional, e.g. Ollama)</label>
                  <input
                    value={settings.slmEndpointUrl}
                    onChange={(e) => setSettings({ ...settings, slmEndpointUrl: e.target.value })}
                    placeholder="http://localhost:11434/v1"
                    className="w-full rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-xs text-white font-mono"
                  />
                </div>
                <div>
                  <label className="block text-xs text-slate-400 mb-1">External Model Name</label>
                  <input
                    value={settings.slmModelName}
                    onChange={(e) => setSettings({ ...settings, slmModelName: e.target.value })}
                    placeholder="qwen2.5:3b"
                    className="w-full rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-xs text-white font-mono"
                  />
                </div>
                <div className="sm:col-span-2">
                  <label className="block text-xs text-slate-400 mb-1">Local GGUF Model Path</label>
                  <input
                    value={settings.slmModelPath}
                    onChange={(e) => setSettings({ ...settings, slmModelPath: e.target.value })}
                    className="w-full rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-xs text-white font-mono"
                  />
                </div>
              </div>
            </div>
          </div>

          <button
            type="submit"
            className="inline-flex items-center gap-2 rounded-xl bg-indigo-600 hover:bg-indigo-500 px-5 py-2.5 text-sm font-semibold text-white"
          >
            <Save className="h-4 w-4" /> Save Settings
          </button>
        </form>
      )}

      {/* Distributed Storage Nodes */}
      {user?.isAdmin && (
        <StorageNodesSection
          onMessage={(m) => setMsg(m)}
          onOverviewLoaded={(ov) => setStorageNodes(ov.remoteNodes)}
          onNodesChanged={() => api.getStorageNodes().then((ov) => setStorageNodes(ov.remoteNodes)).catch(() => {})}
        />
      )}

      {/* Distributed GPU Compute Nodes */}
      {user?.isAdmin && <ComputeNodesSection onMessage={(m) => setMsg(m)} />}

      {/* Downloads & VPN */}
      {user?.isAdmin && (
        <DownloadSettingsSection libraries={libraries} presets={presets} onSaved={(m) => setMsg(m)} />
      )}

      {/* User Profiles */}
      {user?.isAdmin && (
        <section id="settings-profiles" className="scroll-mt-6 rounded-2xl bg-surface border border-white/10 p-6 space-y-4">
          <h2 className="text-lg font-semibold text-white flex items-center gap-2">
            <UserPlus className="h-5 w-5 text-indigo-400" /> Household Profiles
          </h2>
          <div className="flex flex-wrap gap-3">
            {users.map((u) => (
              <div
                key={u.id}
                className="flex items-center gap-2.5 rounded-xl bg-obsidian border border-white/10 px-3.5 py-2"
              >
                <UserAvatar displayName={u.displayName} avatarColor={u.avatarColor} sizeClass="h-7 w-7" textClass="text-sm" />
                <span className="text-sm font-medium">{u.displayName}</span>
                {u.isAdmin && <span className="text-[10px] text-indigo-300 font-semibold">Admin</span>}
              </div>
            ))}
          </div>
          <form onSubmit={handleAddUser} className="grid sm:grid-cols-4 gap-2 pt-2">
            <input
              required
              value={newUsername}
              onChange={(e) => setNewUsername(e.target.value)}
              placeholder="Username"
              className="rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-xs text-white"
            />
            <input
              value={newDisplay}
              onChange={(e) => setNewDisplay(e.target.value)}
              placeholder="Display Name"
              className="rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-xs text-white"
            />
            <input
              required
              type="password"
              value={newPassword}
              onChange={(e) => setNewPassword(e.target.value)}
              placeholder="Password"
              className="rounded-xl bg-obsidian border border-white/10 px-3 py-2 text-xs text-white"
            />
            <button type="submit" className="rounded-xl bg-white/10 hover:bg-white/20 text-xs font-semibold text-white">
              Add Profile
            </button>
          </form>
        </section>
      )}
        </div>
      </div>

      {/* Folder Browser Modal */}
      {pickerTarget === 'library' && (() => {
        const selectedNode = storageNodes.find((s) => s.id === libStorageNodeId);
        return (
          <FolderPickerModal
            initialPath={libPath || undefined}
            storageNodeId={libStorageNodeId || undefined}
            storageNodeName={selectedNode?.name}
            storageNodeUrl={selectedNode?.baseUrl}
            showMediaPreview
            onClose={() => setPickerTarget(null)}
            onSelect={(chosenPath) => {
              setLibPath(chosenPath);
              const cleaned = chosenPath.replace(/[/\\]+$/, '');
              const base = cleaned.split(/[/\\]/).filter(Boolean).pop() || '';
              if (base && !libName.trim()) {
                setLibName(base.charAt(0).toUpperCase() + base.slice(1));
              }
              if (/\b(tv|shows?|series|anime|seasons?|cartoons?)\b/i.test(base)) {
                setLibType('TvShows');
              } else if (/\b(movies?|films?|cinema)\b/i.test(base)) {
                setLibType('Movies');
              }
              setPickerTarget(null);
            }}
          />
        );
      })()}

      {pickerTarget === 'output' && settings && (
        <FolderPickerModal
          title="Select Managed Upscaled Output Folder"
          initialPath={settings.managedOutputDir || undefined}
          showMediaPreview={false}
          onClose={() => setPickerTarget(null)}
          onSelect={(chosenPath) => {
            setSettings({ ...settings, managedOutputDir: chosenPath });
            setPickerTarget(null);
          }}
        />
      )}
    </div>
  );
};
