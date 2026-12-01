import React, { useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import {
  CheckSquare,
  FolderInput,
  GitMerge,
  Heart,
  ImagePlus,
  Info,
  LayoutGrid,
  List,
  MoreVertical,
  Pencil,
  Play,
  Sparkles,
  Trash2,
  X
} from 'lucide-react';
import { api, formatDuration, isOfflineError } from '../api';
import { ServerOfflineState } from '../components/ServerOfflineState';
import { UpscaleModal } from '../components/UpscaleModal';
import { useAuth } from '../context/AuthContext';
import { useEvents } from '../context/EventsContext';
import type { MediaItemSummaryDto, SeriesDetailDto, SeriesSummaryDto } from '../types';

export const SeriesDetailPage: React.FC = () => {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const { user } = useAuth();
  const { reconnectCount, offline: eventsOffline } = useEvents();

  const [series, setSeries] = useState<SeriesDetailDto | null>(null);
  const [offlineError, setOfflineError] = useState(false);
  const [allSeries, setAllSeries] = useState<SeriesSummaryDto[]>([]);
  const [activeSeason, setActiveSeason] = useState<number>(1);
  const [viewMode, setViewMode] = useState<'tiles' | 'list'>(() =>
    localStorage.getItem('lumina_episode_view') === 'list' ? 'list' : 'tiles'
  );
  const [tileMinWidth, setTileMinWidth] = useState<number>(() => {
    const saved = Number(localStorage.getItem('lumina_tile_min_width'));
    return saved >= 160 && saved <= 480 ? saved : 260;
  });
  const [containerWidthPct, setContainerWidthPct] = useState<number>(() => {
    const saved = Number(localStorage.getItem('lumina_series_width_pct'));
    return saved >= 40 && saved <= 100 ? saved : 100;
  });
  const containerOuterRef = useRef<HTMLDivElement | null>(null);

  const startResizeDrag = (e: React.MouseEvent) => {
    e.preventDefault();
    const outer = containerOuterRef.current;
    if (!outer) return;
    const outerRect = outer.getBoundingClientRect();

    const onMove = (ev: MouseEvent) => {
      const rel = ((ev.clientX - outerRect.left) / outerRect.width) * 100;
      const clamped = Math.round(Math.max(40, Math.min(100, rel)));
      setContainerWidthPct(clamped);
      localStorage.setItem('lumina_series_width_pct', String(clamped));
    };
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  // Header group management state
  const [menuOpen, setMenuOpen] = useState(false);
  const [renaming, setRenaming] = useState(false);
  const [newTitle, setNewTitle] = useState('');
  const [showMerge, setShowMerge] = useState(false);
  const [mergeTargetId, setMergeTargetId] = useState('');

  // Upscale modal (either whole season, single episode, or bulk selected)
  const [showUpscaleSeason, setShowUpscaleSeason] = useState(false);
  const [upscaleEp, setUpscaleEp] = useState<MediaItemSummaryDto | null>(null);
  const [showUpscaleSelected, setShowUpscaleSelected] = useState(false);

  // Favorites, cover art upload, & multi-select bulk mode
  const [isFav, setIsFav] = useState(false);
  const [selectMode, setSelectMode] = useState(false);
  const [selectedIds, setSelectedIds] = useState<string[]>([]);
  const [bulkMoveTarget, setBulkMoveTarget] = useState('');
  const coverInputRef = useRef<HTMLInputElement | null>(null);

  // Per-episode 3-dot dropdown + Move/Edit modal
  const [openEpMenuId, setOpenEpMenuId] = useState<string | null>(null);
  const [editingEp, setEditingEp] = useState<MediaItemSummaryDto | null>(null);
  const [epTitle, setEpTitle] = useState('');
  const [epSeason, setEpSeason] = useState(1);
  const [epNumber, setEpNumber] = useState(1);
  const [moveMode, setMoveMode] = useState<'existing' | 'new'>('existing');
  const [moveTargetSeriesId, setMoveTargetSeriesId] = useState('');
  const [moveNewSeriesTitle, setMoveNewSeriesTitle] = useState('');

  const [toast, setToast] = useState<string | null>(null);
  const menuRef = useRef<HTMLDivElement | null>(null);

  const load = () => {
    if (!id) return;
    api
      .getSeriesDetail(id)
      .then((data) => {
        setSeries(data);
        setOfflineError(false);
        setNewTitle(data.title);
        if (data.seasons.length > 0 && !data.seasons.some((s) => s.seasonNumber === activeSeason)) {
          setActiveSeason(data.seasons[0].seasonNumber);
        }
      })
      .catch((err) => {
        if (isOfflineError(err)) setOfflineError(true);
      });
    api.getSeries().then((list) => setAllSeries(list)).catch(() => {});
    api.getFavorites().then((f) => setIsFav(f.seriesIds.includes(id))).catch(() => {});
  };

  const toggleSelectId = (epId: string) => {
    setSelectedIds((prev) => (prev.includes(epId) ? prev.filter((x) => x !== epId) : [...prev, epId]));
  };

  useEffect(load, [id, reconnectCount]);

  useEffect(() => {
    if (!menuOpen && !openEpMenuId) return;
    const onDocClick = (e: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(e.target as Node)) setMenuOpen(false);
      if (!(e.target as HTMLElement).closest('[data-ep-menu]')) setOpenEpMenuId(null);
    };
    document.addEventListener('mousedown', onDocClick);
    return () => document.removeEventListener('mousedown', onDocClick);
  }, [menuOpen, openEpMenuId]);

  if (!series && (offlineError || eventsOffline)) return <ServerOfflineState onRetry={load} />;
  if (!series) return <div className="p-8 text-slate-400">Loading series...</div>;

  const otherSeries = allSeries.filter((s) => s.id !== id);
  const currentSeason = series.seasons.find((s) => s.seasonNumber === activeSeason) || series.seasons[0];

  const openEditEpModal = (ep: MediaItemSummaryDto) => {
    setOpenEpMenuId(null);
    setEditingEp(ep);
    setEpTitle(ep.title);
    setEpSeason(ep.seasonNumber ?? 1);
    setEpNumber(ep.episodeNumber ?? 1);
    setMoveMode('existing');
    setMoveTargetSeriesId(series.id);
    setMoveNewSeriesTitle('');
  };

  const handleSaveEpisodeEdit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!editingEp) return;
    await api.updateItem(editingEp.id, {
      title: epTitle.trim() || editingEp.title,
      seasonNumber: epSeason,
      episodeNumber: epNumber,
      ...(moveMode === 'new' && moveNewSeriesTitle.trim()
        ? { newSeriesTitle: moveNewSeriesTitle.trim() }
        : { seriesId: moveTargetSeriesId || series.id })
    });
    setEditingEp(null);
    setToast('Episode updated!');
    load();
  };

  const handleRename = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!id || !newTitle.trim()) return;
    await api.updateSeries(id, { title: newTitle.trim() });
    setRenaming(false);
    setToast('Group renamed!');
    load();
  };

  const handleMerge = async () => {
    if (!id || !mergeTargetId) return;
    await api.mergeSeries(id, mergeTargetId);
    navigate(`/series/${mergeTargetId}`, { replace: true });
  };

  const handleDeleteGroup = async () => {
    if (!id) return;
    await api.deleteSeries(id);
    navigate('/library/shows', { replace: true });
  };

  const renderEpisodeMenu = (ep: MediaItemSummaryDto, alignTop = false) => (
    <div className="relative shrink-0" data-ep-menu>
      <button
        type="button"
        onClick={(e) => {
          e.preventDefault();
          e.stopPropagation();
          setOpenEpMenuId((cur) => (cur === ep.id ? null : ep.id));
        }}
        title="Episode options"
        className="rounded-lg p-1.5 text-slate-400 hover:bg-white/10 hover:text-white"
      >
        <MoreVertical className="h-4 w-4" />
      </button>

      {openEpMenuId === ep.id && (
        <div
          className={`absolute right-0 ${
            alignTop ? 'bottom-9' : 'top-9'
          } z-40 w-48 rounded-xl bg-surface border border-white/15 shadow-2xl py-1 text-xs`}
        >
          <Link
            to={`/item/${ep.id}`}
            onClick={() => setOpenEpMenuId(null)}
            className="w-full flex items-center gap-2 px-3 py-2 text-left text-slate-200 hover:bg-white/10"
          >
            <Info className="h-3.5 w-3.5 text-slate-400" /> Details & Versions
          </Link>
          <button
            onClick={() => {
              setOpenEpMenuId(null);
              setUpscaleEp(ep);
            }}
            className="w-full flex items-center gap-2 px-3 py-2 text-left text-fuchsia-200 hover:bg-white/10"
          >
            <Sparkles className="h-3.5 w-3.5 text-fuchsia-400" /> Upscale Episode
          </button>
          {user?.isAdmin && (
            <button
              onClick={() => openEditEpModal(ep)}
              className="w-full flex items-center gap-2 px-3 py-2 text-left text-slate-200 hover:bg-white/10"
            >
              <FolderInput className="h-3.5 w-3.5 text-indigo-400" /> Edit / Move Group…
            </button>
          )}
        </div>
      )}
    </div>
  );

  return (
    <div className="pb-16">
      <div className="relative h-64 w-full overflow-hidden">
        {series.backdropUrl && (
          <img src={series.backdropUrl} alt={series.title} className="h-full w-full object-cover opacity-40" />
        )}
        <div className="absolute inset-0 bg-gradient-to-t from-obsidian via-obsidian/70 to-transparent" />

        <div className="absolute top-5 right-6 z-20 flex items-center gap-2" ref={menuRef}>
          <button
            onClick={async () => {
              const res = await api.toggleFavorite({ seriesId: series.id });
              setIsFav(res.isFavorite);
            }}
            title="Favorite series"
            className={`rounded-xl backdrop-blur border p-2 transition-colors ${
              isFav
                ? 'bg-rose-500/25 border-rose-400/50 text-rose-300'
                : 'bg-black/50 hover:bg-black/75 border-white/10 text-slate-200 hover:text-white'
            }`}
          >
            <Heart className={`h-4 w-4 ${isFav ? 'fill-current' : ''}`} />
          </button>

          {user?.isAdmin && (
            <>
              <input
                ref={coverInputRef}
                type="file"
                accept="image/*"
                className="hidden"
                onChange={async (e) => {
                  const file = e.target.files?.[0];
                  if (!file || !id) return;
                  await api.uploadSeriesPoster(id, file);
                  setToast('Custom cover artwork uploaded!');
                  load();
                }}
              />
              <button
                onClick={() => setMenuOpen((o) => !o)}
                title="Manage group"
                className="rounded-xl bg-black/50 hover:bg-black/75 backdrop-blur border border-white/10 p-2 text-slate-200 hover:text-white"
              >
                <MoreVertical className="h-4 w-4" />
              </button>
              {menuOpen && (
                <div className="absolute right-0 top-11 w-48 rounded-xl bg-surface border border-white/15 shadow-2xl py-1 text-xs">
                  <button
                    onClick={() => {
                      setMenuOpen(false);
                      setRenaming(true);
                    }}
                    className="w-full flex items-center gap-2 px-3 py-2 text-left text-slate-200 hover:bg-white/10"
                  >
                    <Pencil className="h-3.5 w-3.5 text-slate-400" /> Rename Group
                  </button>
                  <button
                    onClick={() => {
                      setMenuOpen(false);
                      coverInputRef.current?.click();
                    }}
                    className="w-full flex items-center gap-2 px-3 py-2 text-left text-slate-200 hover:bg-white/10"
                  >
                    <ImagePlus className="h-3.5 w-3.5 text-emerald-400" /> Upload Cover Art
                  </button>
                  {otherSeries.length > 0 && (
                    <button
                      onClick={() => {
                        setMenuOpen(false);
                        setShowMerge(true);
                      }}
                      className="w-full flex items-center gap-2 px-3 py-2 text-left text-slate-200 hover:bg-white/10"
                    >
                      <GitMerge className="h-3.5 w-3.5 text-indigo-400" /> Merge into…
                    </button>
                  )}
                  <button
                    onClick={() => {
                      setMenuOpen(false);
                      handleDeleteGroup();
                    }}
                    className="w-full flex items-center gap-2 px-3 py-2 text-left text-red-300 hover:bg-red-500/15"
                  >
                    <Trash2 className="h-3.5 w-3.5" /> Remove Group
                  </button>
                </div>
              )}
            </>
          )}
        </div>

        <div className="absolute bottom-6 left-8 right-8 max-w-5xl">
          {renaming ? (
            <form onSubmit={handleRename} className="flex items-center gap-2 max-w-lg">
              <input
                value={newTitle}
                onChange={(e) => setNewTitle(e.target.value)}
                autoFocus
                className="flex-1 rounded-xl bg-obsidian/90 border border-indigo-400 px-3.5 py-2 text-lg font-bold text-white"
              />
              <button type="submit" className="rounded-xl bg-indigo-600 px-4 py-2 text-xs font-semibold text-white">
                Save
              </button>
              <button
                type="button"
                onClick={() => setRenaming(false)}
                className="rounded-xl bg-white/10 px-3 py-2 text-xs text-slate-200"
              >
                Cancel
              </button>
            </form>
          ) : (
            <h1 className="text-3xl md:text-4xl font-extrabold text-white">{series.title}</h1>
          )}
          {series.overview && <p className="mt-2 line-clamp-2 text-sm text-slate-300 max-w-2xl">{series.overview}</p>}
        </div>
      </div>

      <div ref={containerOuterRef} className="px-6 md:px-8 mt-6 w-full">
        <div className="relative flex" style={{ width: `${containerWidthPct}%` }}>
          <div className="flex-1 min-w-0 space-y-6 pr-3">
        {toast && (
          <div className="rounded-xl bg-indigo-500/20 border border-indigo-400/40 px-4 py-3 text-sm text-indigo-200 flex justify-between">
            <span>{toast}</span>
            <Link to="/upscale" className="font-semibold underline">
              View Queue
            </Link>
          </div>
        )}

        <div className="flex flex-wrap items-center justify-between gap-4">
          <div className="flex flex-wrap gap-2">
            {series.seasons.map((s) => (
              <button
                key={s.seasonNumber}
                onClick={() => setActiveSeason(s.seasonNumber)}
                className={`rounded-xl px-4 py-2 text-sm font-semibold transition-colors ${
                  s.seasonNumber === activeSeason
                    ? 'bg-indigo-600 text-white'
                    : 'bg-surface border border-white/10 text-slate-300 hover:border-white/25'
                }`}
              >
                Season {s.seasonNumber}
              </button>
            ))}
          </div>

          {series.seasons.length > 0 && (
            <div className="flex flex-wrap items-center gap-2.5">
              {viewMode === 'tiles' && (
                <label className="hidden sm:inline-flex items-center gap-2 rounded-xl bg-surface border border-white/10 px-3 py-1.5 text-xs text-slate-300">
                  <span>Size</span>
                  <input
                    type="range"
                    min={180}
                    max={440}
                    step={10}
                    value={tileMinWidth}
                    onChange={(e) => {
                      const v = Number(e.target.value);
                      setTileMinWidth(v);
                      localStorage.setItem('lumina_tile_min_width', String(v));
                    }}
                    className="w-20 accent-indigo-500 cursor-pointer"
                  />
                </label>
              )}

              <div className="inline-flex rounded-xl bg-surface border border-white/10 p-0.5">
                <button
                  onClick={() => {
                    setViewMode('tiles');
                    localStorage.setItem('lumina_episode_view', 'tiles');
                  }}
                  title="Tiles view"
                  className={`inline-flex items-center gap-1.5 rounded-lg px-2.5 py-1.5 text-xs font-medium transition-colors ${
                    viewMode === 'tiles' ? 'bg-indigo-600 text-white' : 'text-slate-400 hover:text-white'
                  }`}
                >
                  <LayoutGrid className="h-3.5 w-3.5" /> Tiles
                </button>
                <button
                  onClick={() => {
                    setViewMode('list');
                    localStorage.setItem('lumina_episode_view', 'list');
                  }}
                  title="List view"
                  className={`inline-flex items-center gap-1.5 rounded-lg px-2.5 py-1.5 text-xs font-medium transition-colors ${
                    viewMode === 'list' ? 'bg-indigo-600 text-white' : 'text-slate-400 hover:text-white'
                  }`}
                >
                  <List className="h-3.5 w-3.5" /> List
                </button>
              </div>

              {user?.isAdmin && (
                <button
                  onClick={() => {
                    setSelectMode((s) => !s);
                    setSelectedIds([]);
                  }}
                  className={`inline-flex items-center gap-1.5 rounded-xl px-3 py-2 text-xs font-semibold border transition-colors ${
                    selectMode
                      ? 'bg-indigo-600 border-indigo-400 text-white'
                      : 'bg-surface border-white/10 text-slate-300 hover:text-white'
                  }`}
                >
                  <CheckSquare className="h-3.5 w-3.5" /> {selectMode ? `Selected (${selectedIds.length})` : 'Select'}
                </button>
              )}

              <button
                onClick={() => setShowUpscaleSeason(true)}
                className="inline-flex items-center gap-2 rounded-xl bg-fuchsia-600/20 hover:bg-fuchsia-600/30 border border-fuchsia-500/40 px-4 py-2 text-xs font-semibold text-fuchsia-200"
              >
                <Sparkles className="h-4 w-4" /> Batch Upscale Season {activeSeason}
              </button>
            </div>
          )}
        </div>

        {series.seasons.length === 0 ? (
          <div className="rounded-2xl bg-surface/60 border border-white/5 p-8 text-center text-sm text-slate-400">
            This group has no episodes. Open the <span className="text-white font-semibold">⋮</span> menu at top-right to remove it.
          </div>
        ) : viewMode === 'tiles' ? (
          <div
            className="grid gap-4"
            style={{ gridTemplateColumns: `repeat(auto-fill, minmax(${tileMinWidth}px, 1fr))` }}
          >
            {currentSeason?.episodes.map((ep) => {
              const pct =
                ep.progress && ep.progress.durationSeconds > 0
                  ? Math.min(100, (ep.progress.positionSeconds / ep.progress.durationSeconds) * 100)
                  : 0;
              return (
                <div
                  key={ep.id}
                  className="group relative flex flex-col rounded-xl bg-surface/85 border border-white/5 hover:border-indigo-400/50 transition-all hover:shadow-xl hover:shadow-indigo-950/40"
                >
                  <Link to={`/play/${ep.id}`} className="relative aspect-video w-full bg-card overflow-hidden rounded-t-xl">
                    {ep.posterUrl && (
                      <img
                        src={ep.posterUrl}
                        alt={ep.title}
                        loading="lazy"
                        className="h-full w-full object-cover transition-transform duration-300 group-hover:scale-105"
                      />
                    )}
                    <div className="absolute top-2 left-2 flex items-center gap-1.5">
                      {selectMode && (
                        <input
                          type="checkbox"
                          checked={selectedIds.includes(ep.id)}
                          onClick={(e) => e.stopPropagation()}
                          onChange={() => toggleSelectId(ep.id)}
                          className="h-4 w-4 accent-indigo-500 cursor-pointer"
                        />
                      )}
                      <span className="rounded-md bg-black/75 backdrop-blur px-2 py-0.5 text-[11px] font-bold text-indigo-300">
                        E{ep.episodeNumber}
                      </span>
                      {ep.hasUpscaledVersion && (
                        <span className="inline-flex items-center gap-1 rounded-md bg-indigo-600/90 px-2 py-0.5 text-[10px] font-semibold text-white">
                          <Sparkles className="h-3 w-3" /> Upscaled
                        </span>
                      )}
                    </div>
                    <div className="absolute inset-0 bg-black/45 opacity-0 group-hover:opacity-100 transition-opacity flex items-center justify-center">
                      <div className="rounded-full bg-indigo-600 p-3 text-white shadow-lg">
                        <Play className="h-5 w-5 fill-current" />
                      </div>
                    </div>
                    {pct > 0 && (
                      <div className="absolute bottom-0 left-0 right-0 h-1 bg-white/20">
                        <div className="h-full bg-indigo-400" style={{ width: `${pct}%` }} />
                      </div>
                    )}
                  </Link>

                  <div className="p-3 flex items-center justify-between gap-1.5">
                    <div className="min-w-0 flex-1">
                      <Link
                        to={`/item/${ep.id}`}
                        className="block truncate text-sm font-semibold text-white hover:text-indigo-300"
                      >
                        {ep.title}
                      </Link>
                      <div className="text-xs text-slate-400 mt-0.5">{formatDuration(ep.durationSeconds)}</div>
                    </div>
                    {renderEpisodeMenu(ep, true)}
                  </div>
                </div>
              );
            })}
          </div>
        ) : (
          <div className="space-y-3">
            {currentSeason?.episodes.map((ep) => (
              <div
                key={ep.id}
                className="flex flex-col sm:flex-row items-start sm:items-center gap-4 rounded-xl bg-surface/80 border border-white/5 p-3 hover:border-indigo-400/40 transition-colors"
              >
                <Link
                  to={`/play/${ep.id}`}
                  className="relative w-full sm:w-44 aspect-video rounded-lg overflow-hidden bg-card shrink-0 group"
                >
                  {ep.posterUrl && <img src={ep.posterUrl} alt={ep.title} className="h-full w-full object-cover" />}
                  <div className="absolute inset-0 bg-black/40 opacity-0 group-hover:opacity-100 flex items-center justify-center transition-opacity">
                    <Play className="h-8 w-8 text-white fill-current" />
                  </div>
                </Link>

                <div className="flex-1 min-w-0">
                  <div className="flex items-center gap-2">
                    <span className="text-xs font-bold text-indigo-400">E{ep.episodeNumber}</span>
                    <Link to={`/item/${ep.id}`} className="truncate font-semibold text-white hover:text-indigo-300">
                      {ep.title}
                    </Link>
                    {ep.hasUpscaledVersion && (
                      <span className="inline-flex items-center gap-1 rounded-full bg-indigo-500/20 px-2 py-0.5 text-[10px] font-semibold text-indigo-300">
                        <Sparkles className="h-3 w-3" /> Upscaled
                      </span>
                    )}
                  </div>
                  <div className="mt-1 text-xs text-slate-400">{formatDuration(ep.durationSeconds)}</div>
                </div>

                <div className="flex items-center gap-2">
                  <Link
                    to={`/play/${ep.id}`}
                    className="rounded-lg bg-indigo-600 hover:bg-indigo-500 px-3.5 py-2 text-xs font-semibold text-white"
                  >
                    Play
                  </Link>
                  {renderEpisodeMenu(ep, false)}
                </div>
              </div>
            ))}
          </div>
        )}
          </div>

          {/* Draggable right-edge resize handle (clean sticky pill only) */}
          <div
            onMouseDown={startResizeDrag}
            onDoubleClick={() => {
              setContainerWidthPct(100);
              localStorage.setItem('lumina_series_width_pct', '100');
            }}
            title="Drag left/right to resize width (double-click to reset to 100%)"
            className="hidden md:flex w-4 shrink-0 self-stretch cursor-ew-resize justify-center group select-none"
          >
            <div className="sticky top-1/2 -translate-y-1/2 h-16 w-1.5 rounded-full bg-white/20 group-hover:bg-indigo-400 transition-colors" />
          </div>
        </div>
      </div>

      {/* Edit / Move Single Video to Different Group Modal */}
      {editingEp && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4">
          <form
            onSubmit={handleSaveEpisodeEdit}
            className="w-full max-w-md rounded-2xl bg-surface border border-white/10 p-6 space-y-4 shadow-2xl"
          >
            <div className="flex items-center justify-between">
              <h3 className="font-semibold text-white">Edit / Move Video</h3>
              <button type="button" onClick={() => setEditingEp(null)} className="text-slate-400 hover:text-white">
                <X className="h-4 w-4" />
              </button>
            </div>

            <div>
              <label className="block text-xs text-slate-400 mb-1">Episode Title</label>
              <input
                value={epTitle}
                onChange={(e) => setEpTitle(e.target.value)}
                className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-sm text-white"
              />
            </div>

            <div className="grid grid-cols-2 gap-3">
              <div>
                <label className="block text-xs text-slate-400 mb-1">Season #</label>
                <input
                  type="number"
                  min={1}
                  value={epSeason}
                  onChange={(e) => setEpSeason(Number(e.target.value))}
                  className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-sm text-white"
                />
              </div>
              <div>
                <label className="block text-xs text-slate-400 mb-1">Episode #</label>
                <input
                  type="number"
                  min={1}
                  value={epNumber}
                  onChange={(e) => setEpNumber(Number(e.target.value))}
                  className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-sm text-white"
                />
              </div>
            </div>

            <div className="space-y-2 pt-2 border-t border-white/10">
              <div className="flex items-center justify-between">
                <label className="text-xs font-medium text-slate-300">Group / Series</label>
                <div className="flex gap-2 text-[11px]">
                  <button
                    type="button"
                    onClick={() => setMoveMode('existing')}
                    className={moveMode === 'existing' ? 'text-indigo-300 font-semibold' : 'text-slate-400'}
                  >
                    Existing Group
                  </button>
                  <span className="text-slate-600">·</span>
                  <button
                    type="button"
                    onClick={() => setMoveMode('new')}
                    className={moveMode === 'new' ? 'text-indigo-300 font-semibold' : 'text-slate-400'}
                  >
                    New Group
                  </button>
                </div>
              </div>

              {moveMode === 'existing' ? (
                <select
                  value={moveTargetSeriesId}
                  onChange={(e) => setMoveTargetSeriesId(e.target.value)}
                  className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-sm text-white"
                >
                  {allSeries.map((s) => (
                    <option key={s.id} value={s.id}>
                      {s.title} ({s.episodeCount} eps)
                    </option>
                  ))}
                  <option value="00000000-0000-0000-0000-000000000000">— Remove from group (Standalone) —</option>
                </select>
              ) : (
                <input
                  value={moveNewSeriesTitle}
                  onChange={(e) => setMoveNewSeriesTitle(e.target.value)}
                  placeholder="Enter new group name..."
                  className="w-full rounded-xl bg-obsidian border border-white/15 px-3 py-2 text-sm text-white"
                />
              )}
            </div>

            <div className="flex justify-end gap-2 pt-2">
              <button
                type="button"
                onClick={() => setEditingEp(null)}
                className="rounded-lg px-4 py-2 text-xs text-slate-300 hover:bg-white/10"
              >
                Cancel
              </button>
              <button
                type="submit"
                className="rounded-lg bg-indigo-600 hover:bg-indigo-500 px-4 py-2 text-xs font-semibold text-white"
              >
                Save Changes
              </button>
            </div>
          </form>
        </div>
      )}

      {showMerge && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4">
          <div className="w-full max-w-md rounded-2xl bg-surface border border-white/10 p-6 space-y-4 shadow-2xl">
            <div className="flex items-center justify-between">
              <h3 className="font-semibold text-white">Merge "{series.title}"</h3>
              <button onClick={() => setShowMerge(false)} className="text-slate-400 hover:text-white">
                <X className="h-4 w-4" />
              </button>
            </div>
            <select
              value={mergeTargetId}
              onChange={(e) => setMergeTargetId(e.target.value)}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3.5 py-2.5 text-sm text-white"
            >
              <option value="">Select destination group...</option>
              {otherSeries.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.title} ({s.episodeCount} eps)
                </option>
              ))}
            </select>
            <div className="flex justify-end gap-2">
              <button onClick={() => setShowMerge(false)} className="rounded-lg px-4 py-2 text-xs text-slate-300 hover:bg-white/10">
                Cancel
              </button>
              <button
                disabled={!mergeTargetId}
                onClick={handleMerge}
                className="rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-40 px-4 py-2 text-xs font-semibold text-white"
              >
                Merge Groups
              </button>
            </div>
          </div>
        </div>
      )}

      {showUpscaleSeason && (
        <UpscaleModal
          title={`${series.title} — Season ${activeSeason}`}
          seriesId={series.id}
          seasonNumber={activeSeason}
          sources={
            currentSeason?.episodes.map((e) => ({
              durationSeconds: e.durationSeconds,
              height: e.maxHeight
            })) ?? []
          }
          onClose={() => setShowUpscaleSeason(false)}
          onQueued={(msg) => setToast(msg)}
        />
      )}

      {upscaleEp && (
        <UpscaleModal
          title={upscaleEp.title}
          mediaItemId={upscaleEp.id}
          onClose={() => setUpscaleEp(null)}
          onQueued={(msg) => setToast(msg)}
        />
      )}

      {showUpscaleSelected && selectedIds.length > 0 && (
        <UpscaleModal
          title={`${selectedIds.length} Selected Episode(s)`}
          mediaItemIds={selectedIds}
          sources={series.seasons
            .flatMap((s) => s.episodes)
            .filter((e) => selectedIds.includes(e.id))
            .map((e) => ({
              durationSeconds: e.durationSeconds,
              height: e.maxHeight
            }))}
          onClose={() => setShowUpscaleSelected(false)}
          onQueued={(msg) => {
            setToast(msg);
            setSelectMode(false);
            setSelectedIds([]);
          }}
        />
      )}

      {/* Floating Multi-Select Bulk Action Bar */}
      {selectMode && selectedIds.length > 0 && (
        <div className="fixed bottom-5 left-1/2 -translate-x-1/2 z-40 flex flex-wrap items-center gap-2 rounded-2xl bg-surface/95 backdrop-blur-xl border border-indigo-400/40 px-4 py-3 shadow-2xl text-xs">
          <span className="font-semibold text-indigo-300 mr-1">{selectedIds.length} selected</span>
          <button
            onClick={async () => {
              await api.bulkMediaAction({ mediaItemIds: selectedIds, action: 'mark-watched' });
              setSelectMode(false);
              setSelectedIds([]);
              setToast('Marked selected as watched');
              load();
            }}
            className="rounded-lg bg-white/10 hover:bg-white/20 px-3 py-1.5 font-semibold text-white"
          >
            Mark Watched
          </button>
          <button
            onClick={() => setShowUpscaleSelected(true)}
            className="inline-flex items-center gap-1 rounded-lg bg-fuchsia-600/30 hover:bg-fuchsia-600/45 border border-fuchsia-400/40 px-3 py-1.5 font-semibold text-fuchsia-200"
          >
            <Sparkles className="h-3.5 w-3.5" /> Upscale
          </button>
          {otherSeries.length > 0 && (
            <div className="flex items-center gap-1">
              <select
                value={bulkMoveTarget}
                onChange={(e) => setBulkMoveTarget(e.target.value)}
                className="rounded-lg bg-obsidian border border-white/15 px-2.5 py-1.5 text-white max-w-[160px]"
              >
                <option value="">Move to group...</option>
                {otherSeries.map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.title}
                  </option>
                ))}
              </select>
              <button
                disabled={!bulkMoveTarget}
                onClick={async () => {
                  await api.bulkMediaAction({ mediaItemIds: selectedIds, action: 'move', targetSeriesId: bulkMoveTarget });
                  setSelectMode(false);
                  setSelectedIds([]);
                  setBulkMoveTarget('');
                  setToast('Moved selected episodes!');
                  load();
                }}
                className="rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-40 px-3 py-1.5 font-semibold text-white"
              >
                Move
              </button>
            </div>
          )}
          <button
            onClick={() => {
              setSelectMode(false);
              setSelectedIds([]);
            }}
            className="rounded-lg p-1.5 text-slate-400 hover:text-white"
          >
            <X className="h-4 w-4" />
          </button>
        </div>
      )}
    </div>
  );
};
