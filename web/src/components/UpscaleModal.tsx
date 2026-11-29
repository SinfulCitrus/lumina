import React, { useEffect, useMemo, useState } from 'react';
import { Columns2, Cpu, HardDrive, Loader2, Sparkles, X, Zap } from 'lucide-react';
import { api, formatBytes } from '../api';
import { SplitComparePlayer } from './SplitComparePlayer';
import type { UpscalePresetDto, UpscalePreviewResponse } from '../types';

const PREVIEW_DURATION_SECONDS = 4;

export interface UpscaleSourceHint {
  durationSeconds: number;
  height?: number;
  fileSizeBytes?: number;
}

function estimateOutputForPreset(
  preset: UpscalePresetDto,
  sources: UpscaleSourceHint[]
): { bytes: number; targetHeight: number } | null {
  if (!sources.length) return null;

  const isAnime = preset.id.includes('anime');
  const isFilmAi = preset.id.includes('film');
  // Base 1080p video bitrate (Mbps) calibrated to Lumina's NVENC CQ 18/19 VBR settings
  const base1080pMbps = isAnime ? 4.8 : isFilmAi ? 8.5 : preset.id === 'nvenc-fast-4k' ? 6.0 : 6.5;
  const audioMbps = 0.256;

  let totalBytes = 0;
  let representativeTargetH = preset.targetHeight ?? 1080;

  for (const src of sources) {
    const dur = Math.max(0, src.durationSeconds || 0);
    if (dur <= 0) continue;
    const srcH = src.height && src.height > 0 ? src.height : 720;
    const targetH = preset.targetHeight
      ? preset.targetHeight
      : preset.scaleFactor
        ? Math.min(2160, srcH * preset.scaleFactor)
        : Math.max(1080, srcH * 2);
    representativeTargetH = targetH;

    // H.264 VBR bitrate scales roughly as height^1.75 relative to 1080p
    const areaFactor = Math.pow(targetH / 1080, 1.75);
    const totalMbps = base1080pMbps * areaFactor + audioMbps;
    totalBytes += (dur * totalMbps * 1_000_000) / 8;
  }

  if (totalBytes <= 0) return null;
  return { bytes: Math.round(totalBytes), targetHeight: representativeTargetH };
}

interface Props {
  title: string;
  mediaItemId?: string;
  mediaItemIds?: string[];
  seriesId?: string;
  seasonNumber?: number;
  sources?: UpscaleSourceHint[];
  onClose: () => void;
  onQueued: (message: string) => void;
}

export const UpscaleModal: React.FC<Props> = ({
  title,
  mediaItemId,
  mediaItemIds,
  seriesId,
  seasonNumber,
  sources,
  onClose,
  onQueued
}) => {
  const [presets, setPresets] = useState<UpscalePresetDto[]>([]);
  const [resolvedSources, setResolvedSources] = useState<UpscaleSourceHint[]>(sources ?? []);
  const [selected, setSelected] = useState<string>('');
  const [submitting, setSubmitting] = useState(false);
  const [previewing, setPreviewing] = useState(false);
  const [previewElapsed, setPreviewElapsed] = useState(0);
  const [preview, setPreview] = useState<UpscalePreviewResponse | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (sources && sources.length > 0) {
      setResolvedSources(sources);
      return;
    }
    if (mediaItemId) {
      api
        .getItemDetail(mediaItemId)
        .then((item) => {
          const orig = item.versions.find((v) => v.isOriginal) ?? item.versions[0];
          setResolvedSources([
            {
              durationSeconds: item.durationSeconds,
              height: orig?.height,
              fileSizeBytes: orig?.fileSizeBytes
            }
          ]);
        })
        .catch(() => {});
    }
  }, [mediaItemId, sources]);

  const totalOriginalBytes = useMemo(
    () => resolvedSources.reduce((acc, s) => acc + (s.fileSizeBytes ?? 0), 0),
    [resolvedSources]
  );

  const selectedPreset = useMemo(
    () => presets.find((p) => p.id === selected) ?? null,
    [presets, selected]
  );

  const selectedEstimate = useMemo(
    () => (selectedPreset ? estimateOutputForPreset(selectedPreset, resolvedSources) : null),
    [selectedPreset, resolvedSources]
  );

  useEffect(() => {
    if (!previewing) {
      setPreviewElapsed(0);
      return;
    }
    const t = window.setInterval(() => setPreviewElapsed((s) => s + 1), 1000);
    return () => window.clearInterval(t);
  }, [previewing]);

  useEffect(() => {
    api.getPresets().then((list) => {
      setPresets(list);
      const firstAvail = list.find((p) => p.isAvailable);
      if (firstAvail) setSelected(firstAvail.id);
    });
  }, []);

  const handlePreview = async () => {
    if (!mediaItemId || !selected) return;
    setPreviewing(true);
    setError(null);
    setPreview(null);
    try {
      const res = await api.generateUpscalePreview(mediaItemId, selected, 15, PREVIEW_DURATION_SECONDS);
      setPreview(res);
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : 'Preview generation failed');
    } finally {
      setPreviewing(false);
    }
  };

  const handleStart = async () => {
    if (!selected) return;
    setSubmitting(true);
    setError(null);
    try {
      if (mediaItemId) {
        await api.enqueueUpscale(mediaItemId, selected);
        onQueued(`Queued upscaling for "${title}"`);
      } else if (mediaItemIds && mediaItemIds.length > 0) {
        const res = await api.batchUpscale({ presetId: selected, ...(seriesId ? { seriesId } : {}), ...({ mediaItemIds } as Record<string, unknown>) });
        onQueued(`Queued ${res.enqueued} selected item(s) for upscaling`);
      } else if (seriesId) {
        const res = await api.batchUpscale({ seriesId, seasonNumber, presetId: selected });
        onQueued(`Queued ${res.enqueued} episode(s) for upscaling`);
      }
      onClose();
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : 'Failed to enqueue upscale job');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4">
      <div className="w-full max-w-2xl rounded-2xl bg-surface border border-white/10 shadow-2xl overflow-hidden max-h-[90vh] flex flex-col">
        <div className="flex items-center justify-between px-6 py-4 border-b border-white/10">
          <div className="flex items-center gap-2">
            <Sparkles className="h-5 w-5 text-indigo-400" />
            <h2 className="text-lg font-semibold">Upscale Pre-Processing</h2>
          </div>
          <button onClick={onClose} className="rounded-lg p-1 text-slate-400 hover:bg-white/10 hover:text-white">
            <X className="h-5 w-5" />
          </button>
        </div>

        <div className="p-6 space-y-4 overflow-y-auto">
          <p className="text-sm text-slate-300">
            Choose an upscaling engine for <span className="font-semibold text-white">{title}</span>. Your original file
            stays untouched — the upscaled version is saved in your managed folder and selectable in the player.
          </p>

          {previewing && (
            <div className="rounded-xl bg-indigo-500/15 border border-indigo-400/30 px-4 py-3 flex items-center justify-between text-xs text-indigo-200">
              <span className="flex items-center gap-2">
                <Loader2 className="h-4 w-4 animate-spin text-indigo-400" />
                Running {PREVIEW_DURATION_SECONDS}s GPU preview on your RTX 3070… ({previewElapsed}s elapsed)
              </span>
              <span className="text-[11px] text-slate-400">4x AI on 1080p takes ~1–2 min; 2x AI takes ~15s</span>
            </div>
          )}

          {preview && (
            <div className="space-y-2">
              <div className="flex items-center justify-between text-xs text-slate-300">
                <span className="font-semibold text-indigo-300">
                  {PREVIEW_DURATION_SECONDS}s Live Preview — {preview.presetName} (generated in {preview.elapsedSeconds}s)
                </span>
                <button onClick={() => setPreview(null)} className="text-slate-400 hover:text-white">
                  Hide Preview
                </button>
              </div>
              <SplitComparePlayer
                originalUrl={preview.originalClipUrl}
                upscaledUrl={preview.upscaledClipUrl}
                originalLabel="Original"
                upscaledLabel={preview.presetName}
              />
            </div>
          )}

          <div className="space-y-2.5 max-h-72 overflow-y-auto pr-1">
            {presets.map((p) => {
              const isAi = p.engine === 'RealEsrganVulkan';
              const active = selected === p.id;
              const est = estimateOutputForPreset(p, resolvedSources);
              return (
                <button
                  key={p.id}
                  disabled={!p.isAvailable}
                  onClick={() => setSelected(p.id)}
                  className={`w-full text-left rounded-xl p-3.5 border transition-all ${
                    active
                      ? 'border-indigo-400 bg-indigo-500/15'
                      : 'border-white/10 bg-card/60 hover:border-white/25'
                  } ${!p.isAvailable ? 'opacity-45 cursor-not-allowed' : ''}`}
                >
                  <div className="flex items-center justify-between gap-2">
                    <div className="flex items-center gap-2 min-w-0">
                      {isAi ? (
                        <Sparkles className="h-4 w-4 shrink-0 text-fuchsia-400" />
                      ) : (
                        <Zap className="h-4 w-4 shrink-0 text-amber-400" />
                      )}
                      <span className="font-semibold text-sm text-white truncate">{p.name}</span>
                    </div>
                    <div className="flex items-center gap-1.5 shrink-0">
                      {est && (
                        <span
                          title={`Estimated output at ${est.targetHeight}p (VBR CQ varies ±25% with scene detail)`}
                          className="inline-flex items-center gap-1 text-[11px] font-medium px-2 py-0.5 rounded-full bg-white/10 text-slate-200"
                        >
                          <HardDrive className="h-3 w-3 text-slate-400" />
                          ~{formatBytes(est.bytes)}
                          {resolvedSources.length > 1 ? ` (${resolvedSources.length})` : ''}
                        </span>
                      )}
                      <span
                        className={`text-[11px] font-semibold px-2 py-0.5 rounded-full ${
                          isAi ? 'bg-fuchsia-500/20 text-fuchsia-300' : 'bg-amber-500/20 text-amber-300'
                        }`}
                      >
                        {p.isAvailable ? p.badge : 'Tool Unavailable'}
                      </span>
                    </div>
                  </div>
                  <p className="mt-1 text-xs text-slate-400">{p.description}</p>
                </button>
              );
            })}
          </div>

          {error && <div className="rounded-lg bg-red-500/15 border border-red-500/30 px-3 py-2 text-xs text-red-300">{error}</div>}
        </div>

        <div className="flex flex-wrap items-center justify-between gap-2 px-6 py-4 bg-black/25 border-t border-white/10">
          <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-slate-400">
            <span className="flex items-center gap-1.5">
              <Cpu className="h-4 w-4 text-emerald-400" />
              RTX GPU queue
            </span>
            {selectedEstimate && (
              <span className="flex items-center gap-1 text-slate-300">
                <HardDrive className="h-3.5 w-3.5 text-indigo-400" />
                Est. ~{formatBytes(selectedEstimate.bytes)} ({selectedEstimate.targetHeight}p)
                {totalOriginalBytes > 0 && (
                  <span className="text-slate-500">· orig {formatBytes(totalOriginalBytes)}</span>
                )}
              </span>
            )}
          </div>
          <div className="flex items-center gap-2">
            {mediaItemId && (
              <button
                disabled={!selected || previewing}
                onClick={handlePreview}
                className="inline-flex items-center gap-1.5 rounded-lg bg-white/10 hover:bg-white/20 disabled:opacity-50 px-3.5 py-2 text-xs font-semibold text-white"
              >
                {previewing ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Columns2 className="h-3.5 w-3.5" />}
                {previewing ? `Rendering (${previewElapsed}s)…` : `${PREVIEW_DURATION_SECONDS}s Split Preview`}
              </button>
            )}
            <button onClick={onClose} className="rounded-lg px-3.5 py-2 text-sm text-slate-300 hover:bg-white/10">
              Cancel
            </button>
            <button
              disabled={!selected || submitting}
              onClick={handleStart}
              className="rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 px-4 py-2 text-sm font-semibold text-white"
            >
              {submitting ? 'Queuing...' : 'Add to Queue'}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
};
