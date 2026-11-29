import React, { useMemo, useState } from 'react';
import { Check, Image, X } from 'lucide-react';
import { api } from '../api';

interface Props {
  mediaItemId: string;
  durationSeconds: number;
  hasSeries: boolean;
  onClose: () => void;
  onSaved: () => void;
}

export const PosterPickerModal: React.FC<Props> = ({
  mediaItemId,
  durationSeconds,
  hasSeries,
  onClose,
  onSaved
}) => {
  const safeDur = Math.max(10, durationSeconds || 60);
  const presets = useMemo(
    () => [0.08, 0.18, 0.3, 0.42, 0.55, 0.68, 0.8, 0.9].map((r) => Math.round(safeDur * r)),
    [safeDur]
  );

  const [selectedTs, setSelectedTs] = useState<number>(presets[2]);
  const [applyToSeries, setApplyToSeries] = useState(false);
  const [saving, setSaving] = useState(false);

  const handleSave = async () => {
    setSaving(true);
    try {
      await api.setPosterFromFrame(mediaItemId, selectedTs, applyToSeries);
      onSaved();
      onClose();
    } finally {
      setSaving(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4">
      <div className="w-full max-w-3xl rounded-2xl bg-surface border border-white/10 shadow-2xl overflow-hidden">
        <div className="flex items-center justify-between px-6 py-4 border-b border-white/10">
          <div className="flex items-center gap-2">
            <Image className="h-5 w-5 text-indigo-400" />
            <h2 className="text-lg font-semibold text-white">Pick Poster Frame</h2>
          </div>
          <button onClick={onClose} className="rounded-lg p-1 text-slate-400 hover:bg-white/10 hover:text-white">
            <X className="h-5 w-5" />
          </button>
        </div>

        <div className="p-6 space-y-4">
          <div className="grid grid-cols-2 sm:grid-cols-4 gap-3">
            {presets.map((ts) => {
              const active = selectedTs === ts;
              return (
                <button
                  key={ts}
                  type="button"
                  onClick={() => setSelectedTs(ts)}
                  className={`relative aspect-video rounded-xl overflow-hidden border-2 transition-all ${
                    active ? 'border-indigo-400 scale-[1.03]' : 'border-white/10 hover:border-white/30'
                  }`}
                >
                  <img
                    src={api.framePreviewUrl(mediaItemId, ts)}
                    alt={`Frame at ${ts}s`}
                    loading="lazy"
                    className="h-full w-full object-cover"
                  />
                  <span className="absolute bottom-1 right-1 rounded bg-black/75 px-1.5 py-0.5 text-[10px] font-mono text-white">
                    {Math.floor(ts / 60)}:{String(ts % 60).padStart(2, '0')}
                  </span>
                  {active && (
                    <span className="absolute top-1.5 left-1.5 rounded-full bg-indigo-600 p-1 text-white">
                      <Check className="h-3 w-3" />
                    </span>
                  )}
                </button>
              );
            })}
          </div>

          <div className="flex flex-wrap items-center justify-between gap-4 pt-2">
            <label className="flex items-center gap-2 text-xs text-slate-300">
              <span>Custom timestamp (sec):</span>
              <input
                type="number"
                min={0}
                max={Math.floor(safeDur)}
                value={selectedTs}
                onChange={(e) => setSelectedTs(Number(e.target.value))}
                className="w-24 rounded-lg bg-obsidian border border-white/15 px-2.5 py-1 text-white"
              />
            </label>

            {hasSeries && (
              <label className="flex items-center gap-2 text-xs text-slate-200">
                <input
                  type="checkbox"
                  checked={applyToSeries}
                  onChange={(e) => setApplyToSeries(e.target.checked)}
                />
                Also set as TV Show cover
              </label>
            )}
          </div>
        </div>

        <div className="flex justify-end gap-2 px-6 py-4 bg-black/25 border-t border-white/10">
          <button onClick={onClose} className="rounded-lg px-4 py-2 text-sm text-slate-300 hover:bg-white/10">
            Cancel
          </button>
          <button
            disabled={saving}
            onClick={handleSave}
            className="rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 px-5 py-2 text-sm font-semibold text-white"
          >
            {saving ? 'Extracting Frame...' : 'Set as Poster'}
          </button>
        </div>
      </div>
    </div>
  );
};
