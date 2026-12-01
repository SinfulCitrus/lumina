import React, { useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { ArrowLeft, BookmarkPlus, Heart, Image, Play, Sparkles, Trash2 } from 'lucide-react';
import { api, formatBytes, formatDuration, isOfflineError } from '../api';
import { PosterPickerModal } from '../components/PosterPickerModal';
import { ServerOfflineState } from '../components/ServerOfflineState';
import { UpscaleModal } from '../components/UpscaleModal';
import { useAuth } from '../context/AuthContext';
import { useEvents } from '../context/EventsContext';
import type { CollectionSummaryDto, MediaItemDetailDto } from '../types';

export const MediaDetailPage: React.FC = () => {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const { user } = useAuth();
  const { reconnectCount, offline: eventsOffline, lastUpscaleComplete } = useEvents();

  const [item, setItem] = useState<MediaItemDetailDto | null>(null);
  const [offlineError, setOfflineError] = useState(false);
  const [selectedVersionId, setSelectedVersionId] = useState<string>('');
  const [showUpscale, setShowUpscale] = useState(false);
  const [showPosterPicker, setShowPosterPicker] = useState(false);
  const [isFav, setIsFav] = useState(false);
  const [collections, setCollections] = useState<CollectionSummaryDto[]>([]);
  const [showColMenu, setShowColMenu] = useState(false);
  const [posterBust, setPosterBust] = useState(0);
  const [toast, setToast] = useState<string | null>(null);

  const load = () => {
    if (!id) return;
    api
      .getItemDetail(id)
      .then((data) => {
        setItem(data);
        setOfflineError(false);
        const preferred =
          data.progress?.preferredVersionId ||
          data.versions.find((v) => !v.isOriginal)?.id ||
          data.versions[0]?.id ||
          '';
        setSelectedVersionId(preferred);
      })
      .catch((err) => {
        if (isOfflineError(err)) setOfflineError(true);
      });
    api.getFavorites().then((f) => setIsFav(f.mediaItemIds.includes(id))).catch(() => {});
    api.getCollections().then(setCollections).catch(() => {});
  };

  useEffect(load, [id, lastUpscaleComplete, reconnectCount]);

  if (!item && (offlineError || eventsOffline)) return <ServerOfflineState onRetry={load} />;
  if (!item) return <div className="p-8 text-slate-400">Loading...</div>;

  const selectedVersion = item.versions.find((v) => v.id === selectedVersionId) || item.versions[0];

  const handleDeleteVersion = async (vid: string) => {
    await api.deleteVersion(vid);
    load();
  };

  return (
    <div className="pb-16">
      {/* Backdrop header */}
      <div className="relative h-72 w-full overflow-hidden">
        {item.backdropUrl && (
          <img src={item.backdropUrl} alt={item.title} className="h-full w-full object-cover opacity-40" />
        )}
        <div className="absolute inset-0 bg-gradient-to-t from-obsidian via-obsidian/60 to-transparent" />
        <button
          onClick={() => navigate(-1)}
          className="absolute top-6 left-6 inline-flex items-center gap-1.5 rounded-xl bg-black/50 backdrop-blur px-3.5 py-2 text-xs font-medium text-white hover:bg-black/70"
        >
          <ArrowLeft className="h-4 w-4" /> Back
        </button>
      </div>

      <div className="relative -mt-36 px-6 md:px-10 max-w-6xl mx-auto">
        {toast && (
          <div className="mb-4 rounded-xl bg-indigo-500/20 border border-indigo-400/40 px-4 py-3 text-sm text-indigo-200 flex items-center justify-between">
            <span>{toast}</span>
            <Link to="/upscale" className="font-semibold underline">
              View Queue
            </Link>
          </div>
        )}

        <div className="flex flex-col md:flex-row items-start gap-8">
          <div className="w-48 shrink-0 self-start rounded-2xl overflow-hidden border border-white/10 shadow-2xl bg-surface">
            {item.posterUrl ? (
              <img src={`${item.posterUrl}${posterBust ? `?v=${posterBust}` : ''}`} alt={item.title} className="block w-full aspect-[2/3] object-cover" />
            ) : (
              <div className="w-full aspect-[2/3] flex items-center justify-center text-slate-600">No Poster</div>
            )}
          </div>

          <div className="flex-1 pt-2">
            {item.seriesTitle && (
              <Link to={`/series/${item.seriesId}`} className="text-sm font-semibold text-indigo-400 hover:underline">
                {item.seriesTitle} · S{item.seasonNumber}E{item.episodeNumber}
              </Link>
            )}
            <h1 className="text-3xl md:text-4xl font-extrabold text-white mt-1">{item.title}</h1>

            <div className="mt-2 flex flex-wrap items-center gap-3 text-xs text-slate-400">
              {item.year && <span>{item.year}</span>}
              <span>{formatDuration(item.durationSeconds)}</span>
              {item.rating && <span className="text-amber-400 font-semibold">★ {item.rating}</span>}
              {item.genres.map((g) => (
                <span key={g} className="rounded-full bg-white/10 px-2.5 py-0.5 text-slate-200">
                  {g}
                </span>
              ))}
            </div>

            {item.overview && <p className="mt-4 text-sm text-slate-300 leading-relaxed max-w-2xl">{item.overview}</p>}

            {/* Actions */}
            <div className="mt-6 flex flex-wrap items-center gap-3">
              <Link
                to={`/play/${item.id}?version=${selectedVersionId}`}
                className="inline-flex items-center gap-2 rounded-xl bg-indigo-600 hover:bg-indigo-500 px-6 py-3 text-sm font-semibold text-white shadow-lg shadow-indigo-600/30"
              >
                <Play className="h-4 w-4 fill-current" />
                {item.progress && !item.progress.isCompleted ? 'Resume Playback' : 'Play'}
              </Link>

              <button
                onClick={() => setShowUpscale(true)}
                className="inline-flex items-center gap-2 rounded-xl bg-fuchsia-600/20 hover:bg-fuchsia-600/30 border border-fuchsia-500/40 px-5 py-3 text-sm font-semibold text-fuchsia-200"
              >
                <Sparkles className="h-4 w-4" /> Upscale Pre-Processing
              </button>

              <button
                onClick={async () => {
                  const res = await api.toggleFavorite({ mediaItemId: item.id });
                  setIsFav(res.isFavorite);
                }}
                title="Favorite"
                className={`inline-flex items-center gap-1.5 rounded-xl px-4 py-3 text-sm font-semibold border transition-colors ${
                  isFav
                    ? 'bg-rose-500/20 border-rose-400/50 text-rose-300'
                    : 'bg-white/10 hover:bg-white/15 border-white/10 text-slate-200'
                }`}
              >
                <Heart className={`h-4 w-4 ${isFav ? 'fill-current' : ''}`} />
              </button>

              {collections.length > 0 && (
                <div className="relative">
                  <button
                    onClick={() => setShowColMenu((o) => !o)}
                    className="inline-flex items-center gap-1.5 rounded-xl bg-white/10 hover:bg-white/15 border border-white/10 px-4 py-3 text-sm font-semibold text-slate-200"
                  >
                    <BookmarkPlus className="h-4 w-4" /> Collection
                  </button>
                  {showColMenu && (
                    <div className="absolute left-0 mt-2 z-30 w-52 rounded-xl bg-surface border border-white/15 shadow-2xl py-1 text-xs">
                      {collections.map((c) => (
                        <button
                          key={c.id}
                          onClick={async () => {
                            await api.addToCollection(c.id, { mediaItemId: item.id });
                            setShowColMenu(false);
                            setToast(`Added to "${c.name}"`);
                          }}
                          className="w-full text-left px-3 py-2 text-slate-200 hover:bg-white/10"
                        >
                          + {c.name}
                        </button>
                      ))}
                    </div>
                  )}
                </div>
              )}

              {user?.isAdmin && (
                <button
                  onClick={() => setShowPosterPicker(true)}
                  className="inline-flex items-center gap-1.5 rounded-xl bg-white/10 hover:bg-white/15 border border-white/10 px-4 py-3 text-sm font-semibold text-slate-200"
                >
                  <Image className="h-4 w-4" /> Pick Poster Frame
                </button>
              )}
            </div>

            {/* Available Versions */}
            <div className="mt-8">
              <h2 className="text-xs font-semibold uppercase tracking-wider text-slate-400 mb-3">
                Available Versions ({item.versions.length})
              </h2>
              <div className="grid sm:grid-cols-2 gap-3">
                {item.versions.map((v) => {
                  const active = v.id === selectedVersion?.id;
                  return (
                    <div
                      key={v.id}
                      onClick={() => setSelectedVersionId(v.id)}
                      className={`cursor-pointer rounded-xl p-3.5 border transition-all ${
                        active
                          ? 'border-indigo-400 bg-indigo-500/15'
                          : 'border-white/10 bg-surface/80 hover:border-white/25'
                      }`}
                    >
                      <div className="flex items-center justify-between gap-2">
                        <div className="flex items-center gap-2 min-w-0">
                          {!v.isOriginal && <Sparkles className="h-4 w-4 text-indigo-400 shrink-0" />}
                          <span className="truncate font-semibold text-sm text-white">{v.label}</span>
                        </div>
                        {!v.isOriginal && user?.isAdmin && (
                          <button
                            onClick={(e) => {
                              e.stopPropagation();
                              handleDeleteVersion(v.id);
                            }}
                            title="Delete upscaled version"
                            className="rounded-lg p-1 text-slate-400 hover:bg-red-500/20 hover:text-red-300"
                          >
                            <Trash2 className="h-4 w-4" />
                          </button>
                        )}
                      </div>
                      <div className="mt-1.5 flex flex-wrap gap-x-3 gap-y-1 text-xs text-slate-400">
                        <span>
                          {v.width}×{v.height}
                        </span>
                        <span>{v.videoCodec.toUpperCase()}</span>
                        <span>{v.audioCodec.toUpperCase()}</span>
                        <span>{formatBytes(v.fileSizeBytes)}</span>
                        {v.storageNodeName && (
                          <span className="rounded bg-sky-500/15 px-1.5 py-0.5 text-[10px] font-medium text-sky-300">
                            {v.storageNodeName}
                          </span>
                        )}
                      </div>
                    </div>
                  );
                })}
              </div>
            </div>
          </div>
        </div>
      </div>

      {showUpscale && (() => {
        const orig = item.versions.find((v) => v.isOriginal) ?? item.versions[0];
        return (
          <UpscaleModal
            title={item.title}
            mediaItemId={item.id}
            sources={[
              {
                durationSeconds: item.durationSeconds,
                height: orig?.height,
                fileSizeBytes: orig?.fileSizeBytes
              }
            ]}
            onClose={() => setShowUpscale(false)}
            onQueued={(msg) => setToast(msg)}
          />
        );
      })()}

      {showPosterPicker && (
        <PosterPickerModal
          mediaItemId={item.id}
          durationSeconds={item.durationSeconds}
          hasSeries={Boolean(item.seriesId)}
          onClose={() => setShowPosterPicker(false)}
          onSaved={() => {
            setPosterBust(Date.now());
            setToast('Poster updated from video frame!');
            load();
          }}
        />
      )}
    </div>
  );
};
