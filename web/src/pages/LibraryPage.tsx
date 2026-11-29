import React, { useEffect, useMemo, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import {
  ChevronDown,
  ChevronRight,
  Folder,
  FolderTree,
  LayoutGrid,
  List,
  MoreVertical,
  Search,
  Sparkles,
  Trash2,
  X
} from 'lucide-react';
import { api } from '../api';
import { MediaCard, SeriesCard } from '../components/MediaCard';
import { useAuth } from '../context/AuthContext';
import type { MediaItemSummaryDto, SeriesSummaryDto } from '../types';

export const LibraryPage: React.FC<{ mode: 'movies' | 'shows' | 'search' }> = ({ mode }) => {
  const { user } = useAuth();
  const [searchParams, setSearchParams] = useSearchParams();
  const urlQuery = searchParams.get('q') || searchParams.get('search') || '';
  const [search, setSearch] = useState(urlQuery);
  const [debouncedSearch, setDebouncedSearch] = useState(urlQuery);
  const [upscaledOnly, setUpscaledOnly] = useState(false);
  const [sort, setSort] = useState('title');
  const [groupByFolder, setGroupByFolder] = useState(true);
  const [showsView, setShowsView] = useState<'tiles' | 'list'>('tiles');
  const [collapsedFolders, setCollapsedFolders] = useState<Record<string, boolean>>({});
  const [openFolderMenu, setOpenFolderMenu] = useState<string | null>(null);
  const [items, setItems] = useState<MediaItemSummaryDto[]>([]);
  const [series, setSeries] = useState<SeriesSummaryDto[]>([]);

  // Series quick-action modals from 3-dot dropdown
  const [renamingSeries, setRenamingSeries] = useState<SeriesSummaryDto | null>(null);
  const [renameValue, setRenameValue] = useState('');
  const [mergingSeries, setMergingSeries] = useState<SeriesSummaryDto | null>(null);
  const [mergeTargetId, setMergeTargetId] = useState('');

  useEffect(() => {
    setSearch(urlQuery);
    setDebouncedSearch(urlQuery);
  }, [urlQuery]);

  useEffect(() => {
    const t = window.setTimeout(() => setDebouncedSearch(search), 180);
    return () => window.clearTimeout(t);
  }, [search]);

  const reloadData = () => {
    if (mode === 'movies') {
      api
        .getItems({ type: 'Movies', search: debouncedSearch || undefined, upscaledOnly, sort })
        .then(setItems);
      setSeries([]);
    } else if (mode === 'shows') {
      api.getSeries({ search: debouncedSearch || undefined }).then(setSeries);
      setItems([]);
    } else {
      api
        .getItems({ search: debouncedSearch || undefined, upscaledOnly, sort })
        .then(setItems);
      api.getSeries({ search: debouncedSearch || undefined }).then(setSeries);
    }
  };

  useEffect(reloadData, [mode, debouncedSearch, upscaledOnly, sort]);

  const folderGroups = useMemo(() => {
    const map = new Map<string, MediaItemSummaryDto[]>();
    for (const item of items) {
      const key = item.folderPath || '';
      const list = map.get(key);
      if (list) list.push(item);
      else map.set(key, [item]);
    }
    return Array.from(map.entries()).map(([folder, groupItems]) => ({
      folder,
      label: folder ? folder.split('/').join(' / ') : 'Library Root',
      items: groupItems
    }));
  }, [items]);

  const toggleFolder = (folder: string) => {
    setCollapsedFolders((prev) => ({ ...prev, [folder]: !prev[folder] }));
  };

  const displayedSeries = useMemo(() => {
    let list = upscaledOnly ? series.filter((s) => s.hasUpscaledEpisodes) : [...series];
    if (!debouncedSearch) {
      if (sort === 'episodes') list.sort((a, b) => b.episodeCount - a.episodeCount || a.title.localeCompare(b.title));
      else if (sort === 'year') list.sort((a, b) => (b.year ?? 0) - (a.year ?? 0) || a.title.localeCompare(b.title));
      else if (sort === 'rating') list.sort((a, b) => (b.rating ?? 0) - (a.rating ?? 0) || a.title.localeCompare(b.title));
    }
    return list;
  }, [series, upscaledOnly, sort, debouncedSearch]);

  const showGrouped = groupByFolder && !debouncedSearch && folderGroups.length > 0 && mode !== 'shows';

  return (
    <div className="p-6 md:p-8 space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-bold text-white">
            {mode === 'movies' ? 'Movies' : mode === 'shows' ? 'TV Shows' : 'Search Results'}
          </h1>
          {debouncedSearch && (
            <p className="text-xs text-slate-400 mt-0.5">
              Fuzzy matching for <span className="text-indigo-300 font-medium">"{debouncedSearch}"</span> —{' '}
              {items.length + series.length} result{items.length + series.length === 1 ? '' : 's'}
            </p>
          )}
        </div>

        <div className="flex flex-wrap items-center gap-2.5">
          <div className="relative">
            <Search className="absolute left-3 top-1/2 -translate-y-1/2 h-3.5 w-3.5 text-slate-400" />
            <input
              type="text"
              value={search}
              onChange={(e) => {
                setSearch(e.target.value);
                if (mode === 'search') setSearchParams(e.target.value ? { q: e.target.value } : {}, { replace: true });
              }}
              placeholder="Filter by title, folder, year..."
              className="w-52 rounded-xl bg-surface border border-white/10 pl-8 pr-3 py-1.5 text-xs text-slate-100 placeholder-slate-500 focus:border-indigo-400 focus:outline-none"
            />
          </div>

          {mode === 'shows' && user?.isAdmin && series.some((s) => s.episodeCount === 0) && (
            <button
              onClick={async () => {
                await api.cleanupEmptySeries();
                reloadData();
              }}
              className="inline-flex items-center gap-1.5 rounded-xl bg-red-500/15 hover:bg-red-500/25 border border-red-500/30 px-3 py-1.5 text-xs font-semibold text-red-200"
            >
              <Trash2 className="h-3.5 w-3.5" /> Clean Up Empty ({series.filter((s) => s.episodeCount === 0).length})
            </button>
          )}

          {mode === 'shows' && (
            <div className="inline-flex rounded-xl bg-surface border border-white/10 p-0.5">
              <button
                onClick={() => setShowsView('tiles')}
                title="Tiles view"
                className={`inline-flex items-center gap-1.5 rounded-lg px-2.5 py-1.5 text-xs font-medium transition-colors ${
                  showsView === 'tiles' ? 'bg-indigo-600 text-white' : 'text-slate-400 hover:text-white'
                }`}
              >
                <LayoutGrid className="h-3.5 w-3.5" /> Tiles
              </button>
              <button
                onClick={() => setShowsView('list')}
                title="List view"
                className={`inline-flex items-center gap-1.5 rounded-lg px-2.5 py-1.5 text-xs font-medium transition-colors ${
                  showsView === 'list' ? 'bg-indigo-600 text-white' : 'text-slate-400 hover:text-white'
                }`}
              >
                <List className="h-3.5 w-3.5" /> List
              </button>
            </div>
          )}

          {mode !== 'shows' && (
            <div className="inline-flex rounded-xl bg-surface border border-white/10 p-0.5">
              <button
                onClick={() => setGroupByFolder(true)}
                title="Group by folder"
                className={`inline-flex items-center gap-1.5 rounded-lg px-2.5 py-1.5 text-xs font-medium transition-colors ${
                  groupByFolder ? 'bg-indigo-600 text-white' : 'text-slate-400 hover:text-white'
                }`}
              >
                <FolderTree className="h-3.5 w-3.5" /> Folders
              </button>
              <button
                onClick={() => setGroupByFolder(false)}
                title="Flat grid"
                className={`inline-flex items-center gap-1.5 rounded-lg px-2.5 py-1.5 text-xs font-medium transition-colors ${
                  !groupByFolder ? 'bg-indigo-600 text-white' : 'text-slate-400 hover:text-white'
                }`}
              >
                <LayoutGrid className="h-3.5 w-3.5" /> All
              </button>
            </div>
          )}

          <button
            onClick={() => setUpscaledOnly((v) => !v)}
            className={`inline-flex items-center gap-1.5 rounded-xl px-3 py-1.5 text-xs font-semibold border transition-colors ${
              upscaledOnly
                ? 'border-indigo-400 bg-indigo-500/20 text-indigo-200'
                : 'border-white/10 bg-surface text-slate-300 hover:border-white/25'
            }`}
          >
            <Sparkles className="h-3.5 w-3.5" /> Upscaled
          </button>

          <select
            value={sort}
            onChange={(e) => setSort(e.target.value)}
            className="rounded-xl bg-surface border border-white/10 px-3 py-1.5 text-xs text-slate-200"
          >
            <option value="title">{mode === 'shows' ? 'Name (A–Z)' : 'Folder & Name (A–Z)'}</option>
            {mode === 'shows' ? (
              <option value="episodes">Most Episodes</option>
            ) : (
              <option value="added">Recently Added</option>
            )}
            <option value="year">Release Year</option>
            <option value="rating">Rating</option>
          </select>
        </div>
      </div>

      {/* Series section (with 3-dot management menu for admins) */}
      {(mode === 'shows' || (mode === 'search' && displayedSeries.length > 0)) && (
        <section className="space-y-4">
          {mode === 'search' && <h2 className="text-sm font-semibold uppercase tracking-wider text-slate-400">TV Shows</h2>}
          {displayedSeries.length === 0 ? (
            <div className="py-16 text-center text-slate-400 text-sm">No TV shows match your filters.</div>
          ) : mode === 'shows' && showsView === 'list' ? (
            <div className="space-y-2.5">
              {displayedSeries.map((s) => (
                <div
                  key={s.id}
                  className="flex items-center gap-4 rounded-xl bg-surface/80 border border-white/5 p-3 hover:border-indigo-400/40 transition-colors"
                >
                  <a href={`/series/${s.id}`} className="w-12 h-16 rounded-lg overflow-hidden bg-card shrink-0">
                    {s.posterUrl && <img src={s.posterUrl} alt={s.title} className="h-full w-full object-cover" />}
                  </a>
                  <a href={`/series/${s.id}`} className="flex-1 min-w-0">
                    <div className="font-semibold text-white truncate hover:text-indigo-300">{s.title}</div>
                    <div className="text-xs text-slate-400 mt-0.5">
                      {s.seasonCount} {s.seasonCount === 1 ? 'Season' : 'Seasons'} · {s.episodeCount} eps
                      {s.year ? ` · ${s.year}` : ''}
                    </div>
                  </a>
                  {s.hasUpscaledEpisodes && (
                    <span className="inline-flex items-center gap-1 rounded-full bg-indigo-500/20 px-2.5 py-0.5 text-[11px] font-semibold text-indigo-300">
                      <Sparkles className="h-3 w-3" /> Upscaled
                    </span>
                  )}
                  {user?.isAdmin && (
                    <div className="flex items-center gap-1.5">
                      <button
                        onClick={() => {
                          setRenamingSeries(s);
                          setRenameValue(s.title);
                        }}
                        className="rounded-lg bg-white/10 hover:bg-white/20 px-2.5 py-1.5 text-xs text-slate-200"
                      >
                        Rename
                      </button>
                      {series.length > 1 && (
                        <button
                          onClick={() => {
                            setMergingSeries(s);
                            setMergeTargetId('');
                          }}
                          className="rounded-lg bg-indigo-600/20 hover:bg-indigo-600/35 px-2.5 py-1.5 text-xs text-indigo-200"
                        >
                          Merge
                        </button>
                      )}
                      <button
                        onClick={async () => {
                          await api.deleteSeries(s.id);
                          reloadData();
                        }}
                        className="rounded-lg p-1.5 text-slate-400 hover:bg-red-500/20 hover:text-red-300"
                        title="Remove Group"
                      >
                        <Trash2 className="h-4 w-4" />
                      </button>
                    </div>
                  )}
                </div>
              ))}
            </div>
          ) : (
            <div className="grid grid-cols-[repeat(auto-fill,minmax(185px,1fr))] gap-4">
              {displayedSeries.map((s) => (
                <SeriesCard
                  key={s.id}
                  series={s}
                  onRename={
                    user?.isAdmin
                      ? (target) => {
                          setRenamingSeries(target);
                          setRenameValue(target.title);
                        }
                      : undefined
                  }
                  onMerge={
                    user?.isAdmin && series.length > 1
                      ? (target) => {
                          setMergingSeries(target);
                          setMergeTargetId('');
                        }
                      : undefined
                  }
                  onDelete={
                    user?.isAdmin
                      ? async (target) => {
                          await api.deleteSeries(target.id);
                          reloadData();
                        }
                      : undefined
                  }
                />
              ))}
            </div>
          )}
        </section>
      )}

      {/* Movies / Videos section */}
      {mode !== 'shows' && (
        items.length === 0 ? (
          mode === 'movies' || series.length === 0 ? (
            <div className="py-16 text-center text-slate-400 text-sm">No videos match your filters.</div>
          ) : null
        ) : showGrouped ? (
          <div className="space-y-8">
            {folderGroups.map((group) => {
              const collapsed = !!collapsedFolders[group.folder];
              const menuKey = group.folder || '__root__';
              return (
                <section key={menuKey} className="space-y-3">
                  <div className="flex items-center justify-between border-b border-white/5 pb-2">
                    <button
                      onClick={() => toggleFolder(group.folder)}
                      className="flex items-center gap-2.5 text-left group flex-1 min-w-0"
                    >
                      {collapsed ? (
                        <ChevronRight className="h-4 w-4 text-slate-400 group-hover:text-white shrink-0" />
                      ) : (
                        <ChevronDown className="h-4 w-4 text-slate-400 group-hover:text-white shrink-0" />
                      )}
                      <Folder className="h-4 w-4 text-amber-400 shrink-0" />
                      <span className="font-semibold text-base text-white group-hover:text-indigo-300 truncate">
                        {group.label}
                      </span>
                      <span className="rounded-full bg-white/10 px-2 py-0.5 text-[11px] font-medium text-slate-300">
                        {group.items.length}
                      </span>
                    </button>

                    <div className="relative">
                      <button
                        onClick={() => setOpenFolderMenu((cur) => (cur === menuKey ? null : menuKey))}
                        title="Folder options"
                        className="rounded-lg p-1.5 text-slate-400 hover:bg-white/10 hover:text-white"
                      >
                        <MoreVertical className="h-4 w-4" />
                      </button>

                      {openFolderMenu === menuKey && (
                        <div className="absolute right-0 top-9 z-40 w-48 rounded-xl bg-surface border border-white/15 shadow-2xl py-1 text-xs">
                          <button
                            onClick={() => {
                              toggleFolder(group.folder);
                              setOpenFolderMenu(null);
                            }}
                            className="w-full text-left px-3 py-2 text-slate-200 hover:bg-white/10"
                          >
                            {collapsed ? 'Expand Folder' : 'Collapse Folder'}
                          </button>
                          <button
                            onClick={() => {
                              setSearch(group.folder || group.label);
                              setGroupByFolder(false);
                              setOpenFolderMenu(null);
                            }}
                            className="w-full text-left px-3 py-2 text-slate-200 hover:bg-white/10"
                          >
                            Filter to This Folder
                          </button>
                        </div>
                      )}
                    </div>
                  </div>

                  {!collapsed && (
                    <div className="grid grid-cols-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-6 gap-4">
                      {group.items.map((m) => (
                        <MediaCard key={m.id} item={m} />
                      ))}
                    </div>
                  )}
                </section>
              );
            })}
          </div>
        ) : (
          <section className="space-y-4">
            {mode === 'search' && <h2 className="text-sm font-semibold uppercase tracking-wider text-slate-400">Videos & Episodes</h2>}
            <div className="grid grid-cols-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-6 gap-4">
              {items.map((m) => (
                <MediaCard key={m.id} item={m} />
              ))}
            </div>
          </section>
        )
      )}

      {/* Rename Group Modal */}
      {renamingSeries && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4">
          <form
            onSubmit={async (e) => {
              e.preventDefault();
              if (!renameValue.trim()) return;
              await api.updateSeries(renamingSeries.id, { title: renameValue.trim() });
              setRenamingSeries(null);
              reloadData();
            }}
            className="w-full max-w-md rounded-2xl bg-surface border border-white/10 p-6 space-y-4 shadow-2xl"
          >
            <div className="flex items-center justify-between">
              <h3 className="font-semibold text-white">Rename Group</h3>
              <button type="button" onClick={() => setRenamingSeries(null)} className="text-slate-400 hover:text-white">
                <X className="h-4 w-4" />
              </button>
            </div>
            <input
              autoFocus
              value={renameValue}
              onChange={(e) => setRenameValue(e.target.value)}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3.5 py-2.5 text-sm text-white focus:border-indigo-400 focus:outline-none"
            />
            <div className="flex justify-end gap-2">
              <button type="button" onClick={() => setRenamingSeries(null)} className="rounded-lg px-4 py-2 text-xs text-slate-300 hover:bg-white/10">
                Cancel
              </button>
              <button type="submit" className="rounded-lg bg-indigo-600 hover:bg-indigo-500 px-4 py-2 text-xs font-semibold text-white">
                Save Name
              </button>
            </div>
          </form>
        </div>
      )}

      {/* Merge Group Modal */}
      {mergingSeries && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4">
          <div className="w-full max-w-md rounded-2xl bg-surface border border-white/10 p-6 space-y-4 shadow-2xl">
            <div className="flex items-center justify-between">
              <h3 className="font-semibold text-white">Merge "{mergingSeries.title}"</h3>
              <button type="button" onClick={() => setMergingSeries(null)} className="text-slate-400 hover:text-white">
                <X className="h-4 w-4" />
              </button>
            </div>
            <p className="text-xs text-slate-400">
              Move all {mergingSeries.episodeCount} episode(s) into another group and remove "{mergingSeries.title}".
            </p>
            <select
              value={mergeTargetId}
              onChange={(e) => setMergeTargetId(e.target.value)}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3.5 py-2.5 text-sm text-white"
            >
              <option value="">Select destination group...</option>
              {series
                .filter((s) => s.id !== mergingSeries.id)
                .map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.title} ({s.episodeCount} eps)
                  </option>
                ))}
            </select>
            <div className="flex justify-end gap-2">
              <button type="button" onClick={() => setMergingSeries(null)} className="rounded-lg px-4 py-2 text-xs text-slate-300 hover:bg-white/10">
                Cancel
              </button>
              <button
                disabled={!mergeTargetId}
                onClick={async () => {
                  await api.mergeSeries(mergingSeries.id, mergeTargetId);
                  setMergingSeries(null);
                  reloadData();
                }}
                className="rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-40 px-4 py-2 text-xs font-semibold text-white"
              >
                Merge Groups
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
};
