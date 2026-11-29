import React, { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Bookmark, Film, Search, Settings, Shuffle, Sparkles, Tv } from 'lucide-react';
import { api } from '../api';
import type { MediaItemSummaryDto, SeriesSummaryDto } from '../types';

export const CommandPalette: React.FC<{ open: boolean; onClose: () => void }> = ({ open, onClose }) => {
  const navigate = useNavigate();
  const [q, setQ] = useState('');
  const [series, setSeries] = useState<SeriesSummaryDto[]>([]);
  const [items, setItems] = useState<MediaItemSummaryDto[]>([]);

  useEffect(() => {
    if (!open) {
      setQ('');
      setSeries([]);
      setItems([]);
      return;
    }
    const trimmed = q.trim();
    if (!trimmed) {
      setSeries([]);
      setItems([]);
      return;
    }
    const t = window.setTimeout(async () => {
      const [s, m] = await Promise.all([api.getSeries({ search: trimmed }), api.getItems({ search: trimmed })]);
      setSeries(s.slice(0, 4));
      setItems(m.slice(0, 6));
    }, 120);
    return () => window.clearTimeout(t);
  }, [q, open]);

  if (!open) return null;

  const go = (path: string) => {
    onClose();
    navigate(path);
  };

  const handleSurprise = async () => {
    try {
      const picked = await api.surpriseMe();
      go(`/play/${picked.id}`);
    } catch {
      onClose();
    }
  };

  return (
    <div
      onClick={onClose}
      className="fixed inset-0 z-50 flex items-start justify-center bg-black/70 backdrop-blur-sm pt-24 px-4"
    >
      <div
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-xl rounded-2xl bg-surface border border-white/15 shadow-2xl overflow-hidden"
      >
        <div className="flex items-center gap-3 px-4 py-3.5 border-b border-white/10">
          <Search className="h-4 w-4 text-indigo-400" />
          <input
            autoFocus
            value={q}
            onChange={(e) => setQ(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Escape') onClose();
              if (e.key === 'Enter' && q.trim()) go(`/search?q=${encodeURIComponent(q.trim())}`);
            }}
            placeholder="Jump to movie, show, episode, or command..."
            className="flex-1 bg-transparent text-sm text-white placeholder-slate-500 focus:outline-none"
          />
          <kbd className="rounded bg-white/10 px-1.5 py-0.5 text-[10px] text-slate-400">ESC</kbd>
        </div>

        <div className="max-h-96 overflow-y-auto p-2 space-y-1">
          {!q.trim() ? (
            <>
              <div className="px-2.5 py-1 text-[10px] font-semibold uppercase tracking-wider text-slate-500">
                Quick Actions
              </div>
              <button
                onClick={handleSurprise}
                className="w-full flex items-center gap-3 rounded-xl px-3 py-2.5 text-sm text-slate-200 hover:bg-white/10"
              >
                <Shuffle className="h-4 w-4 text-fuchsia-400" /> Surprise Me (Play random unwatched)
              </button>
              <button
                onClick={() => go('/collections')}
                className="w-full flex items-center gap-3 rounded-xl px-3 py-2.5 text-sm text-slate-200 hover:bg-white/10"
              >
                <Bookmark className="h-4 w-4 text-amber-400" /> Favorites & Collections
              </button>
              <button
                onClick={() => go('/upscale')}
                className="w-full flex items-center gap-3 rounded-xl px-3 py-2.5 text-sm text-slate-200 hover:bg-white/10"
              >
                <Sparkles className="h-4 w-4 text-indigo-400" /> Upscale Studio & GPU Queue
              </button>
              <button
                onClick={() => go('/settings')}
                className="w-full flex items-center gap-3 rounded-xl px-3 py-2.5 text-sm text-slate-200 hover:bg-white/10"
              >
                <Settings className="h-4 w-4 text-slate-400" /> Settings, LAN & Stats
              </button>
            </>
          ) : (
            <>
              {series.map((s) => (
                <button
                  key={s.id}
                  onClick={() => go(`/series/${s.id}`)}
                  className="w-full flex items-center gap-3 rounded-xl px-3 py-2 text-left hover:bg-white/10"
                >
                  <Tv className="h-4 w-4 text-indigo-400 shrink-0" />
                  <span className="truncate text-sm font-medium text-white flex-1">{s.title}</span>
                  <span className="text-xs text-slate-400">{s.episodeCount} eps</span>
                </button>
              ))}
              {items.map((m) => (
                <button
                  key={m.id}
                  onClick={() => go(`/item/${m.id}`)}
                  className="w-full flex items-center gap-3 rounded-xl px-3 py-2 text-left hover:bg-white/10"
                >
                  <Film className="h-4 w-4 text-slate-400 shrink-0" />
                  <span className="truncate text-sm text-slate-200 flex-1">{m.title}</span>
                  <span className="text-xs text-slate-500">
                    {m.seriesTitle ? `${m.seriesTitle} E${m.episodeNumber}` : m.year || ''}
                  </span>
                </button>
              ))}
              {series.length === 0 && items.length === 0 && (
                <div className="py-8 text-center text-xs text-slate-500">No matches for "{q}"</div>
              )}
            </>
          )}
        </div>
      </div>
    </div>
  );
};
