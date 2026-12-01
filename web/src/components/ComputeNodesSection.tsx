import React, { useEffect, useState } from 'react';
import {
  CheckCircle2,
  Cpu,
  ExternalLink,
  Loader2,
  Plus,
  Power,
  Radar,
  RefreshCw,
  Server,
  Trash2,
  Wifi,
  WifiOff
} from 'lucide-react';
import { api } from '../api';
import type { ComputeNodesOverviewDto, DiscoveredComputeNodeDto, NodeTelemetryDto } from '../types';

export const ComputeNodesSection: React.FC<{ onMessage?: (msg: string) => void }> = ({ onMessage }) => {
  const [overview, setOverview] = useState<ComputeNodesOverviewDto | null>(null);
  const [discovered, setDiscovered] = useState<DiscoveredComputeNodeDto[]>([]);
  const [scanning, setScanning] = useState(false);

  // Add node form
  const [showAdd, setShowAdd] = useState(false);
  const [name, setName] = useState('');
  const [baseUrl, setBaseUrl] = useState('');
  const [apiKey, setApiKey] = useState('');
  const [priority, setPriority] = useState(1);
  const [macAddress, setMacAddress] = useState('');
  const [enableUpscaling, setEnableUpscaling] = useState(true);
  const [enableHls, setEnableHls] = useState(true);
  const [enableSlm, setEnableSlm] = useState(true);
  const [storagePrefix, setStoragePrefix] = useState('');
  const [computePrefix, setComputePrefix] = useState('');
  const [testResult, setTestResult] = useState<{ connected: boolean; message: string } | null>(null);
  const [testing, setTesting] = useState(false);
  const [saving, setSaving] = useState(false);

  const load = () => {
    api.getComputeNodes().then(setOverview).catch(() => {});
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
      const found = await api.discoverComputeNodes();
      setDiscovered(found);
      if (found.length === 0) onMessage?.('No Lumina.Compute nodes responded to LAN discovery (port 7360). You can still add by IP.');
    } finally {
      setScanning(false);
    }
  };

  const handleTest = async () => {
    if (!baseUrl.trim() || !apiKey.trim()) return;
    setTesting(true);
    setTestResult(null);
    try {
      setTestResult(await api.testComputeNode(baseUrl.trim(), apiKey.trim()));
    } finally {
      setTesting(false);
    }
  };

  const handleCreate = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    try {
      const pathMappings =
        storagePrefix.trim() && computePrefix.trim()
          ? [{ storagePrefix: storagePrefix.trim(), computePrefix: computePrefix.trim() }]
          : [];
      await api.createComputeNode({
        name: name.trim(),
        baseUrl: baseUrl.trim(),
        apiKey: apiKey.trim(),
        priority,
        enableUpscaling,
        enableHlsTranscoding: enableHls,
        enableSlm,
        macAddress: macAddress.trim() || undefined,
        pathMappings
      });
      setShowAdd(false);
      setName('');
      setBaseUrl('');
      setApiKey('');
      setMacAddress('');
      setStoragePrefix('');
      setComputePrefix('');
      setTestResult(null);
      onMessage?.('GPU Compute Node paired!');
      load();
    } finally {
      setSaving(false);
    }
  };

  const renderGpuBar = (tel?: NodeTelemetryDto) => {
    if (!tel) return <div className="text-[11px] text-slate-500">Waiting for telemetry...</div>;
    const vPct = tel.gpu.vramTotalMb ? Math.round(((tel.gpu.vramUsedMb || 0) / tel.gpu.vramTotalMb) * 100) : 0;
    return (
      <div className="flex flex-wrap items-center gap-x-4 gap-y-1 text-[11px] text-slate-300">
        <span className="inline-flex items-center gap-1 text-emerald-300 font-medium">
          <Cpu className="h-3.5 w-3.5" /> {tel.gpu.gpuName || 'CPU Fallback'}
        </span>
        {tel.gpu.gpuUtilizationPercent !== undefined && tel.gpu.gpuUtilizationPercent !== null && (
          <span>GPU {tel.gpu.gpuUtilizationPercent}%</span>
        )}
        {tel.gpu.vramTotalMb && (
          <span>
            VRAM {tel.gpu.vramUsedMb}/{tel.gpu.vramTotalMb} MB ({vPct}%)
          </span>
        )}
        {tel.gpu.temperatureC !== undefined && tel.gpu.temperatureC !== null && <span>{tel.gpu.temperatureC}°C</span>}
        <span className="text-slate-400">· {tel.activeStateReason}</span>
      </div>
    );
  };

  return (
    <section id="settings-compute" className="scroll-mt-6 rounded-2xl bg-surface border border-white/10 p-6 space-y-5 text-xs">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-lg font-semibold text-white flex items-center gap-2">
            <Server className="h-5 w-5 text-indigo-400" /> Distributed GPU Compute Nodes
          </h2>
          <p className="text-slate-400 mt-0.5">
            Share GPU compute across your LAN: keep Lumina on a quiet storage PC while a dedicated GPU machine runs upscaling, HLS transcoding, and AI classification.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <button
            type="button"
            disabled={scanning}
            onClick={handleScanLan}
            className="inline-flex items-center gap-1.5 rounded-xl bg-white/10 hover:bg-white/20 px-3.5 py-2 font-semibold text-white"
          >
            {scanning ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Radar className="h-3.5 w-3.5 text-emerald-400" />}
            Scan LAN
          </button>
          <button
            type="button"
            onClick={() => setShowAdd((s) => !s)}
            className="inline-flex items-center gap-1.5 rounded-xl bg-indigo-600 hover:bg-indigo-500 px-3.5 py-2 font-semibold text-white"
          >
            <Plus className="h-3.5 w-3.5" /> Pair GPU Node
          </button>
          <button type="button" onClick={load} title="Refresh telemetry" className="rounded-xl bg-white/5 hover:bg-white/15 p-2 text-slate-300">
            <RefreshCw className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      {/* LAN Discovered Nodes */}
      {discovered.length > 0 && (
        <div className="rounded-xl bg-indigo-500/10 border border-indigo-400/30 p-3.5 space-y-2">
          <div className="font-semibold text-indigo-200">Discovered Lumina.Compute Nodes on LAN</div>
          <div className="space-y-2">
            {discovered.map((d) => (
              <div key={d.nodeId} className="flex flex-wrap items-center justify-between gap-2 rounded-lg bg-obsidian/70 px-3 py-2">
                <div>
                  <span className="font-semibold text-white">{d.nodeName}</span>
                  <span className="text-slate-400 ml-2 font-mono">{d.baseUrl}</span>
                  {d.gpuName && <span className="text-emerald-300 ml-2">· {d.gpuName}</span>}
                </div>
                <button
                  type="button"
                  onClick={() => {
                    setName(d.nodeName);
                    setBaseUrl(d.baseUrl);
                    setShowAdd(true);
                  }}
                  className="rounded-lg bg-indigo-600 hover:bg-indigo-500 px-3 py-1 font-semibold text-white"
                >
                  Pair This Node
                </button>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* Pair Remote Node Form */}
      {showAdd && (
        <form onSubmit={handleCreate} className="rounded-xl bg-obsidian/70 border border-white/15 p-4 space-y-3">
          <div className="font-semibold text-white text-sm">Pair Remote GPU Node (`Lumina.Compute.exe`)</div>
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <div>
              <label className="block text-slate-400 mb-1">Display Name</label>
              <input
                required
                value={name}
                onChange={(e) => setName(e.target.value)}
                placeholder="RTX 3070 Gaming PC"
                className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-white"
              />
            </div>
            <div>
              <label className="block text-slate-400 mb-1">Node URL</label>
              <input
                required
                value={baseUrl}
                onChange={(e) => setBaseUrl(e.target.value)}
                placeholder="http://192.168.1.50:8097"
                className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-white font-mono"
              />
            </div>
            <div>
              <label className="block text-slate-400 mb-1">Pairing Key (shown on `Lumina.Compute` dashboard)</label>
              <input
                required
                type="password"
                value={apiKey}
                onChange={(e) => setApiKey(e.target.value)}
                placeholder="Paste X-Compute-Key"
                className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-white font-mono"
              />
            </div>
            <div className="grid grid-cols-2 gap-2">
              <div>
                <label className="block text-slate-400 mb-1">Priority (1 = first)</label>
                <input
                  type="number"
                  min={1}
                  max={99}
                  value={priority}
                  onChange={(e) => setPriority(Number(e.target.value))}
                  className="w-full rounded-xl bg-surface border border-white/15 px-3 py-2 text-white"
                />
              </div>
              <div>
                <label className="block text-slate-400 mb-1">MAC Address (WoL optional)</label>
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
              <input type="checkbox" checked={enableUpscaling} onChange={(e) => setEnableUpscaling(e.target.checked)} className="accent-indigo-500" />
              Upscaling & 4s Previews
            </label>
            <label className="flex items-center gap-2 cursor-pointer">
              <input type="checkbox" checked={enableHls} onChange={(e) => setEnableHls(e.target.checked)} className="accent-indigo-500" />
              Live HLS Transcoding
            </label>
            <label className="flex items-center gap-2 cursor-pointer">
              <input type="checkbox" checked={enableSlm} onChange={(e) => setEnableSlm(e.target.checked)} className="accent-indigo-500" />
              AI Smart Classifier (SLM)
            </label>
          </div>

          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3 pt-1">
            <input
              value={storagePrefix}
              onChange={(e) => setStoragePrefix(e.target.value)}
              placeholder="Optional SMB Storage prefix (e.g. D:\Media)"
              className="rounded-xl bg-surface border border-white/15 px-3 py-2 text-white font-mono"
            />
            <input
              value={computePrefix}
              onChange={(e) => setComputePrefix(e.target.value)}
              placeholder="Optional SMB GPU PC path (e.g. \\STORAGE\Media)"
              className="rounded-xl bg-surface border border-white/15 px-3 py-2 text-white font-mono"
            />
          </div>

          {testResult && (
            <div
              className={`rounded-xl px-3 py-2 border ${
                testResult.connected ? 'bg-emerald-500/10 border-emerald-500/30 text-emerald-200' : 'bg-red-500/15 border-red-500/30 text-red-200'
              }`}
            >
              {testResult.connected && <CheckCircle2 className="h-3.5 w-3.5 inline mr-1.5" />}
              {testResult.message}
            </div>
          )}

          <div className="flex justify-end gap-2">
            <button type="button" onClick={handleTest} disabled={testing} className="rounded-xl bg-white/10 hover:bg-white/20 px-3.5 py-2 font-semibold text-white">
              {testing ? 'Testing...' : 'Test Connection'}
            </button>
            <button type="button" onClick={() => setShowAdd(false)} className="rounded-xl px-3.5 py-2 text-slate-300 hover:bg-white/10">
              Cancel
            </button>
            <button type="submit" disabled={saving} className="rounded-xl bg-indigo-600 hover:bg-indigo-500 px-4 py-2 font-semibold text-white">
              {saving ? 'Pairing...' : 'Save Node'}
            </button>
          </div>
        </form>
      )}

      {/* Node List (Local + Remote) */}
      {overview && (
        <div className="space-y-2.5">
          {/* Embedded Local Node */}
          <div className="rounded-xl bg-obsidian/60 border border-white/10 p-3.5 flex flex-wrap items-center justify-between gap-3">
            <div className="space-y-1">
              <div className="flex items-center gap-2">
                <Wifi className="h-3.5 w-3.5 text-emerald-400" />
                <span className="font-semibold text-white">{overview.localNode.nodeName}</span>
                <span className="rounded-full bg-white/10 px-2 py-0.5 text-[10px] text-slate-300">Embedded In-Process</span>
              </div>
              {renderGpuBar(overview.localNode)}
            </div>

            <label className="flex items-center gap-2 text-slate-200 cursor-pointer">
              <input
                type="checkbox"
                checked={overview.allowLocalFallback}
                onChange={async (e) => {
                  await api.updateComputeSettings({ allowLocalFallback: e.target.checked });
                  load();
                }}
                className="accent-indigo-500"
              />
              Allow local fallback when remote nodes are offline
            </label>
          </div>

          {/* Remote Nodes */}
          {overview.remoteNodes.map((n) => {
            const online = n.telemetry?.online ?? false;
            return (
              <div key={n.id} className="rounded-xl bg-obsidian/80 border border-white/10 p-3.5 flex flex-wrap items-center justify-between gap-3">
                <div className="space-y-1 min-w-0">
                  <div className="flex flex-wrap items-center gap-2">
                    {online ? <Wifi className="h-3.5 w-3.5 text-emerald-400" /> : <WifiOff className="h-3.5 w-3.5 text-red-400" />}
                    <span className="font-semibold text-white">{n.name}</span>
                    <span className="font-mono text-[11px] text-slate-400">{n.baseUrl}</span>
                    <span className="rounded-full bg-indigo-500/20 text-indigo-300 px-2 py-0.5 text-[10px] font-semibold">
                      Priority {n.priority}
                    </span>
                    {n.enableUpscaling && <span className="rounded-full bg-white/10 px-2 py-0.5 text-[10px] text-slate-200">Upscale</span>}
                    {n.enableHlsTranscoding && <span className="rounded-full bg-white/10 px-2 py-0.5 text-[10px] text-slate-200">HLS</span>}
                    {n.enableSlm && <span className="rounded-full bg-white/10 px-2 py-0.5 text-[10px] text-slate-200">SLM</span>}
                  </div>
                  {renderGpuBar(n.telemetry)}
                </div>

                <div className="flex items-center gap-1.5">
                  <a
                    href={n.baseUrl}
                    target="_blank"
                    rel="noreferrer"
                    title="Open Lumina.Compute Dashboard"
                    className="rounded-lg bg-white/10 hover:bg-white/20 p-2 text-slate-200"
                  >
                    <ExternalLink className="h-3.5 w-3.5" />
                  </a>
                  {n.macAddress && (
                    <button
                      type="button"
                      onClick={async () => {
                        const res = await api.wakeComputeNode(n.id);
                        onMessage?.(res.message);
                      }}
                      title="Wake PC (Wake-on-LAN)"
                      className="rounded-lg bg-amber-500/20 hover:bg-amber-500/30 p-2 text-amber-300"
                    >
                      <Power className="h-3.5 w-3.5" />
                    </button>
                  )}
                  <button
                    type="button"
                    onClick={async () => {
                      await api.updateComputeNode(n.id, { isEnabled: !n.isEnabled });
                      load();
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
                      await api.deleteComputeNode(n.id);
                      load();
                    }}
                    title="Remove node"
                    className="rounded-lg bg-white/5 hover:bg-red-500/20 p-2 text-slate-400 hover:text-red-300"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>
            );
          })}
        </div>
      )}
    </section>
  );
};
