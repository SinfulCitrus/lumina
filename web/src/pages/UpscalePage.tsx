import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  CheckCircle2,
  Clock,
  Cpu,
  Pause,
  Play,
  RotateCcw,
  Sparkles,
  Trash2,
  XCircle,
  Zap
} from 'lucide-react';
import { api, formatBytes, isOfflineError } from '../api';
import { ServerOfflineState } from '../components/ServerOfflineState';
import { useAuth } from '../context/AuthContext';
import { useEvents } from '../context/EventsContext';
import type { ComputeNodesOverviewDto, SystemInfoDto, UpscaleJobDto, UpscalePresetDto, UpscaleQueueStatusDto } from '../types';

export const UpscalePage: React.FC = () => {
  const { user } = useAuth();
  const [jobs, setJobs] = useState<UpscaleJobDto[]>([]);
  const [presets, setPresets] = useState<UpscalePresetDto[]>([]);
  const [sysInfo, setSysInfo] = useState<SystemInfoDto | null>(null);
  const [queueStatus, setQueueStatus] = useState<UpscaleQueueStatusDto | null>(null);
  const [computeOverview, setComputeOverview] = useState<ComputeNodesOverviewDto | null>(null);
  const [offlineError, setOfflineError] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const { reconnectCount, offline: eventsOffline, upscaleProgress, lastUpscaleComplete } = useEvents();

  const load = () => {
    const onErr = (err: unknown) => {
      if (isOfflineError(err)) setOfflineError(true);
    };
    Promise.all([
      api.getJobs().then(setJobs),
      api.getPresets().then(setPresets),
      api.getSystemInfo().then(setSysInfo),
      api.getUpscaleQueueStatus().then(setQueueStatus)
    ])
      .then(() => setOfflineError(false))
      .catch(onErr);
    if (user?.isAdmin) {
      api.getComputeNodes().then(setComputeOverview).catch(onErr);
    }
  };

  useEffect(load, [lastUpscaleComplete, reconnectCount]);

  if (!sysInfo && (offlineError || eventsOffline)) {
    return <ServerOfflineState onRetry={load} />;
  }

  const updatePolicy = async (patch: Partial<UpscaleQueueStatusDto>) => {
    const updated = await api.updateUpscaleQueuePolicy(patch);
    setQueueStatus(updated);
  };

  const mergedJobs = jobs.map((j) => {
    const live = upscaleProgress[j.id];
    if (!live) return j;
    return {
      ...j,
      status: live.status,
      progressPercent: live.progressPercent,
      currentStage: live.currentStage,
      currentFps: live.currentFps,
      etaSeconds: live.etaSeconds,
      errorMessage: live.errorMessage,
      resultVersionId: live.resultVersionId ?? j.resultVersionId,
      assignedNodeName: live.assignedNodeName ?? j.assignedNodeName
    };
  });

  return (
    <div className="p-6 md:p-8 max-w-6xl space-y-8">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-bold text-white flex items-center gap-2">
            <Sparkles className="h-6 w-6 text-indigo-400" /> Upscale Studio
          </h1>
          <p className="text-sm text-slate-400 mt-1">
            Background GPU pre-processing queue powered by FFmpeg NVENC & Real-ESRGAN NCNN Vulkan.
          </p>
        </div>

        {sysInfo && (
          <div className="flex flex-wrap gap-3 text-xs">
            <div className="rounded-xl bg-surface border border-white/10 px-4 py-2.5">
              <div className="text-slate-400">GPU</div>
              <div className="font-semibold text-emerald-400 flex items-center gap-1.5 mt-0.5">
                <Cpu className="h-3.5 w-3.5" /> {sysInfo.tools.gpuName || 'CPU Fallback'}
                {queueStatus?.currentGpuUtilization !== undefined && queueStatus.currentGpuUtilization !== null && (
                  <span className="text-slate-300 font-normal">({queueStatus.currentGpuUtilization}% load)</span>
                )}
              </div>
            </div>
            <div className="rounded-xl bg-surface border border-white/10 px-4 py-2.5">
              <div className="text-slate-400">Managed Upscaled Storage</div>
              <div className="font-semibold text-white mt-0.5">
                {formatBytes(sysInfo.upscaledStorageBytes)} ({sysInfo.upscaledVersionsCount} files)
              </div>
            </div>
          </div>
        )}
      </div>

      {notice && (
        <div className="rounded-xl bg-indigo-500/20 border border-indigo-400/40 px-4 py-3 text-xs text-indigo-200">
          {notice}
        </div>
      )}

      {/* Distributed Compute Nodes Strip */}
      {user?.isAdmin && computeOverview && (
        <section className="rounded-2xl bg-surface/80 border border-white/10 px-5 py-3 flex flex-wrap items-center justify-between gap-3 text-xs">
          <div className="flex flex-wrap items-center gap-3">
            <span className="font-semibold text-slate-300">GPU Compute Pool:</span>
            {computeOverview.remoteNodes.map((n) => (
              <span
                key={n.id}
                className={`inline-flex items-center gap-1.5 rounded-full px-2.5 py-1 border ${
                  n.telemetry?.online
                    ? 'bg-emerald-500/10 border-emerald-500/30 text-emerald-200'
                    : 'bg-white/5 border-white/10 text-slate-400'
                }`}
              >
                <span className={`h-1.5 w-1.5 rounded-full ${n.telemetry?.online ? 'bg-emerald-400' : 'bg-slate-500'}`} />
                {n.name}
                {n.telemetry?.gpu.gpuUtilizationPercent !== undefined && n.telemetry?.gpu.gpuUtilizationPercent !== null
                  ? ` (${n.telemetry.gpu.gpuUtilizationPercent}%)`
                  : ''}
              </span>
            ))}
            <span className="inline-flex items-center gap-1.5 rounded-full bg-white/5 border border-white/10 px-2.5 py-1 text-slate-300">
              <Cpu className="h-3 w-3 text-indigo-400" />
              {computeOverview.localNode.nodeName}
            </span>
          </div>
          <Link to="/settings#settings-compute" className="text-indigo-300 font-semibold hover:underline">
            Manage Nodes →
          </Link>
        </section>
      )}

      {/* GPU-Aware Scheduler & Storage Policy Bar */}
      {user?.isAdmin && queueStatus && (
        <section className="rounded-2xl bg-surface border border-white/10 p-5 flex flex-wrap items-center justify-between gap-4">
          <div className="flex flex-wrap items-center gap-4 text-xs">
            <button
              onClick={() => updatePolicy({ isPaused: !queueStatus.isPaused })}
              className={`inline-flex items-center gap-1.5 rounded-xl px-4 py-2 font-semibold ${
                queueStatus.isPaused
                  ? 'bg-emerald-600 hover:bg-emerald-500 text-white'
                  : 'bg-amber-500/20 hover:bg-amber-500/30 border border-amber-500/40 text-amber-200'
              }`}
            >
              {queueStatus.isPaused ? <Play className="h-3.5 w-3.5 fill-current" /> : <Pause className="h-3.5 w-3.5" />}
              {queueStatus.isPaused ? 'Resume Queue' : 'Pause Queue'}
            </button>

            <label className="flex items-center gap-2 text-slate-200">
              <input
                type="checkbox"
                checked={queueStatus.pauseWhenGpuBusy}
                onChange={(e) => updatePolicy({ pauseWhenGpuBusy: e.target.checked })}
              />
              Auto-pause when GPU busy (≥ {queueStatus.gpuBusyThresholdPercent}%)
            </label>

            <label className="flex items-center gap-2 text-slate-200">
              <input
                type="checkbox"
                checked={queueStatus.scheduleEnabled}
                onChange={(e) => updatePolicy({ scheduleEnabled: e.target.checked })}
              />
              <Clock className="h-3.5 w-3.5 text-indigo-400" /> Quiet Hours:
              <input
                type="time"
                value={queueStatus.scheduleStart}
                onChange={(e) => updatePolicy({ scheduleStart: e.target.value })}
                className="rounded-lg bg-obsidian border border-white/10 px-2 py-1 text-white"
              />
              <span>–</span>
              <input
                type="time"
                value={queueStatus.scheduleEnd}
                onChange={(e) => updatePolicy({ scheduleEnd: e.target.value })}
                className="rounded-lg bg-obsidian border border-white/10 px-2 py-1 text-white"
              />
            </label>
          </div>

          <div className="flex items-center gap-3 text-xs">
            <span className="text-slate-400">
              Status: <span className="text-indigo-300 font-semibold">{queueStatus.activeStateReason}</span>
            </span>
            <button
              onClick={async () => {
                const res = await api.purgeWatchedUpscales();
                setNotice(`Purged ${res.removedCount} watched upscaled file(s), freed ${formatBytes(res.freedBytes)}.`);
                load();
              }}
              className="inline-flex items-center gap-1.5 rounded-xl bg-red-500/15 hover:bg-red-500/25 border border-red-500/30 px-3 py-1.5 font-semibold text-red-200"
            >
              <Trash2 className="h-3.5 w-3.5" /> Purge Watched
            </button>
          </div>
        </section>
      )}

      {/* Available Engines & Presets */}
      <section>
        <h2 className="text-xs font-semibold uppercase tracking-wider text-slate-400 mb-3">
          Configured Upscaling Engines & Presets
        </h2>
        <div className="grid sm:grid-cols-2 lg:grid-cols-3 gap-3">
          {presets.map((p) => (
            <div
              key={p.id}
              className="rounded-xl bg-surface/80 border border-white/10 p-4 flex flex-col justify-between"
            >
              <div>
                <div className="flex items-center justify-between gap-2">
                  <span className="font-semibold text-sm text-white flex items-center gap-1.5">
                    {p.engine === 'RealEsrganVulkan' ? (
                      <Sparkles className="h-4 w-4 text-fuchsia-400" />
                    ) : (
                      <Zap className="h-4 w-4 text-amber-400" />
                    )}
                    {p.name}
                  </span>
                </div>
                <p className="mt-1.5 text-xs text-slate-400">{p.description}</p>
              </div>
              <div className="mt-3 flex items-center justify-between text-[11px]">
                <span className="text-slate-500">{p.modelName || 'Lanczos + Sharpen'}</span>
                <span className={p.isAvailable ? 'text-emerald-400 font-semibold' : 'text-red-400'}>
                  {p.isAvailable ? '● Ready' : '○ Missing Tool'}
                </span>
              </div>
            </div>
          ))}
        </div>
      </section>

      {/* Job Queue */}
      <section>
        <h2 className="text-xs font-semibold uppercase tracking-wider text-slate-400 mb-3">
          Processing Queue & History ({mergedJobs.length})
        </h2>

        {mergedJobs.length === 0 ? (
          <div className="rounded-2xl bg-surface/60 border border-white/5 p-10 text-center text-sm text-slate-400">
            No upscale jobs yet. Open any movie, episode, or TV season and click{' '}
            <span className="text-fuchsia-300 font-semibold">Upscale Pre-Processing</span> to queue one!
          </div>
        ) : (
          <div className="space-y-3">
            {mergedJobs.map((job) => (
              <div
                key={job.id}
                className="rounded-xl bg-surface/90 border border-white/10 p-4 flex flex-col gap-3"
              >
                <div className="flex flex-wrap items-center justify-between gap-3">
                  <div>
                    <Link
                      to={`/item/${job.mediaItemId}`}
                      className="font-semibold text-white hover:text-indigo-300"
                    >
                      {job.seriesTitle
                        ? `${job.seriesTitle} S${job.seasonNumber}E${job.episodeNumber} · ${job.mediaTitle}`
                        : job.mediaTitle}
                    </Link>
                    <div className="text-xs text-slate-400 mt-0.5 flex flex-wrap items-center gap-2">
                      <span>{job.presetName} · Target {job.targetHeight}p · {job.currentStage}</span>
                      {job.assignedNodeName && (
                        <span className="rounded-full bg-white/10 px-2 py-0.5 text-[10px] font-semibold text-indigo-200">
                          Node: {job.assignedNodeName}
                        </span>
                      )}
                    </div>
                  </div>

                  <div className="flex items-center gap-2">
                    <span
                      className={`rounded-full px-2.5 py-0.5 text-xs font-semibold ${
                        job.status === 'Completed'
                          ? 'bg-emerald-500/20 text-emerald-300'
                          : job.status === 'Running'
                          ? 'bg-indigo-500/20 text-indigo-300'
                          : job.status === 'Failed'
                          ? 'bg-red-500/20 text-red-300'
                          : 'bg-white/10 text-slate-300'
                      }`}
                    >
                      {job.status}
                    </span>

                    {job.status === 'Completed' && job.resultVersionId && (
                      <Link
                        to={`/play/${job.mediaItemId}?version=${job.resultVersionId}`}
                        className="inline-flex items-center gap-1 rounded-lg bg-indigo-600 hover:bg-indigo-500 px-3 py-1.5 text-xs font-semibold text-white"
                      >
                        <Play className="h-3.5 w-3.5 fill-current" /> Watch
                      </Link>
                    )}

                    {(job.status === 'Running' || job.status === 'Queued') && (
                      <button
                        onClick={async () => {
                          await api.cancelJob(job.id);
                          load();
                        }}
                        className="rounded-lg bg-white/10 hover:bg-red-500/20 hover:text-red-300 p-1.5 text-slate-300"
                        title="Cancel job"
                      >
                        <XCircle className="h-4 w-4" />
                      </button>
                    )}

                    {(job.status === 'Failed' || job.status === 'Cancelled') && (
                      <button
                        onClick={async () => {
                          await api.retryJob(job.id);
                          load();
                        }}
                        className="rounded-lg bg-white/10 hover:bg-indigo-500/20 p-1.5 text-slate-300"
                        title="Retry job"
                      >
                        <RotateCcw className="h-4 w-4" />
                      </button>
                    )}

                    {job.status !== 'Running' && (
                      <button
                        onClick={async () => {
                          await api.deleteJob(job.id);
                          load();
                        }}
                        className="rounded-lg bg-white/5 hover:bg-red-500/20 hover:text-red-300 p-1.5 text-slate-400"
                        title="Remove from history"
                      >
                        <Trash2 className="h-4 w-4" />
                      </button>
                    )}
                  </div>
                </div>

                {(job.status === 'Running' || job.status === 'Queued') && (
                  <div>
                    <div className="h-2 w-full rounded-full bg-white/10 overflow-hidden">
                      <div
                        className="h-full bg-gradient-to-r from-indigo-500 to-fuchsia-500 transition-all duration-300"
                        style={{ width: `${Math.max(2, job.progressPercent)}%` }}
                      />
                    </div>
                    <div className="mt-1.5 flex justify-between text-[11px] text-slate-400">
                      <span>{job.progressPercent.toFixed(1)}%</span>
                      <span>
                        {job.currentFps > 0 ? `${job.currentFps} fps` : ''}
                        {job.etaSeconds ? ` · ETA ${Math.ceil(job.etaSeconds)}s` : ''}
                      </span>
                    </div>
                  </div>
                )}

                {job.status === 'Completed' && (
                  <div className="flex items-center gap-1.5 text-xs text-emerald-400">
                    <CheckCircle2 className="h-4 w-4" /> Upscaled version registered and ready to stream.
                  </div>
                )}

                {job.errorMessage && (
                  <div className="rounded-lg bg-red-500/10 border border-red-500/30 px-3 py-2 text-xs text-red-300">
                    {job.errorMessage}
                  </div>
                )}
              </div>
            ))}
          </div>
        )}
      </section>
    </div>
  );
};
