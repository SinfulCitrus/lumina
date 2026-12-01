import React, { useEffect, useRef, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import {
  ArrowDown,
  ArrowUp,
  Eye,
  EyeOff,
  FolderPlus,
  Info,
  Play,
  RefreshCw,
  Shuffle,
  SlidersHorizontal,
  Sparkles,
  X
} from 'lucide-react';
import { api, formatDuration, isOfflineError } from '../api';
import { MediaCard, SeriesCard } from '../components/MediaCard';
import { QuickAddLibraryModal } from '../components/QuickAddLibraryModal';
import { ServerOfflineState } from '../components/ServerOfflineState';
import { useAuth } from '../context/AuthContext';
import { useEvents } from '../context/EventsContext';
import type { CollectionDetailDto, HomeFeedDto } from '../types';

type SectionKey = 'continueWatching' | 'nextUp' | 'recentlyAddedSeries' | 'recentlyAddedMovies';

interface HomeLayoutConfig {
  showHero: boolean;
  order: SectionKey[];
  hidden: SectionKey[];
}

const DEFAULT_LAYOUT: HomeLayoutConfig = {
  showHero: true,
  order: ['continueWatching', 'nextUp', 'recentlyAddedSeries', 'recentlyAddedMovies'],
  hidden: []
};

const SECTION_LABELS: Record<SectionKey, string> = {
  continueWatching: 'Continue Watching',
  nextUp: 'Next Up',
  recentlyAddedSeries: 'TV Shows',
  recentlyAddedMovies: 'Recently Added Movies'
};

const LAYOUT_KEY = 'lumina_home_layout_v1';

function loadLayout(): HomeLayoutConfig {
  try {
    const raw = localStorage.getItem(LAYOUT_KEY);
    if (!raw) return DEFAULT_LAYOUT;
    const parsed = JSON.parse(raw) as Partial<HomeLayoutConfig>;
    const validOrder = (parsed.order ?? DEFAULT_LAYOUT.order).filter((k): k is SectionKey => k in SECTION_LABELS);
    for (const k of DEFAULT_LAYOUT.order) {
      if (!validOrder.includes(k)) validOrder.push(k);
    }
    return {
      showHero: parsed.showHero ?? true,
      order: validOrder,
      hidden: (parsed.hidden ?? []).filter((k): k is SectionKey => k in SECTION_LABELS)
    };
  } catch {
    return DEFAULT_LAYOUT;
  }
}

export const HomePage: React.FC = () => {
  const { user } = useAuth();
  const navigate = useNavigate();
  const [feed, setFeed] = useState<HomeFeedDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [offlineError, setOfflineError] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [showAddModal, setShowAddModal] = useState(false);
  const customizeRef = useRef<HTMLDivElement | null>(null);
  const [pinnedCollections, setPinnedCollections] = useState<CollectionDetailDto[]>([]);
  const [layout, setLayout] = useState<HomeLayoutConfig>(loadLayout);
  const [customizing, setCustomizing] = useState(false);
  const { reconnectCount, offline: eventsOffline, lastLibraryUpdate, lastUpscaleComplete } = useEvents();

  const loadFeed = () => {
    setLoading((prev) => prev || !feed);
    setLoadError(null);
    api
      .getHome()
      .then((res) => {
        setFeed(res);
        setOfflineError(false);
      })
      .catch((err) => {
        if (isOfflineError(err)) {
          setOfflineError(true);
        } else {
          setLoadError(err instanceof Error ? err.message : 'Failed to load library');
        }
      })
      .finally(() => setLoading(false));

    api
      .getCollections(true)
      .then((cols) => {
        Promise.all(cols.map((c) => api.getCollectionDetail(c.id)))
          .then(setPinnedCollections)
          .catch(() => {});
      })
      .catch(() => {});
  };

  useEffect(loadFeed, [lastLibraryUpdate, lastUpscaleComplete, reconnectCount]);

  useEffect(() => {
    if (!customizing) return;
    const onDocClick = (e: MouseEvent) => {
      if (customizeRef.current && !customizeRef.current.contains(e.target as Node)) {
        setCustomizing(false);
      }
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setCustomizing(false);
    };
    document.addEventListener('mousedown', onDocClick);
    window.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('mousedown', onDocClick);
      window.removeEventListener('keydown', onKey);
    };
  }, [customizing]);

  const updateLayout = (next: HomeLayoutConfig) => {
    setLayout(next);
    localStorage.setItem(LAYOUT_KEY, JSON.stringify(next));
  };

  const moveSection = (key: SectionKey, dir: -1 | 1) => {
    const idx = layout.order.indexOf(key);
    const target = idx + dir;
    if (idx < 0 || target < 0 || target >= layout.order.length) return;
    const nextOrder = [...layout.order];
    [nextOrder[idx], nextOrder[target]] = [nextOrder[target], nextOrder[idx]];
    updateLayout({ ...layout, order: nextOrder });
  };

  const toggleHidden = (key: SectionKey) => {
    const isHidden = layout.hidden.includes(key);
    const nextHidden = isHidden ? layout.hidden.filter((k) => k !== key) : [...layout.hidden, key];
    updateLayout({ ...layout, hidden: nextHidden });
  };

  const handleRemoveContinueWatching = async (e: React.MouseEvent, itemId: string) => {
    e.preventDefault();
    e.stopPropagation();
    await api.clearProgress(itemId);
    loadFeed();
  };

  if (!feed && (offlineError || eventsOffline)) {
    return <ServerOfflineState onRetry={loadFeed} />;
  }

  if (!feed && loadError) {
    return (
      <div className="flex flex-col items-center justify-center py-28 px-6 text-center">
        <h2 className="text-xl font-bold text-white">Couldn't Load Library</h2>
        <p className="mt-2 max-w-md text-sm text-slate-400">{loadError}</p>
        <button
          type="button"
          onClick={loadFeed}
          className="mt-6 inline-flex items-center gap-2 rounded-xl bg-indigo-600 hover:bg-indigo-500 px-5 py-2.5 text-sm font-semibold text-white"
        >
          <RefreshCw className="h-4 w-4" /> Try Again
        </button>
      </div>
    );
  }

  if (!feed && loading) {
    return <div className="p-8 text-slate-400">Loading your library...</div>;
  }

  if (!feed) return null;

  const isEmpty =
    !feed.hero &&
    feed.continueWatching.length === 0 &&
    feed.recentlyAddedMovies.length === 0 &&
    feed.recentlyAddedSeries.length === 0;

  if (isEmpty) {
    return (
      <div className="flex flex-col items-center justify-center py-28 px-6 text-center">
        <div className="rounded-2xl bg-indigo-500/15 border border-indigo-500/30 p-5 mb-5">
          <FolderPlus className="h-12 w-12 text-indigo-400" />
        </div>
        <h2 className="text-2xl font-bold text-white">Nothing added yet</h2>
        <p className="mt-2 max-w-md text-sm text-slate-400">
          {user?.isAdmin
            ? 'Add your first Movies or TV Shows folder to start streaming across your local network and upscaling with your GPU.'
            : 'No media libraries have been added yet. Ask an admin to add a Movies or TV Shows folder.'}
        </p>
        {user?.isAdmin && (
          <div className="mt-6 flex flex-wrap items-center justify-center gap-3">
            <button
              type="button"
              onClick={() => setShowAddModal(true)}
              className="inline-flex items-center gap-2 rounded-xl bg-indigo-600 hover:bg-indigo-500 px-5 py-2.5 text-sm font-semibold text-white"
            >
              <FolderPlus className="h-4 w-4" /> Add Media Folder
            </button>
            <Link
              to="/settings#settings-libraries"
              className="rounded-xl bg-white/10 hover:bg-white/15 border border-white/10 px-5 py-2.5 text-sm font-semibold text-slate-200"
            >
              Open Library Settings
            </Link>
          </div>
        )}
        {showAddModal && (
          <QuickAddLibraryModal
            onClose={() => setShowAddModal(false)}
            onAdded={() => {
              setShowAddModal(false);
              loadFeed();
            }}
          />
        )}
      </div>
    );
  }

  const hero = feed.hero;

  const renderSection = (key: SectionKey) => {
    if (layout.hidden.includes(key)) return null;

    if (key === 'continueWatching' && feed.continueWatching.length > 0) {
      return (
        <section key={key}>
          <h2 className="text-lg font-bold text-white mb-4">Continue Watching</h2>
          <div className="grid grid-cols-[repeat(auto-fill,minmax(185px,1fr))] gap-4">
            {feed.continueWatching.map((item) => (
              <div key={item.id} className="relative group/cw">
                <MediaCard item={item} directPlay />
                <div className="absolute top-2 right-2 z-20 flex items-center gap-1 opacity-0 group-hover/cw:opacity-100 transition-opacity">
                  <Link
                    to={`/item/${item.id}`}
                    title="Details & Versions"
                    className="rounded-full bg-black/75 hover:bg-indigo-600 p-1.5 text-slate-200 hover:text-white shadow-lg"
                  >
                    <Info className="h-3.5 w-3.5" />
                  </Link>
                  <button
                    onClick={(e) => handleRemoveContinueWatching(e, item.id)}
                    title="Remove from Continue Watching"
                    className="rounded-full bg-black/75 hover:bg-red-600 p-1.5 text-slate-200 hover:text-white shadow-lg"
                  >
                    <X className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>
            ))}
          </div>
        </section>
      );
    }

    if (key === 'nextUp' && feed.nextUp.length > 0) {
      return (
        <section key={key}>
          <h2 className="text-lg font-bold text-white mb-4">Next Up</h2>
          <div className="grid grid-cols-[repeat(auto-fill,minmax(185px,1fr))] gap-4">
            {feed.nextUp.map((item) => (
              <MediaCard key={item.id} item={item} directPlay />
            ))}
          </div>
        </section>
      );
    }

    if (key === 'recentlyAddedMovies' && feed.recentlyAddedMovies.length > 0) {
      return (
        <section key={key}>
          <h2 className="text-lg font-bold text-white mb-4">Recently Added Movies</h2>
          <div className="grid grid-cols-[repeat(auto-fill,minmax(185px,1fr))] gap-4">
            {feed.recentlyAddedMovies.map((item) => (
              <MediaCard key={item.id} item={item} />
            ))}
          </div>
        </section>
      );
    }

    if (key === 'recentlyAddedSeries' && feed.recentlyAddedSeries.length > 0) {
      return (
        <section key={key}>
          <h2 className="text-lg font-bold text-white mb-4">TV Shows</h2>
          <div className="grid grid-cols-[repeat(auto-fill,minmax(185px,1fr))] gap-4">
            {feed.recentlyAddedSeries.map((s) => (
              <SeriesCard key={s.id} series={s} />
            ))}
          </div>
        </section>
      );
    }

    return null;
  };

  return (
    <div className="pb-16 relative">
      {/* Top-Right Quick Controls: Surprise Me + Customize Home */}
      <div className="absolute top-5 right-6 z-20 flex items-center gap-2">
        <button
          onClick={async () => {
            try {
              const picked = await api.surpriseMe();
              navigate(`/play/${picked.id}`);
            } catch { }
          }}
          title="Play a random unwatched video"
          className="inline-flex items-center gap-1.5 rounded-xl bg-black/55 hover:bg-indigo-600/80 backdrop-blur border border-white/10 px-3 py-1.5 text-xs font-semibold text-slate-200 hover:text-white transition-colors"
        >
          <Shuffle className="h-3.5 w-3.5" /> Surprise Me
        </button>
        <div ref={customizeRef} className="relative">
          <button
            onClick={() => setCustomizing((c) => !c)}
            className="inline-flex items-center gap-1.5 rounded-xl bg-black/55 hover:bg-black/80 backdrop-blur border border-white/10 px-3 py-1.5 text-xs font-semibold text-slate-200 hover:text-white"
          >
            <SlidersHorizontal className="h-3.5 w-3.5" /> Customize Home
          </button>

          {customizing && (
            <div className="absolute right-0 top-full mt-2 w-72 rounded-2xl bg-surface border border-white/15 shadow-2xl p-4 space-y-3 text-xs">
              <div className="flex items-center justify-between">
                <span className="font-semibold text-white">Home Layout</span>
                <div className="flex items-center gap-2">
                  <button
                    onClick={() => updateLayout(DEFAULT_LAYOUT)}
                    className="text-[11px] text-indigo-300 hover:underline"
                  >
                    Reset
                  </button>
                  <button
                    onClick={() => setCustomizing(false)}
                    title="Close"
                    className="rounded-lg p-1 text-slate-400 hover:bg-white/10 hover:text-white"
                  >
                    <X className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>

            <label className="flex items-center justify-between rounded-xl bg-obsidian/70 px-3 py-2 text-slate-200">
              <span>Hero Spotlight Banner</span>
              <input
                type="checkbox"
                checked={layout.showHero}
                onChange={(e) => updateLayout({ ...layout, showHero: e.target.checked })}
              />
            </label>

            <div className="space-y-1.5">
              {layout.order.map((key, idx) => {
                const isHidden = layout.hidden.includes(key);
                return (
                  <div
                    key={key}
                    className="flex items-center justify-between gap-2 rounded-xl bg-obsidian/70 px-3 py-2"
                  >
                    <span className={isHidden ? 'text-slate-500 line-through' : 'text-slate-200'}>
                      {SECTION_LABELS[key]}
                    </span>
                    <div className="flex items-center gap-1">
                      <button
                        disabled={idx === 0}
                        onClick={() => moveSection(key, -1)}
                        className="rounded p-1 text-slate-400 hover:bg-white/10 hover:text-white disabled:opacity-25"
                        title="Move up"
                      >
                        <ArrowUp className="h-3.5 w-3.5" />
                      </button>
                      <button
                        disabled={idx === layout.order.length - 1}
                        onClick={() => moveSection(key, 1)}
                        className="rounded p-1 text-slate-400 hover:bg-white/10 hover:text-white disabled:opacity-25"
                        title="Move down"
                      >
                        <ArrowDown className="h-3.5 w-3.5" />
                      </button>
                      <button
                        onClick={() => toggleHidden(key)}
                        className="rounded p-1 text-slate-400 hover:bg-white/10 hover:text-white"
                        title={isHidden ? 'Show section' : 'Hide section'}
                      >
                        {isHidden ? <EyeOff className="h-3.5 w-3.5" /> : <Eye className="h-3.5 w-3.5 text-indigo-400" />}
                      </button>
                    </div>
                  </div>
                );
              })}
            </div>
          </div>
        )}
        </div>
      </div>

      {/* Hero Spotlight */}
      {layout.showHero && hero && (
        <section className="relative h-[400px] w-full overflow-hidden">
          {hero.backdropUrl && (
            <img
              src={hero.backdropUrl}
              alt={hero.title}
              className="absolute inset-0 h-full w-full object-cover opacity-55"
            />
          )}
          <div className="absolute inset-0 bg-gradient-to-r from-obsidian via-obsidian/80 to-transparent" />
          <div className="absolute inset-0 bg-gradient-to-t from-obsidian via-transparent to-transparent" />

          <div className="relative z-10 flex h-full flex-col justify-end p-8 max-w-2xl">
            <div className="flex flex-wrap items-center gap-2 text-xs font-semibold text-indigo-300 mb-2">
              {hero.progress && !hero.progress.isCompleted && (
                <span className="rounded-full bg-emerald-600/85 px-2.5 py-0.5 text-white">Continue Watching</span>
              )}
              {hero.versions.some((v) => !v.isOriginal) && (
                <span className="inline-flex items-center gap-1 rounded-full bg-indigo-600/80 px-2.5 py-0.5 text-white">
                  <Sparkles className="h-3 w-3" /> Upscaled Available
                </span>
              )}
              {hero.seriesTitle && (
                <span>
                  {hero.seriesTitle} · S{hero.seasonNumber ?? 1}E{hero.episodeNumber ?? 1}
                </span>
              )}
              {hero.year && <span>{hero.year}</span>}
              {hero.durationSeconds > 0 && <span>· {formatDuration(hero.durationSeconds)}</span>}
              {hero.rating && <span className="text-amber-400">★ {hero.rating}</span>}
            </div>
            <h1 className="text-4xl font-extrabold tracking-tight text-white">{hero.title}</h1>
            {hero.overview && (
              <p className="mt-3 line-clamp-3 text-sm text-slate-300 leading-relaxed">{hero.overview}</p>
            )}
            <div className="mt-6 flex items-center gap-3">
              <Link
                to={`/play/${hero.id}`}
                className="inline-flex items-center gap-2 rounded-xl bg-indigo-600 hover:bg-indigo-500 px-6 py-3 text-sm font-semibold text-white shadow-lg shadow-indigo-600/30"
              >
                <Play className="h-4 w-4 fill-current" />
                {hero.progress && !hero.progress.isCompleted ? 'Resume' : 'Play'}
              </Link>
              <Link
                to={`/item/${hero.id}`}
                className="inline-flex items-center gap-2 rounded-xl bg-white/10 hover:bg-white/20 backdrop-blur px-5 py-3 text-sm font-semibold text-white"
              >
                <Info className="h-4 w-4" /> Details
              </Link>
            </div>
          </div>
        </section>
      )}

      <div className={`space-y-10 px-6 md:px-8 ${layout.showHero && hero ? 'mt-6' : 'pt-16'}`}>
        {layout.order.map(renderSection)}
        {pinnedCollections
          .filter((c) => c.items.length > 0 || c.series.length > 0)
          .map((c) => (
            <section key={c.id}>
              <h2 className="text-lg font-bold text-white mb-4">{c.name}</h2>
              <div className="grid grid-cols-[repeat(auto-fill,minmax(185px,1fr))] gap-4">
                {c.series.map((s) => (
                  <SeriesCard key={s.id} series={s} />
                ))}
                {c.items.map((m) => (
                  <MediaCard key={m.id} item={m} />
                ))}
              </div>
            </section>
          ))}
      </div>
    </div>
  );
};
