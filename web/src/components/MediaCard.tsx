import React, { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { Film, GitMerge, MoreVertical, Pencil, Play, Sparkles, Trash2 } from 'lucide-react';
import { formatDuration } from '../api';
import type { MediaItemSummaryDto, SeriesSummaryDto } from '../types';

export const MediaCard: React.FC<{ item: MediaItemSummaryDto; directPlay?: boolean }> = React.memo(({ item, directPlay = false }) => {
  const pct =
    item.progress && item.progress.durationSeconds > 0
      ? Math.min(100, (item.progress.positionSeconds / item.progress.durationSeconds) * 100)
      : 0;

  return (
    <Link
      to={directPlay ? `/play/${item.id}` : `/item/${item.id}`}
      style={{ contentVisibility: 'auto', containIntrinsicSize: '200px 340px' }}
      className="lumina-card-hover group relative flex flex-col rounded-xl bg-card/60 border border-white/5 overflow-hidden transition-all duration-200 hover:scale-[1.03] hover:border-indigo-400/50 hover:shadow-xl hover:shadow-indigo-950/50"
    >
      <div className="relative aspect-[2/3] w-full bg-surface overflow-hidden">
        {item.posterUrl ? (
          <img
            src={item.posterUrl}
            alt={item.title}
            loading="lazy"
            decoding="async"
            className="lumina-card-hover h-full w-full object-cover transition-transform duration-300 group-hover:scale-105"
          />
        ) : (
          <div className="flex h-full w-full items-center justify-center text-slate-600">
            <Film className="h-12 w-12" />
          </div>
        )}

        {/* Badges */}
        <div className="absolute top-2 left-2 flex flex-wrap gap-1">
          {item.hasUpscaledVersion && (
            <span className="inline-flex items-center gap-1 rounded-md bg-indigo-600/90 backdrop-blur px-2 py-0.5 text-[11px] font-semibold text-white shadow">
              <Sparkles className="h-3 w-3" />
              Upscaled
            </span>
          )}
          {item.maxHeight >= 2160 && (
            <span className="rounded-md bg-amber-500/90 px-1.5 py-0.5 text-[10px] font-bold text-black">
              4K
            </span>
          )}
        </div>

        {/* Hover play overlay */}
        <div className="absolute inset-0 bg-gradient-to-t from-black/80 via-black/20 to-transparent opacity-0 group-hover:opacity-100 transition-opacity flex items-center justify-center">
          <div className="rounded-full bg-indigo-500 p-3 text-white shadow-lg shadow-indigo-500/40">
            <Play className="h-5 w-5 fill-current" />
          </div>
        </div>

        {/* Watch progress bar */}
        {pct > 0 && (
          <div className="absolute bottom-0 left-0 right-0 h-1 bg-white/20">
            <div className="h-full bg-indigo-400" style={{ width: `${pct}%` }} />
          </div>
        )}
      </div>

      <div className="p-3">
        <h3 className="truncate text-sm font-semibold text-slate-100 group-hover:text-indigo-300">
          {item.seriesTitle ? `${item.seriesTitle}` : item.title}
        </h3>
        <div className="mt-0.5 flex items-center justify-between text-xs text-slate-400">
          <span className="truncate">
            {item.seriesTitle
              ? `S${item.seasonNumber ?? 1}E${item.episodeNumber ?? 1} · ${item.title}`
              : item.year || formatDuration(item.durationSeconds)}
          </span>
          {item.rating ? <span className="text-amber-400 font-medium">★ {item.rating}</span> : null}
        </div>
      </div>
    </Link>
  );
});

interface SeriesCardProps {
  series: SeriesSummaryDto;
  onRename?: (series: SeriesSummaryDto) => void;
  onMerge?: (series: SeriesSummaryDto) => void;
  onDelete?: (series: SeriesSummaryDto) => void;
}

export const SeriesCard: React.FC<SeriesCardProps> = React.memo(({ series, onRename, onMerge, onDelete }) => {
  const [menuOpen, setMenuOpen] = useState(false);
  const menuRef = useRef<HTMLDivElement | null>(null);
  const hasActions = Boolean(onRename || onMerge || onDelete);

  useEffect(() => {
    if (!menuOpen) return;
    const onDocClick = (e: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(e.target as Node)) setMenuOpen(false);
    };
    document.addEventListener('mousedown', onDocClick);
    return () => document.removeEventListener('mousedown', onDocClick);
  }, [menuOpen]);

  return (
    <div
      style={{ contentVisibility: 'auto', containIntrinsicSize: '200px 340px' }}
      className="group relative flex flex-col rounded-xl bg-card/60 border border-white/5 transition-all duration-200 hover:border-indigo-400/50 hover:shadow-xl hover:shadow-indigo-950/50"
    >
      <Link to={`/series/${series.id}`} className="lumina-card-hover relative aspect-[2/3] w-full bg-surface overflow-hidden rounded-t-xl block">
        {series.posterUrl ? (
          <img
            src={series.posterUrl}
            alt={series.title}
            loading="lazy"
            decoding="async"
            className="lumina-card-hover h-full w-full object-cover transition-transform duration-300 group-hover:scale-105"
          />
        ) : (
          <div className="flex h-full w-full items-center justify-center text-slate-600">
            <Film className="h-12 w-12" />
          </div>
        )}
        {series.hasUpscaledEpisodes && (
          <span className="absolute top-2 left-2 inline-flex items-center gap-1 rounded-md bg-indigo-600/90 backdrop-blur px-2 py-0.5 text-[11px] font-semibold text-white">
            <Sparkles className="h-3 w-3" />
            Upscaled
          </span>
        )}
      </Link>

      <div className="p-3 flex items-start justify-between gap-1.5">
        <Link to={`/series/${series.id}`} className="min-w-0 flex-1">
          <h3 className="truncate text-sm font-semibold text-slate-100 group-hover:text-indigo-300">
            {series.title}
          </h3>
          <div className="mt-0.5 flex items-center justify-between text-xs text-slate-400">
            <span>
              {series.seasonCount} {series.seasonCount === 1 ? 'Season' : 'Seasons'} · {series.episodeCount} eps
            </span>
            {series.rating ? <span className="text-amber-400 font-medium">★ {series.rating}</span> : null}
          </div>
        </Link>

        {hasActions && (
          <div className="relative shrink-0" ref={menuRef}>
            <button
              type="button"
              onClick={(e) => {
                e.preventDefault();
                e.stopPropagation();
                setMenuOpen((o) => !o);
              }}
              title="Manage group"
              className="rounded-lg p-1 text-slate-400 hover:bg-white/10 hover:text-white"
            >
              <MoreVertical className="h-4 w-4" />
            </button>

            {menuOpen && (
              <div className="absolute right-0 bottom-8 z-40 w-44 rounded-xl bg-surface border border-white/15 shadow-2xl py-1 text-xs">
                {onRename && (
                  <button
                    onClick={() => {
                      setMenuOpen(false);
                      onRename(series);
                    }}
                    className="w-full flex items-center gap-2 px-3 py-2 text-left text-slate-200 hover:bg-white/10"
                  >
                    <Pencil className="h-3.5 w-3.5 text-slate-400" /> Rename
                  </button>
                )}
                {onMerge && (
                  <button
                    onClick={() => {
                      setMenuOpen(false);
                      onMerge(series);
                    }}
                    className="w-full flex items-center gap-2 px-3 py-2 text-left text-slate-200 hover:bg-white/10"
                  >
                    <GitMerge className="h-3.5 w-3.5 text-indigo-400" /> Merge into…
                  </button>
                )}
                {onDelete && (
                  <button
                    onClick={() => {
                      setMenuOpen(false);
                      onDelete(series);
                    }}
                    className="w-full flex items-center gap-2 px-3 py-2 text-left text-red-300 hover:bg-red-500/15"
                  >
                    <Trash2 className="h-3.5 w-3.5" /> Remove Group
                  </button>
                )}
              </div>
            )}
          </div>
        )}
      </div>
    </div>
  );
});
