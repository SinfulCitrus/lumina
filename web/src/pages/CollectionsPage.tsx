import React, { useCallback, useEffect, useState } from 'react';
import { Bookmark, Heart, Pin, Plus, Trash2 } from 'lucide-react';
import { api, isOfflineError } from '../api';
import { MediaCard, SeriesCard } from '../components/MediaCard';
import { ServerOfflineState } from '../components/ServerOfflineState';
import { useEvents } from '../context/EventsContext';
import type { CollectionDetailDto, CollectionSummaryDto, MediaItemSummaryDto, SeriesSummaryDto } from '../types';

export const CollectionsPage: React.FC = () => {
  const { reconnectCount, offline: eventsOffline } = useEvents();
  const [collections, setCollections] = useState<CollectionSummaryDto[]>([]);
  const [selectedId, setSelectedId] = useState<string>('favorites');
  const [detail, setDetail] = useState<CollectionDetailDto | null>(null);
  const [favItems, setFavItems] = useState<MediaItemSummaryDto[]>([]);
  const [favSeries, setFavSeries] = useState<SeriesSummaryDto[]>([]);
  const [newName, setNewName] = useState('');
  const [loaded, setLoaded] = useState(false);
  const [offlineError, setOfflineError] = useState(false);

  const loadCollections = useCallback(() => {
    api
      .getCollections()
      .then((res) => {
        setCollections(res);
        setOfflineError(false);
      })
      .catch((err) => {
        if (isOfflineError(err)) setOfflineError(true);
      });
  }, []);

  const loadSelected = useCallback(() => {
    if (selectedId === 'favorites') {
      setDetail(null);
      Promise.all([api.getFavorites(), api.getItems(), api.getSeries()])
        .then(([favs, allItems, allSeries]) => {
          const itemSet = new Set(favs.mediaItemIds);
          const seriesSet = new Set(favs.seriesIds);
          setFavItems(allItems.filter((i) => itemSet.has(i.id)));
          setFavSeries(allSeries.filter((s) => seriesSet.has(s.id)));
          setLoaded(true);
          setOfflineError(false);
        })
        .catch((err) => {
          if (isOfflineError(err)) setOfflineError(true);
        });
    } else {
      api
        .getCollectionDetail(selectedId)
        .then((res) => {
          setDetail(res);
          setLoaded(true);
          setOfflineError(false);
        })
        .catch((err) => {
          if (isOfflineError(err)) setOfflineError(true);
        });
    }
  }, [selectedId]);

  useEffect(() => {
    loadCollections();
    loadSelected();
  }, [loadCollections, loadSelected, reconnectCount]);

  if (!loaded && (offlineError || eventsOffline)) {
    return (
      <ServerOfflineState
        onRetry={() => {
          loadCollections();
          loadSelected();
        }}
      />
    );
  }

  const handleCreate = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!newName.trim()) return;
    const created = await api.createCollection({ name: newName.trim(), pinnedToHome: true });
    setNewName('');
    loadCollections();
    setSelectedId(created.id);
  };

  return (
    <div className="p-6 md:p-8 space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <h1 className="text-2xl font-bold text-white flex items-center gap-2">
          <Bookmark className="h-6 w-6 text-amber-400" /> Favorites & Collections
        </h1>

        <form onSubmit={handleCreate} className="flex items-center gap-2">
          <input
            value={newName}
            onChange={(e) => setNewName(e.target.value)}
            placeholder="New collection name..."
            className="rounded-xl bg-surface border border-white/10 px-3.5 py-2 text-xs text-white placeholder-slate-500"
          />
          <button
            type="submit"
            className="inline-flex items-center gap-1.5 rounded-xl bg-indigo-600 hover:bg-indigo-500 px-3.5 py-2 text-xs font-semibold text-white"
          >
            <Plus className="h-3.5 w-3.5" /> Create
          </button>
        </form>
      </div>

      {/* Collection Pills */}
      <div className="flex flex-wrap gap-2">
        <button
          onClick={() => setSelectedId('favorites')}
          className={`inline-flex items-center gap-1.5 rounded-xl px-4 py-2 text-xs font-semibold border transition-colors ${
            selectedId === 'favorites'
              ? 'border-rose-400 bg-rose-500/20 text-rose-200'
              : 'border-white/10 bg-surface text-slate-300 hover:border-white/25'
          }`}
        >
          <Heart className="h-3.5 w-3.5 fill-current" /> Favorites
        </button>

        {collections.map((c) => (
          <div
            key={c.id}
            className={`inline-flex items-center gap-2 rounded-xl px-3.5 py-2 text-xs font-semibold border transition-colors ${
              selectedId === c.id
                ? 'border-indigo-400 bg-indigo-500/20 text-indigo-200'
                : 'border-white/10 bg-surface text-slate-300 hover:border-white/25'
            }`}
          >
            <button onClick={() => setSelectedId(c.id)}>
              {c.name} <span className="text-slate-400 font-normal">({c.itemCount})</span>
            </button>
            <button
              onClick={async () => {
                await api.updateCollection(c.id, { pinnedToHome: !c.pinnedToHome });
                loadCollections();
              }}
              title={c.pinnedToHome ? 'Pinned to Home' : 'Pin to Home'}
              className={c.pinnedToHome ? 'text-amber-400' : 'text-slate-500 hover:text-white'}
            >
              <Pin className="h-3 w-3" />
            </button>
            <button
              onClick={async () => {
                await api.deleteCollection(c.id);
                if (selectedId === c.id) setSelectedId('favorites');
                loadCollections();
              }}
              title="Delete collection"
              className="text-slate-500 hover:text-red-400"
            >
              <Trash2 className="h-3 w-3" />
            </button>
          </div>
        ))}
      </div>

      {/* Content */}
      {selectedId === 'favorites' ? (
        favSeries.length === 0 && favItems.length === 0 ? (
          <div className="rounded-2xl bg-surface/60 border border-white/5 p-12 text-center text-sm text-slate-400">
            No favorites yet. Click the <span className="text-rose-400 font-semibold">♥</span> button on any movie, episode, or TV show to save it here.
          </div>
        ) : (
          <div className="space-y-8">
            {favSeries.length > 0 && (
              <section>
                <h2 className="text-sm font-semibold uppercase tracking-wider text-slate-400 mb-3">Favorite TV Shows</h2>
                <div className="grid grid-cols-[repeat(auto-fill,minmax(185px,1fr))] gap-4">
                  {favSeries.map((s) => (
                    <SeriesCard key={s.id} series={s} />
                  ))}
                </div>
              </section>
            )}
            {favItems.length > 0 && (
              <section>
                <h2 className="text-sm font-semibold uppercase tracking-wider text-slate-400 mb-3">Favorite Videos & Episodes</h2>
                <div className="grid grid-cols-[repeat(auto-fill,minmax(185px,1fr))] gap-4">
                  {favItems.map((m) => (
                    <MediaCard key={m.id} item={m} />
                  ))}
                </div>
              </section>
            )}
          </div>
        )
      ) : detail ? (
        detail.series.length === 0 && detail.items.length === 0 ? (
          <div className="rounded-2xl bg-surface/60 border border-white/5 p-12 text-center text-sm text-slate-400">
            This collection is empty. Add movies or episodes from any detail page or via multi-select!
          </div>
        ) : (
          <div className="space-y-8">
            {detail.series.length > 0 && (
              <div className="grid grid-cols-[repeat(auto-fill,minmax(185px,1fr))] gap-4">
                {detail.series.map((s) => (
                  <SeriesCard key={s.id} series={s} />
                ))}
              </div>
            )}
            {detail.items.length > 0 && (
              <div className="grid grid-cols-[repeat(auto-fill,minmax(185px,1fr))] gap-4">
                {detail.items.map((m) => (
                  <MediaCard key={m.id} item={m} />
                ))}
              </div>
            )}
          </div>
        )
      ) : null}
    </div>
  );
};
