import React, { useEffect, useState } from 'react';
import {
  CheckCircle2,
  Download,
  Folder,
  FolderOpen,
  Gauge,
  HardDrive,
  Loader2,
  Magnet,
  RefreshCw,
  Save,
  ShieldCheck,
  Sparkles,
  Video
} from 'lucide-react';
import { api } from '../api';
import { FolderPickerModal } from './FolderPickerModal';
import type {
  DownloadPolicyDto,
  DownloadTransferMode,
  LibraryDto,
  NetworkInterfaceInfoDto,
  QBittorrentTestResultDto,
  UpscalePresetDto
} from '../types';

interface Props {
  libraries: LibraryDto[];
  presets: UpscalePresetDto[];
  onSaved?: (msg: string) => void;
}

export const DownloadSettingsSection: React.FC<Props> = ({ libraries, presets, onSaved }) => {
  const [form, setForm] = useState<DownloadPolicyDto | null>(null);
  const [qbitPassword, setQbitPassword] = useState('');
  const [interfaces, setInterfaces] = useState<NetworkInterfaceInfoDto[]>([]);
  const [pickerTarget, setPickerTarget] = useState<'staging' | 'watch' | null>(null);
  const [saving, setSaving] = useState(false);
  const [testingQbit, setTestingQbit] = useState(false);
  const [qbitTest, setQbitTest] = useState<QBittorrentTestResultDto | null>(null);
  const [homeIpMsg, setHomeIpMsg] = useState<string | null>(null);

  useEffect(() => {
    api.getDownloadPolicy().then(setForm).catch(() => {});
    api.getNetworkInterfaces().then(setInterfaces).catch(() => {});
  }, []);

  if (!form) {
    return (
      <section id="settings-downloads" className="scroll-mt-6 rounded-2xl bg-surface border border-white/10 p-6 text-xs text-slate-400">
        Loading Downloads & VPN settings...
      </section>
    );
  }

  const handleSave = async () => {
    setSaving(true);
    try {
      const payload: Record<string, unknown> = {
        ...form,
        clearDefaultTargetLibrary: !form.defaultTargetLibraryId
      };
      if (qbitPassword.length > 0) payload.qBittorrentPassword = qbitPassword;
      const updated = await api.updateDownloadPolicy(payload);
      setForm(updated);
      setQbitPassword('');
      onSaved?.('Downloads & VPN settings saved!');
    } finally {
      setSaving(false);
    }
  };

  const handleTestQbit = async () => {
    setTestingQbit(true);
    setQbitTest(null);
    try {
      const patch: Record<string, unknown> = {
        qBittorrentUrl: form.qBittorrentUrl,
        qBittorrentUsername: form.qBittorrentUsername,
        qBittorrentCategory: form.qBittorrentCategory
      };
      if (qbitPassword.length > 0) patch.qBittorrentPassword = qbitPassword;
      await api.updateDownloadPolicy(patch);
      setQbitTest(await api.testQBittorrent());
    } finally {
      setTestingQbit(false);
    }
  };

  const handleHomeIp = async (clear: boolean) => {
    const res = await api.rememberHomeIp(clear);
    setHomeIpMsg(res.message);
    setForm((f) => (f ? { ...f, hasHomeIpGuard: !clear } : f));
  };

  return (
    <section id="settings-downloads" className="scroll-mt-6 rounded-2xl bg-surface border border-white/10 p-6 space-y-5 text-xs">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 className="text-lg font-semibold text-white flex items-center gap-2">
          <Download className="h-5 w-5 text-indigo-400" /> Downloads & VPN
        </h2>
        <button
          type="button"
          disabled={saving}
          onClick={handleSave}
          className="inline-flex items-center gap-2 rounded-xl bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 px-4 py-2 text-xs font-semibold text-white"
        >
          <Save className="h-3.5 w-3.5" /> {saving ? 'Saving...' : 'Save Download Settings'}
        </button>
      </div>

      {/* Security & Privacy */}
      <div className="rounded-xl bg-obsidian/50 border border-white/10 p-4 space-y-3">
        <div className="flex items-center gap-2 font-bold text-white text-sm">
          <ShieldCheck className="h-4 w-4 text-indigo-400" /> Security & Privacy
        </div>

        <label className="flex items-center justify-between gap-3 cursor-pointer">
          <div>
            <div className="font-semibold text-white">Require Active VPN for Torrents (Fail-Closed Kill-Switch)</div>
            <div className="text-slate-400">Blocks & hard-stops all torrents within 2s if your VPN disconnects.</div>
          </div>
          <input
            type="checkbox"
            checked={form.requireVpnForTorrents}
            onChange={(e) => setForm({ ...form, requireVpnForTorrents: e.target.checked })}
            className="h-4 w-4 accent-emerald-500"
          />
        </label>

        <div>
          <div className="flex items-center justify-between mb-1">
            <label className="text-slate-300 font-medium">VPN Network Interface</label>
            <button
              type="button"
              onClick={() => api.getNetworkInterfaces().then(setInterfaces)}
              className="text-[11px] text-indigo-300 hover:underline inline-flex items-center gap-1"
            >
              <RefreshCw className="h-3 w-3" /> Refresh
            </button>
          </div>
          <select
            value={form.vpnInterfaceName}
            onChange={(e) => setForm({ ...form, vpnInterfaceName: e.target.value })}
            className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
          >
            <option value="auto">Auto-detect any active VPN (NordLynx, WireGuard, OpenVPN, Mullvad, Proton...)</option>
            {interfaces.map((nic) => (
              <option key={nic.name} value={nic.name}>
                {nic.name} {nic.detectedVpnFamily ? `[${nic.detectedVpnFamily}]` : ''} — {nic.status}{' '}
                {nic.ipv4Address ? `(${nic.ipv4Address})` : ''}
              </option>
            ))}
          </select>
        </div>

        <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl bg-obsidian/70 border border-white/10 px-3 py-2">
          <div>
            <div className="font-medium text-white">Home ISP IP Leak Guard</div>
            <div className="text-[11px] text-slate-400">
              {form.hasHomeIpGuard
                ? 'Active (hashed locally) — blocks torrents if exit IP matches home IP'
                : 'Optional: click while VPN is OFF to remember your Home ISP IP'}
            </div>
          </div>
          <div className="flex gap-1.5">
            <button
              type="button"
              onClick={() => handleHomeIp(false)}
              className="rounded-lg bg-white/10 hover:bg-white/20 px-2.5 py-1 font-semibold text-white"
            >
              Save Current IP
            </button>
            {form.hasHomeIpGuard && (
              <button
                type="button"
                onClick={() => handleHomeIp(true)}
                className="rounded-lg bg-red-500/20 hover:bg-red-500/30 px-2.5 py-1 text-red-200"
              >
                Clear
              </button>
            )}
          </div>
        </div>
        {homeIpMsg && <div className="text-[11px] text-emerald-300">{homeIpMsg}</div>}

        <div className="grid grid-cols-1 sm:grid-cols-2 gap-2 pt-1">
          {[
            ['forceTorrentEncryption', 'Force RC4 Peer Encryption'],
            ['disableUpnpOnVpn', 'Disable UPnP / NAT-PMP'],
            ['disableLpdOnVpn', 'Disable Local Peer Discovery'],
            ['disableIpv6Torrents', 'Disable IPv6 on Torrents'],
            ['randomizeListenPort', 'Randomize Listen Port'],
            ['blockDangerousExtensions', 'Block .exe / Scripts / Malware'],
            ['scanWithDefenderBeforeImport', 'Windows Defender Scan Pre-Import'],
            ['zeroHistoryMode', 'Zero-History (Purge After Import)']
          ].map(([key, label]) => (
            <label key={key} className="flex items-center gap-2 text-slate-200 cursor-pointer">
              <input
                type="checkbox"
                checked={Boolean(form[key as keyof DownloadPolicyDto])}
                onChange={(e) => setForm({ ...form, [key]: e.target.checked })}
                className="accent-emerald-500"
              />
              {label}
            </label>
          ))}
        </div>
      </div>

      {/* Storage, Queue & Watch Folder */}
      <div className="rounded-xl bg-obsidian/50 border border-white/10 p-4 space-y-3">
        <div className="flex items-center gap-2 font-bold text-white text-sm">
          <HardDrive className="h-4 w-4 text-indigo-400" /> Storage, Queue & Watch Folder
        </div>
        <div>
          <label className="block text-slate-400 mb-1">Staging Directory (keeps incomplete files out of libraries)</label>
          <div className="flex gap-2">
            <input
              value={form.stagingDir}
              onChange={(e) => setForm({ ...form, stagingDir: e.target.value })}
              className="flex-1 rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white font-mono"
            />
            <button
              type="button"
              onClick={() => setPickerTarget('staging')}
              className="inline-flex items-center gap-1.5 rounded-xl bg-white/10 hover:bg-white/20 px-3 py-2 font-semibold text-white shrink-0"
            >
              <FolderOpen className="h-3.5 w-3.5" /> Browse
            </button>
          </div>
        </div>
        <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
          <div>
            <label className="block text-slate-400 mb-1">Default Library</label>
            <select
              value={form.defaultTargetLibraryId || ''}
              onChange={(e) => setForm({ ...form, defaultTargetLibraryId: e.target.value || undefined })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-2.5 py-2 text-white"
            >
              <option value="">None (Stage only)</option>
              {libraries.map((l) => (
                <option key={l.id} value={l.id}>
                  {l.name}
                </option>
              ))}
            </select>
          </div>
          <div>
            <label className="block text-slate-400 mb-1">Max Concurrent</label>
            <input
              type="number"
              min={1}
              max={10}
              value={form.maxConcurrentDownloads}
              onChange={(e) => setForm({ ...form, maxConcurrentDownloads: Number(e.target.value) })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
          </div>
          <div>
            <label className="block text-slate-400 mb-1">Min Free Disk (GB)</label>
            <input
              type="number"
              min={1}
              max={500}
              value={form.minFreeDiskGb}
              onChange={(e) => setForm({ ...form, minFreeDiskGb: Number(e.target.value) })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
          </div>
        </div>
        <div className="space-y-2 pt-1">
          <label className="flex items-center gap-2 text-slate-200 cursor-pointer">
            <input
              type="checkbox"
              checked={form.watchFolderEnabled}
              onChange={(e) => setForm({ ...form, watchFolderEnabled: e.target.checked })}
              className="accent-indigo-500"
            />
            <Folder className="h-3.5 w-3.5 text-amber-400" /> Auto-queue <code className="font-mono">.torrent</code> files dropped in Watch Folder
          </label>
          {form.watchFolderEnabled && (
            <div className="flex gap-2">
              <input
                value={form.watchFolderPath}
                onChange={(e) => setForm({ ...form, watchFolderPath: e.target.value })}
                placeholder="C:\Users\...\Downloads\torrents"
                className="flex-1 rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white font-mono"
              />
              <button
                type="button"
                onClick={() => setPickerTarget('watch')}
                className="inline-flex items-center gap-1.5 rounded-xl bg-white/10 hover:bg-white/20 px-3 py-2 font-semibold text-white shrink-0"
              >
                <FolderOpen className="h-3.5 w-3.5" /> Browse
              </button>
            </div>
          )}
        </div>
      </div>

      {/* Bandwidth & Schedule */}
      <div className="rounded-xl bg-obsidian/50 border border-white/10 p-4 space-y-3">
        <div className="flex items-center gap-2 font-bold text-white text-sm">
          <Gauge className="h-4 w-4 text-indigo-400" /> Bandwidth & Schedule
        </div>
        <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
          <div>
            <label className="block text-slate-400 mb-1">Max Download (KB/s, 0 = ∞)</label>
            <input
              type="number"
              min={0}
              value={form.maxDownloadSpeedKbps}
              onChange={(e) => setForm({ ...form, maxDownloadSpeedKbps: Number(e.target.value) })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
          </div>
          <div>
            <label className="block text-slate-400 mb-1">Max Upload (KB/s, 0 = ∞)</label>
            <input
              type="number"
              min={0}
              value={form.maxUploadSpeedKbps}
              onChange={(e) => setForm({ ...form, maxUploadSpeedKbps: Number(e.target.value) })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
          </div>
        </div>
        <label className="flex items-center gap-2 text-slate-200 cursor-pointer">
          <input
            type="checkbox"
            checked={form.scheduleEnabled}
            onChange={(e) => setForm({ ...form, scheduleEnabled: e.target.checked })}
            className="accent-indigo-500"
          />
          Enable Overnight Full-Speed Window (Quiet Hours)
        </label>
        {form.scheduleEnabled && (
          <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
            <div>
              <label className="block text-slate-400 mb-1">Start</label>
              <input
                type="time"
                value={form.scheduleStart}
                onChange={(e) => setForm({ ...form, scheduleStart: e.target.value })}
                className="w-full rounded-xl bg-obsidian border border-white/15 px-2.5 py-1.5 text-white"
              />
            </div>
            <div>
              <label className="block text-slate-400 mb-1">End</label>
              <input
                type="time"
                value={form.scheduleEnd}
                onChange={(e) => setForm({ ...form, scheduleEnd: e.target.value })}
                className="w-full rounded-xl bg-obsidian border border-white/15 px-2.5 py-1.5 text-white"
              />
            </div>
            <div>
              <label className="block text-slate-400 mb-1">Daytime KB/s (0 = pause)</label>
              <input
                type="number"
                min={0}
                value={form.daytimeThrottleKbps}
                onChange={(e) => setForm({ ...form, daytimeThrottleKbps: Number(e.target.value) })}
                className="w-full rounded-xl bg-obsidian border border-white/15 px-2.5 py-1.5 text-white"
              />
            </div>
          </div>
        )}
      </div>

      {/* Torrent Engine & qBittorrent Bridge */}
      <div className="rounded-xl bg-obsidian/50 border border-white/10 p-4 space-y-3">
        <div className="flex items-center gap-2 font-bold text-white text-sm">
          <Magnet className="h-4 w-4 text-indigo-400" /> Torrent Engine & qBittorrent Bridge
        </div>
        <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
          <div>
            <label className="block text-slate-400 mb-1">Default Engine</label>
            <select
              value={form.defaultTorrentBackend}
              onChange={(e) => setForm({ ...form, defaultTorrentBackend: e.target.value })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            >
              <option value="BuiltIn">Built-in (MonoTorrent)</option>
              <option value="QBittorrent">qBittorrent WebUI Bridge</option>
            </select>
          </div>
          <div>
            <label className="block text-slate-400 mb-1">Max Seed Ratio (0 = stop, -1 = ∞)</label>
            <input
              type="number"
              step="0.1"
              value={form.maxSeedRatio}
              onChange={(e) => setForm({ ...form, maxSeedRatio: Number(e.target.value) })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
          </div>
          <div>
            <label className="block text-slate-400 mb-1">Max Seed Time (mins, 0 = stop)</label>
            <input
              type="number"
              value={form.maxSeedMinutes}
              onChange={(e) => setForm({ ...form, maxSeedMinutes: Number(e.target.value) })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
          </div>
          <label className="flex items-center gap-2 self-end pb-2 text-slate-200 cursor-pointer">
            <input
              type="checkbox"
              checked={form.autoDeleteStagingAfterSeed}
              onChange={(e) => setForm({ ...form, autoDeleteStagingAfterSeed: e.target.checked })}
              className="accent-indigo-500"
            />
            Clean staging after seeding
          </label>
        </div>

        <div className="border-t border-white/10 pt-3 space-y-2.5">
          <div className="text-slate-300 font-semibold">Optional qBittorrent WebUI (OS-Level VPN Interface Binding)</div>
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-2.5">
            <input
              value={form.qBittorrentUrl}
              onChange={(e) => setForm({ ...form, qBittorrentUrl: e.target.value })}
              placeholder="http://127.0.0.1:8080"
              className="rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
            <input
              value={form.qBittorrentCategory}
              onChange={(e) => setForm({ ...form, qBittorrentCategory: e.target.value })}
              placeholder="Category (lumina)"
              className="rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
            <input
              value={form.qBittorrentUsername}
              onChange={(e) => setForm({ ...form, qBittorrentUsername: e.target.value })}
              placeholder="Username"
              className="rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
            <input
              type="password"
              value={qbitPassword}
              onChange={(e) => setQbitPassword(e.target.value)}
              placeholder={form.hasQBittorrentPassword ? '•••••••• (saved encrypted)' : 'Password (DPAPI encrypted)'}
              className="rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
          </div>
          <button
            type="button"
            disabled={testingQbit}
            onClick={handleTestQbit}
            className="inline-flex items-center gap-1.5 rounded-lg bg-white/10 hover:bg-white/20 px-3 py-1.5 font-semibold text-white"
          >
            {testingQbit && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
            Test qBittorrent Connection & VPN Binding
          </button>
          {qbitTest && (
            <div
              className={`rounded-xl px-3 py-2 border ${
                qbitTest.connected
                  ? 'bg-emerald-500/10 border-emerald-500/30 text-emerald-200'
                  : 'bg-red-500/15 border-red-500/30 text-red-200'
              }`}
            >
              {qbitTest.connected && <CheckCircle2 className="h-3.5 w-3.5 inline mr-1.5" />}
              {qbitTest.message}
            </div>
          )}
        </div>
      </div>

      {/* Post-Download Automation */}
      <div className="rounded-xl bg-obsidian/50 border border-white/10 p-4 space-y-3">
        <div className="flex items-center gap-2 font-bold text-white text-sm">
          <Sparkles className="h-4 w-4 text-indigo-400" /> Post-Download Automation
        </div>
        <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
          {[
            ['autoImportOnComplete', 'Auto-Import to Library'],
            ['createSubfolderPerDownload', 'Subfolder per Download'],
            ['filterJunkFiles', 'Filter Junk & Samples'],
            ['keepSubtitles', 'Keep Subtitle Sidecars'],
            ['extractZipArchives', 'Extract .zip Archives Safely'],
            ['cleanEmptyStagingDirs', 'Clean Empty Staging Dirs'],
            ['autoScanLibrary', 'Auto-Scan Library'],
            ['autoAiClassify', 'Auto AI Smart Classify (TV)']
          ].map(([key, label]) => (
            <label key={key} className="flex items-center gap-2 text-slate-200 cursor-pointer">
              <input
                type="checkbox"
                checked={Boolean(form[key as keyof DownloadPolicyDto])}
                onChange={(e) => setForm({ ...form, [key]: e.target.checked })}
                className="accent-indigo-500"
              />
              {label}
            </label>
          ))}
        </div>

        <div className="grid grid-cols-1 sm:grid-cols-2 gap-3 pt-1">
          <div>
            <label className="block text-slate-400 mb-1">Transfer Mode</label>
            <select
              value={form.transferMode}
              onChange={(e) => setForm({ ...form, transferMode: e.target.value as DownloadTransferMode })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            >
              <option value="Hardlink">Hardlink (0 extra space, seeding-safe)</option>
              <option value="Move">Move (removes from staging)</option>
              <option value="Copy">Copy (cross-drive safe)</option>
            </select>
          </div>
          <div>
            <label className="block text-slate-400 mb-1">Min Video Size (MB)</label>
            <input
              type="number"
              min={0}
              value={form.minVideoSizeMb}
              onChange={(e) => setForm({ ...form, minVideoSizeMb: Number(e.target.value) })}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
            />
          </div>
        </div>

        <div className="border-t border-white/10 pt-3 space-y-2.5">
          <label className="flex items-center gap-2 text-slate-200 font-semibold cursor-pointer">
            <input
              type="checkbox"
              checked={form.autoUpscaleEnabled}
              onChange={(e) => setForm({ ...form, autoUpscaleEnabled: e.target.checked })}
              className="accent-fuchsia-500"
            />
            Auto-Queue GPU Upscale After Import
          </label>
          {form.autoUpscaleEnabled && (
            <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
              <select
                value={form.autoUpscalePresetId || ''}
                onChange={(e) => setForm({ ...form, autoUpscalePresetId: e.target.value || undefined })}
                className="rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
              >
                <option value="">Select preset...</option>
                {presets.filter((p) => p.isAvailable).map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.name}
                  </option>
                ))}
              </select>
              <select
                value={form.autoUpscaleMaxSourceHeight}
                onChange={(e) => setForm({ ...form, autoUpscaleMaxSourceHeight: Number(e.target.value) })}
                className="rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
              >
                <option value={720}>Only if ≤ 720p</option>
                <option value={1080}>Only if ≤ 1080p</option>
                <option value={2160}>All resolutions</option>
              </select>
            </div>
          )}
        </div>
      </div>

      {/* Web Video (yt-dlp) */}
      <div className="rounded-xl bg-obsidian/50 border border-white/10 p-4 space-y-3">
        <div className="flex items-center gap-2 font-bold text-white text-sm">
          <Video className="h-4 w-4 text-indigo-400" /> Web Video (yt-dlp) Defaults
        </div>
        <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
          <select
            value={form.ytDlpDefaultQuality}
            onChange={(e) => setForm({ ...form, ytDlpDefaultQuality: e.target.value })}
            className="rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
          >
            <option value="best">Best Quality</option>
            <option value="2160p">4K (2160p)</option>
            <option value="1080p">1080p</option>
            <option value="720p">720p</option>
          </select>
          <select
            value={form.ytDlpPreferredContainer}
            onChange={(e) => setForm({ ...form, ytDlpPreferredContainer: e.target.value })}
            className="rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-white"
          >
            <option value="mp4">MP4</option>
            <option value="mkv">MKV</option>
          </select>
        </div>
      </div>

      <button
        type="button"
        disabled={saving}
        onClick={handleSave}
        className="inline-flex items-center gap-2 rounded-xl bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 px-5 py-2.5 text-sm font-semibold text-white"
      >
        <Save className="h-4 w-4" /> {saving ? 'Saving...' : 'Save Download Settings'}
      </button>

      {pickerTarget && (
        <FolderPickerModal
          title={pickerTarget === 'staging' ? 'Select Download Staging Directory' : 'Select .torrent Watch Folder'}
          initialPath={(pickerTarget === 'staging' ? form.stagingDir : form.watchFolderPath) || undefined}
          showMediaPreview={false}
          onClose={() => setPickerTarget(null)}
          onSelect={(chosenPath) => {
            if (pickerTarget === 'staging') {
              setForm({ ...form, stagingDir: chosenPath });
            } else {
              setForm({ ...form, watchFolderPath: chosenPath });
            }
            setPickerTarget(null);
          }}
        />
      )}
    </section>
  );
};
