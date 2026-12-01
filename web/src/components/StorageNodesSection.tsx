import React, { useEffect, useState } from 'react';
import {
  CheckCircle2,
  ExternalLink,
  HardDrive,
  Loader2,
  Plus,
  Power,
  Radar,
  RefreshCw,
  Trash2,
  Wifi,
  WifiOff
} from 'lucide-react';
import { api, formatBytes } from '../api';
import type {
  DiscoveredStorageNodeDto,
  StorageNodesOverviewDto,
  StorageTelemetryDto,
  StorageWritePlacementMode
} from '../types';

export const StorageNodesSection: React.FC<{
  onMessage?: (msg: string) => void;
  onNodesChanged?: () => void;
  onOverviewLoaded?: (ov: StorageNodesOverviewDto) => void;
}> = ({ onMessage, onNodesChanged, onOverviewLoaded }) => {
  const [overview, setOverview] = useState<StorageNodesOverviewDto | null>(null);
  const [discovered, setDiscovered] = useState<DiscoveredStorageNodeDto[]>([]);
  const [scanning, setScanning] = useState(false);

  // Add storage node form
  const [showAdd, setShowAdd] = useState(false);
  const [name, setName] = useState('');
  const [baseUrl, setBaseUrl] = useState('');
  const [apiKey, setApiKey] = useState('');
  const [priority, setPriority] = useState(1);
  const [macAddress, setMacAddress] = useState('');
  const [allowUpscales, setAllowUpscales] = useState(true);
  const [allowDownloads, setAllowDownloads] = useState(true);
  const [testResult, setTestResult] = useState<{ connected: boolean; message: string } | null>(null);
  const [testing, setTesting] = useState(false);
  const [saving, setSaving] = useState(false);

  const load = () => {
    api
      .getStorageNodes()
      .then((ov) => {
        setOverview(ov);
        onOverviewLoaded?.(ov);
      })
      .catch(() => {});
  };

  useEffect(() => {
    load();
    const t = window.setInterval(() => {
      if (!document.hidden) load();
    }, 20000);
    const onVis = () => {
      if (!document.hidden) load();
    };
    document.addEventListener('visibilitychange', onVis);
    return () => {
      window.clearInterval(t);
      document.removeEventListener('visibilitychange', onVis);
    };
  }, []);

  const handleScanLan = async () => {
    setScanning(true);
    try {
      const found = await api.discoverStorageNodes();
      setDiscovered(found);
      if (found.length === 0)
        onMessage?.('No Lumina.Storage nodes responded to LAN discovery (port 7361). You can still add by IP.');
    } finally {
      setScanning(false);
    }
  };

  const handleTest = async () => {
    if (!baseUrl.trim() || !apiKey.trim()) return;
    setTesting(true);
    setTestResult(null);
    try {
      setTestResult(await api.testStorageNode(baseUrl.trim(), apiKey.trim()));
    } finally {
      setTesting(false);
    }
  };

  const handleCreate = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    try {
      await api.createStorageNode({
        name: name.trim(),
        baseUrl: baseUrl.trim(),
        apiKey: apiKey.trim(),
        priority,
        allowUpscaleOutputs: allowUpscales,
        allowDownloadImports: allowDownloads,
        macAddress: macAddress.trim() || undefined
      });
      setShowAdd(false);
      setName('');
      setBaseUrl('');
      setApiKey('');
      setMacAddress('');
      setTestResult(null);
      onMessage?.('Storage Node paired!');
      load();
      onNodesChanged?.();
    } finally {
      setSaving(false);
    }
  };

  const renderCapacityBar = (tel?: StorageTelemetryDto) => {
    if (!tel) return <div className="text-[11px] text-slate-500">Waiting for telemetry...</div>;
    return (
      <div className="flex flex-wrap items-center gap-x-4 gap-y-1 text-[11px] text-slate-300">
        <span className="inline-flex items-center gap-1 text-sky-300 font-medium">
          <HardDrive className="h-3.5 w-3.5" /> {formatBytes(tel.totalFreeBytes)} free / {formatBytes(tel.totalCapacityBytes)}
        </span>
        <span>{tel.shareRootCount} shared folder(s)</span>
        {tel.ffprobeAvailable && <span className="text-emerald-300">FFprobe Ready</span>}
        {tel.activeTransfers > 0 && <span className="text-amber-300">{tel.activeTransfers} active transfer(s)</span>}
      </div>
    );
  };

  return (
    <section id="settings-storage" className="scroll-mt-6 rounded-2xl bg-surface border border-white/10 p-6 space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-lg font-semibold text-white flex items-center gap-2">
            <HardDrive className="h-5 w-5 text-indigo-400" /> Storage Nodes
          </h2>
          <p className="text-xs text-slate-400 mt-0.5">
            Run <code className="text-slate-200">Lumina.Storage</code> on other PCs/NAS boxes to pool multiple storage servers cleanly without conflicts or SMB wrangling, or keep everything on this PC.
          </p>
        </div>

        <div className="flex items-center gap-2">
          <button
            type="button"
            onClick={load}
            title="Refresh storage nodes"
            className="rounded-xl bg-white/10 hover:bg-white/20 p-2 text-slate-200"
          >
            <RefreshCw className="h-4 w-4" />
          </button>
          <button
            type="button"
            onClick={handleScanLan}
            disabled={scanning}
            className="inline-flex items-center gap-1.5 rounded-xl bg-white/10 hover:bg-white/20 px-3 py-2 text-xs font-semibold text-white"
          >
            {scanning ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Radar className="h-3.5 w-3.5" />}
            Scan LAN
          </button>
          <button
            type="button"
            onClick={() => setShowAdd((s) => !s)}
            className="inline-flex items-center gap-1.5 rounded-xl bg-indigo-600 hover:bg-indigo-500 px-3 py-2 text-xs font-semibold text-white"
          >
            <Plus className="h-3.5 w-3.5" /> Add Storage Node
          </button>
        </div>
      </div>

      {/* UDP LAN Discovery Results */}
      {discovered.length > 0 && (
        <div className="rounded-xl bg-sky-500/10 border border-sky-500/30 p-3 space-y-2">
          <div className="text-xs font-semibold text-sky-200">Discovered Lumina.Storage Nodes on LAN:</div>
          <div className="grid grid-cols-1 md:grid-cols-2 gap-2">
            {discovered.map((d) => (
              <div
                key={d.nodeId}
                className="flex items-center justify-between gap-2 rounded-lg bg-obsidian/70 px-3 py-2 text-xs"
              >
                <div className="min-w-0">
                  <div className="font-semibold text-white truncate">{d.nodeName}</div>
                  <div className="text-[11px] text-slate-400 truncate">
                    {d.baseUrl} · {formatBytes(d.totalFreeBytes)} free · {d.shareRootCount} roots
                  </div>
                </div>
                <button
                  type="button"
                  onClick={() => {
                    setName(d.nodeName);
                    setBaseUrl(d.baseUrl);
                    setShowAdd(true);
                  }}
                  className="shrink-0 rounded-lg bg-indigo-600 hover:bg-indigo-500 px-2.5 py-1 text-[11px] font-semibold text-white"
                >
                  Pair
                </button>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* Add Node Form */}
      {showAdd && (
        <form onSubmit={handleCreate} className="rounded-xl bg-obsidian/70 border border-white/10 p-4 space-y-3 text-xs">
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <div>
              <label className="block text-slate-400 mb-1">Display Name</label>
              <input
                required
                value={name}
                onChange={(e) => setName(e.target.value)}
                placeholder="NAS Box (16TB)"
                className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-white"
              />
            </div>
            <div>
              <label className="block text-slate-400 mb-1">Storage Node URL</label>
              <input
                required
                value={baseUrl}
                onChange={(e) => setBaseUrl(e.target.value)}
                placeholder="http://192.168.1.60:8098"
                className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-white font-mono"
              />
            </div>
            <div>
              <label className="block text-slate-400 mb-1">Pairing Key (from Lumina.Storage UI)</label>
              <input
                required
                type="password"
                value={apiKey}
                onChange={(e) => setApiKey(e.target.value)}
                placeholder="Paste X-Storage-Key"
                className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-white font-mono"
              />
            </div>
            <div className="grid grid-cols-2 gap-2">
              <div>
                <label className="block text-slate-400 mb-1">Priority</label>
                <input
                  type="number"
                  min={1}
                  max={99}
                  value={priority}
                  onChange={(e) => setPriority(Number(e.target.value) || 1)}
                  className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-white"
                />
              </div>
              <div>
                <label className="block text-slate-400 mb-1">MAC Address (WoL)</label>
                <input
                  value={macAddress}
                  onChange={(e) => setMacAddress(e.target.value)}
                  placeholder="AA:BB:CC:DD:EE:FF"
                  className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-white font-mono"
                />
              </div>
            </div>
          </div>

          <div className="flex flex-wrap gap-4 text-slate-200">
            <label className="flex items-center gap-2 cursor-pointer">
              <input
                type="checkbox"
                checked={allowUpscales}
                onChange={(e) => setAllowUpscales(e.target.checked)}
                className="accent-indigo-500"
              />
              Allow storing Upscale Outputs
            </label>
            <label className="flex items-center gap-2 cursor-pointer">
              <input
                type="checkbox"
                checked={allowDownloads}
                onChange={(e) => setAllowDownloads(e.target.checked)}
                className="accent-indigo-500"
              />
              Allow Download Hub Imports
            </label>
          </div>

          {testResult && (
            <div
              className={`rounded-xl px-3 py-2 border ${
                testResult.connected
                  ? 'bg-emerald-500/10 border-emerald-500/30 text-emerald-200'
                  : 'bg-red-500/15 border-red-500/30 text-red-200'
              }`}
            >
              {testResult.connected && <CheckCircle2 className="h-3.5 w-3.5 inline mr-1.5" />}
              {testResult.message}
            </div>
          )}

          <div className="flex justify-end gap-2">
            <button
              type="button"
              onClick={handleTest}
              disabled={testing}
              className="rounded-xl bg-white/10 hover:bg-white/20 px-3.5 py-2 font-semibold text-white"
            >
              {testing ? 'Testing...' : 'Test Connection'}
            </button>
            <button
              type="button"
              onClick={() => setShowAdd(false)}
              className="rounded-xl px-3.5 py-2 text-slate-300 hover:bg-white/10"
            >
              Cancel
            </button>
            <button
              type="submit"
              disabled={saving}
              className="rounded-xl bg-indigo-600 hover:bg-indigo-500 px-4 py-2 font-semibold text-white"
            >
              {saving ? 'Pairing...' : 'Save Node'}
            </button>
          </div>
        </form>
      )}

      {/* Node List + Cluster Policy */}
      {overview && (
        <div className="space-y-3 text-xs">
          {/* Embedded Local Storage */}
          <div className="rounded-xl bg-obsidian/60 border border-white/10 p-3.5 flex flex-wrap items-center justify-between gap-3">
            <div className="space-y-1">
              <div className="flex items-center gap-2">
                <Wifi className="h-3.5 w-3.5 text-emerald-400" />
                <span className="font-semibold text-white">{overview.localStorage.nodeName}</span>
                <span className="rounded-full bg-white/10 px-2 py-0.5 text-[10px] text-slate-300">
                  Embedded Local Disk
                </span>
              </div>
              {renderCapacityBar(overview.localStorage)}
            </div>
          </div>

          {/* Remote Storage Nodes */}
          {overview.remoteNodes.map((n) => {
            const online = n.telemetry?.online ?? false;
            return (
              <div
                key={n.id}
                className="rounded-xl bg-obsidian/80 border border-white/10 p-3.5 flex flex-wrap items-center justify-between gap-3"
              >
                <div className="space-y-1 min-w-0">
                  <div className="flex flex-wrap items-center gap-2">
                    {online ? (
                      <Wifi className="h-3.5 w-3.5 text-emerald-400" />
                    ) : (
                      <WifiOff className="h-3.5 w-3.5 text-red-400" />
                    )}
                    <span className="font-semibold text-white">{n.name}</span>
                    <span className="font-mono text-[11px] text-slate-400">{n.baseUrl}</span>
                    <span className="rounded-full bg-sky-500/20 text-sky-300 px-2 py-0.5 text-[10px] font-semibold">
                      Priority {n.priority}
                    </span>
                  </div>
                  {renderCapacityBar(n.telemetry)}
                  {n.telemetry?.shareRoots && n.telemetry.shareRoots.length > 0 && (
                    <div className="flex flex-wrap gap-1.5 pt-1">
                      {n.telemetry.shareRoots.map((r) => (
                        <span
                          key={r.id}
                          className="rounded-md bg-white/5 border border-white/10 px-2 py-0.5 text-[10px] text-slate-300 font-mono"
                        >
                          {r.name}: {r.path} {r.readOnly ? '(RO)' : ''}
                        </span>
                      ))}
                    </div>
                  )}
                </div>

                <div className="flex items-center gap-1.5">
                  <a
                    href={n.baseUrl}
                    target="_blank"
                    rel="noreferrer"
                    title="Open Lumina.Storage Dashboard"
                    className="rounded-lg bg-white/10 hover:bg-white/20 p-2 text-slate-200"
                  >
                    <ExternalLink className="h-3.5 w-3.5" />
                  </a>
                  {n.macAddress && (
                    <button
                      type="button"
                      onClick={async () => {
                        const res = await api.wakeStorageNode(n.id);
                        onMessage?.(res.message);
                      }}
                      title="Wake Storage PC (Wake-on-LAN)"
                      className="rounded-lg bg-amber-500/20 hover:bg-amber-500/30 p-2 text-amber-300"
                    >
                      <Power className="h-3.5 w-3.5" />
                    </button>
                  )}
                  <button
                    type="button"
                    onClick={async () => {
                      await api.updateStorageNode(n.id, { isEnabled: !n.isEnabled });
                      load();
                      onNodesChanged?.();
                    }}
                    className={`rounded-lg px-2.5 py-1.5 font-semibold ${
                      n.isEnabled ? 'bg-emerald-500/20 text-emerald-200' : 'bg-white/10 text-slate-400'
                    }`}
                  >
                    {n.isEnabled ? 'Enabled' : 'Disabled'}
                  </button>
                  <button
                    type="button"
                    onClick={async () => {
                      await api.deleteStorageNode(n.id);
                      load();
                      onNodesChanged?.();
                    }}
                    title="Remove storage node"
                    className="rounded-lg bg-white/5 hover:bg-red-500/20 p-2 text-slate-400 hover:text-red-300"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>
            );
          })}

          {/* Storage Placement & Streaming Policy */}
          <div className="rounded-xl bg-obsidian/50 border border-white/10 p-3.5 grid sm:grid-cols-2 gap-3 items-center">
            <div>
              <label className="block text-[11px] text-slate-400 mb-1">Upscale Output Placement</label>
              <select
                value={overview.upscalePlacementMode}
                onChange={async (e) => {
                  await api.updateStorageSettings({
                    upscalePlacementMode: e.target.value as StorageWritePlacementMode
                  });
                  load();
                }}
                className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-xs text-white"
              >
                <option value="SameAsSource">Same Storage Node as Source Video</option>
                <option value="MostFreeSpace">Node with Most Free Disk Space</option>
                <option value="PinnedNode">Pinned Storage Node</option>
                <option value="LocalServer">Local Lumina.Server Disk Only</option>
              </select>
            </div>

            {overview.upscalePlacementMode === 'PinnedNode' ? (
              <div>
                <label className="block text-[11px] text-slate-400 mb-1">Pinned Target Node</label>
                <select
                  value={overview.pinnedStorageNodeId || ''}
                  onChange={async (e) => {
                    const val = e.target.value;
                    await api.updateStorageSettings(
                      val ? { pinnedStorageNodeId: val } : { clearPinnedStorageNode: true }
                    );
                    load();
                  }}
                  className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-xs text-white"
                >
                  <option value="">Local Server (This PC)</option>
                  {overview.remoteNodes.map((n) => (
                    <option key={n.id} value={n.id}>
                      {n.name}
                    </option>
                  ))}
                </select>
              </div>
            ) : (
              <label className="flex items-center gap-2 text-slate-200 cursor-pointer pt-4 sm:pt-0">
                <input
                  type="checkbox"
                  checked={overview.directStreamRedirect}
                  onChange={async (e) => {
                    await api.updateStorageSettings({ directStreamRedirect: e.target.checked });
                    load();
                  }}
                  className="accent-indigo-500"
                />
                Direct LAN stream redirect (302 signed URL straight to Storage Node)
              </label>
            )}
          </div>
        </div>
      )}
    </section>
  );
};
