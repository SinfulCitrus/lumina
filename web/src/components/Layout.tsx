import React, { useEffect, useRef, useState } from 'react';
import { Link, NavLink, Outlet, useNavigate } from 'react-router-dom';
import {
  Bookmark,
  Download,
  Film,
  Home,
  LogOut,
  Search,
  Settings,
  Sparkles,
  Tv,
  Wifi,
  WifiOff,
  X
} from 'lucide-react';
import { api } from '../api';
import { CommandPalette } from './CommandPalette';
import { LuminaLogo } from './LuminaLogo';
import { ProfileModal } from './ProfileModal';
import { UserAvatar } from './UserAvatar';
import { useAuth } from '../context/AuthContext';
import { useEvents } from '../context/EventsContext';
import type { MediaItemSummaryDto, SeriesSummaryDto } from '../types';

const UpscaleNavBadge: React.FC = React.memo(() => {
  const { upscaleProgress } = useEvents();
  const runningJob = Object.values(upscaleProgress).find((j) => j.status === 'Running');
  if (!runningJob) return null;
  return (
    <span className="rounded-full bg-indigo-500/25 px-2 py-0.5 text-[10px] font-bold text-indigo-300">
      {Math.round(runningJob.progressPercent)}%
    </span>
  );
});

const DownloadsNavBadge: React.FC = React.memo(() => {
  const { downloadProgress } = useEvents();
  const activeDownloads = Object.values(downloadProgress).filter(
    (d) => d.status === 'Downloading' || d.status === 'ResolvingMetadata'
  ).length;
  if (activeDownloads <= 0) return null;
  return (
    <span className="rounded-full bg-emerald-500/25 px-2 py-0.5 text-[10px] font-bold text-emerald-300">
      {activeDownloads}
    </span>
  );
});

const SidebarScanBanner: React.FC = React.memo(() => {
  const { scanProgress } = useEvents();
  if (!scanProgress) return null;
  return (
    <div className="mb-3 rounded-xl bg-indigo-500/10 border border-indigo-500/20 p-3 text-xs">
      <div className="font-semibold text-indigo-300">Scanning {scanProgress.libraryName}</div>
      <div className="mt-1 truncate text-slate-400">
        {scanProgress.current}/{scanProgress.total} · {scanProgress.file}
      </div>
    </div>
  );
});

const SidebarConnectionStatus: React.FC = React.memo(() => {
  const { connected, offline } = useEvents();
  return (
    <div className="flex items-center gap-1 text-[10px] text-slate-400">
      {offline ? (
        <WifiOff className="h-3 w-3 text-red-400" />
      ) : (
        <Wifi className={`h-3 w-3 ${connected ? 'text-emerald-400' : 'text-slate-500'}`} />
      )}
      <span className={offline ? 'text-red-300 font-medium' : ''}>
        {offline ? 'Offline' : connected ? 'Live' : 'Connecting'}
      </span>
    </div>
  );
});

const OfflineTopBanner: React.FC = React.memo(() => {
  const { offline } = useEvents();
  if (!offline) return null;
  return (
    <div className="bg-red-500/15 border-b border-red-500/30 px-6 py-2 flex flex-wrap items-center justify-between gap-2 text-xs text-red-200">
      <span className="flex items-center gap-2 font-medium">
        <WifiOff className="h-3.5 w-3.5 text-red-400 shrink-0" />
        Lumina Server is Offline — attempting to reconnect...
      </span>
      <button
        type="button"
        onClick={() => window.location.reload()}
        className="rounded-lg bg-red-500/25 hover:bg-red-500/35 px-2.5 py-1 text-[11px] font-semibold text-red-100"
      >
        Reload
      </button>
    </div>
  );
});

export const Layout: React.FC = () => {
  const { user, logout } = useAuth();
  const [search, setSearch] = useState('');
  const [liveSeries, setLiveSeries] = useState<SeriesSummaryDto[]>([]);
  const [liveItems, setLiveItems] = useState<MediaItemSummaryDto[]>([]);
  const [dropdownOpen, setDropdownOpen] = useState(false);
  const [searching, setSearching] = useState(false);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [profileOpen, setProfileOpen] = useState(false);
  const [shortcutsOpen, setShortcutsOpen] = useState(false);
  const searchBoxRef = useRef<HTMLDivElement | null>(null);
  const searchInputRef = useRef<HTMLInputElement | null>(null);
  const navigate = useNavigate();

  // Global cross-platform shortcuts (Windows/Linux Ctrl+K, macOS Cmd+K, /, ?)
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        setPaletteOpen((o) => !o);
        return;
      }
      const tag = (e.target as HTMLElement)?.tagName;
      if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return;
      if (e.key === '/') {
        e.preventDefault();
        searchInputRef.current?.focus();
      } else if (e.key === '?') {
        e.preventDefault();
        setShortcutsOpen((o) => !o);
      } else if (e.key === 'Escape') {
        setShortcutsOpen(false);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  // Live debounced fuzzy search as you type
  useEffect(() => {
    const q = search.trim();
    if (!q) {
      setLiveSeries([]);
      setLiveItems([]);
      setDropdownOpen(false);
      return;
    }

    let cancelled = false;
    setSearching(true);
    const timer = window.setTimeout(async () => {
      try {
        const [seriesRes, itemsRes] = await Promise.all([
          api.getSeries({ search: q }),
          api.getItems({ search: q })
        ]);
        if (!cancelled) {
          setLiveSeries(seriesRes.slice(0, 4));
          setLiveItems(itemsRes.slice(0, 6));
          setDropdownOpen(true);
        }
      } catch {
        // ignore transient network errors
      } finally {
        if (!cancelled) setSearching(false);
      }
    }, 150);

    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, [search]);

  useEffect(() => {
    const onDocClick = (e: MouseEvent) => {
      if (searchBoxRef.current && !searchBoxRef.current.contains(e.target as Node)) {
        setDropdownOpen(false);
      }
    };
    document.addEventListener('mousedown', onDocClick);
    return () => document.removeEventListener('mousedown', onDocClick);
  }, []);

  const handleSearch = (e: React.FormEvent) => {
    e.preventDefault();
    if (search.trim()) {
      setDropdownOpen(false);
      navigate(`/search?q=${encodeURIComponent(search.trim())}`);
    }
  };

  const navClass = ({ isActive }: { isActive: boolean }) =>
    `flex items-center gap-3 rounded-xl px-3.5 py-2.5 text-sm font-medium transition-colors ${
      isActive
        ? 'bg-indigo-600/20 text-indigo-300 border border-indigo-500/30'
        : 'text-slate-400 hover:bg-white/5 hover:text-slate-100'
    }`;

  const hasResults = liveSeries.length > 0 || liveItems.length > 0;

  return (
    <div className="h-screen overflow-hidden flex bg-obsidian text-slate-100">
      {/* Sidebar */}
      <aside className="hidden md:flex w-60 shrink-0 h-full flex-col border-r border-white/5 bg-surface/60 backdrop-blur-xl p-4 overflow-y-auto">
        <Link to="/" className="flex items-center gap-2.5 px-2 py-2 mb-6">
          <LuminaLogo size={38} />
          <div>
            <div className="font-bold tracking-tight text-white leading-none">Lumina</div>
            <div className="text-[11px] text-slate-400 mt-0.5">AI Media Server</div>
          </div>
        </Link>

        <nav className="flex-1 space-y-1">
          <NavLink to="/" end className={navClass}>
            <Home className="h-4 w-4" /> Home
          </NavLink>
          <NavLink to="/library/movies" className={navClass}>
            <Film className="h-4 w-4" /> Movies
          </NavLink>
          <NavLink to="/library/shows" className={navClass}>
            <Tv className="h-4 w-4" /> TV Shows
          </NavLink>
          <NavLink to="/collections" className={navClass}>
            <Bookmark className="h-4 w-4" /> Collections
          </NavLink>
          <NavLink to="/upscale" className={navClass}>
            <Sparkles className="h-4 w-4" />
            <span className="flex-1">Upscale Studio</span>
            <UpscaleNavBadge />
          </NavLink>
          {user?.isAdmin && (
            <NavLink to="/downloads" className={navClass}>
              <Download className="h-4 w-4" />
              <span className="flex-1">Downloads</span>
              <DownloadsNavBadge />
            </NavLink>
          )}
          <NavLink to="/settings" className={navClass}>
            <Settings className="h-4 w-4" /> Settings & LAN
          </NavLink>
        </nav>

        <SidebarScanBanner />

        <div className="mt-auto pt-3 border-t border-white/5 flex items-center justify-between gap-1">
          <button
            type="button"
            onClick={() => setProfileOpen(true)}
            title="Manage your profile"
            className="flex items-center gap-2.5 min-w-0 flex-1 rounded-xl p-1.5 -ml-1.5 hover:bg-white/10 transition-colors text-left"
          >
            <UserAvatar displayName={user?.displayName} avatarColor={user?.avatarColor} sizeClass="h-8 w-8" textClass="text-sm" />
            <div className="min-w-0">
              <div className="truncate text-xs font-semibold text-white">{user?.displayName}</div>
              <SidebarConnectionStatus />
            </div>
          </button>
          <button
            onClick={logout}
            title="Sign out"
            className="rounded-lg p-1.5 text-slate-400 hover:bg-white/10 hover:text-white"
          >
            <LogOut className="h-4 w-4" />
          </button>
        </div>
      </aside>

      {/* Main Content */}
      <div className="flex-1 flex flex-col min-w-0 min-h-0">
        <header className="sticky top-0 z-30 flex items-center justify-between gap-4 border-b border-white/5 bg-obsidian/80 backdrop-blur-xl px-6 py-3">
          <div ref={searchBoxRef} className="relative w-full max-w-lg">
            <form onSubmit={handleSearch} className="relative">
              <Search className="absolute left-3 top-1/2 -translate-y-1/2 h-4 w-4 text-slate-400" />
              <input
                ref={searchInputRef}
                type="text"
                value={search}
                onFocus={() => {
                  if (search.trim() && hasResults) setDropdownOpen(true);
                }}
                onChange={(e) => setSearch(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Escape') setDropdownOpen(false);
                }}
                placeholder="Search movies, shows, episodes..."
                className="w-full rounded-xl bg-surface border border-white/10 pl-9 pr-8 py-2 text-sm text-slate-100 placeholder-slate-500 focus:border-indigo-400 focus:outline-none"
              />
              {search && (
                <button
                  type="button"
                  onClick={() => {
                    setSearch('');
                    setDropdownOpen(false);
                  }}
                  className="absolute right-2.5 top-1/2 -translate-y-1/2 text-slate-400 hover:text-white"
                >
                  <X className="h-4 w-4" />
                </button>
              )}
            </form>

            {/* Instant Live Results Dropdown */}
            {dropdownOpen && search.trim() && (
              <div className="absolute left-0 right-0 top-12 z-50 rounded-2xl bg-surface border border-white/15 shadow-2xl overflow-hidden max-h-[70vh] overflow-y-auto">
                {!hasResults ? (
                  <div className="px-4 py-6 text-center text-xs text-slate-400">
                    {searching ? 'Searching...' : `No matches for "${search.trim()}"`}
                  </div>
                ) : (
                  <div className="divide-y divide-white/5">
                    {liveSeries.length > 0 && (
                      <div className="p-2">
                        <div className="px-2.5 py-1 text-[10px] font-semibold uppercase tracking-wider text-slate-400">
                          TV Shows
                        </div>
                        {liveSeries.map((s) => (
                          <Link
                            key={s.id}
                            to={`/series/${s.id}`}
                            onClick={() => setDropdownOpen(false)}
                            className="flex items-center gap-3 rounded-xl px-2.5 py-2 hover:bg-white/10 transition-colors"
                          >
                            <div className="h-10 w-8 rounded-md bg-card overflow-hidden shrink-0">
                              {s.posterUrl && <img src={s.posterUrl} alt={s.title} className="h-full w-full object-cover" />}
                            </div>
                            <div className="min-w-0 flex-1">
                              <div className="truncate text-sm font-semibold text-white">{s.title}</div>
                              <div className="text-[11px] text-slate-400">
                                {s.seasonCount} {s.seasonCount === 1 ? 'Season' : 'Seasons'} · {s.episodeCount} eps
                              </div>
                            </div>
                          </Link>
                        ))}
                      </div>
                    )}

                    {liveItems.length > 0 && (
                      <div className="p-2">
                        <div className="px-2.5 py-1 text-[10px] font-semibold uppercase tracking-wider text-slate-400">
                          Videos & Episodes
                        </div>
                        {liveItems.map((m) => (
                          <Link
                            key={m.id}
                            to={`/item/${m.id}`}
                            onClick={() => setDropdownOpen(false)}
                            className="flex items-center gap-3 rounded-xl px-2.5 py-2 hover:bg-white/10 transition-colors"
                          >
                            <div className="h-9 w-14 rounded-md bg-card overflow-hidden shrink-0">
                              {m.posterUrl && <img src={m.posterUrl} alt={m.title} className="h-full w-full object-cover" />}
                            </div>
                            <div className="min-w-0 flex-1">
                              <div className="truncate text-sm font-medium text-white">{m.title}</div>
                              <div className="truncate text-[11px] text-slate-400">
                                {m.seriesTitle
                                  ? `${m.seriesTitle} · S${m.seasonNumber ?? 1}E${m.episodeNumber ?? 1}`
                                  : m.folderPath || m.year || 'Movie'}
                              </div>
                            </div>
                            {m.hasUpscaledVersion && (
                              <span className="shrink-0 rounded-full bg-indigo-500/20 px-2 py-0.5 text-[10px] font-semibold text-indigo-300">
                                Upscaled
                              </span>
                            )}
                          </Link>
                        ))}
                      </div>
                    )}

                    <button
                      onClick={() => {
                        setDropdownOpen(false);
                        navigate(`/search?q=${encodeURIComponent(search.trim())}`);
                      }}
                      className="w-full py-2.5 text-center text-xs font-semibold text-indigo-300 hover:bg-indigo-500/10"
                    >
                      View all results for "{search.trim()}" →
                    </button>
                  </div>
                )}
              </div>
            )}
          </div>

          <div className="flex items-center gap-2 md:hidden">
            <Link to="/" className="p-2 text-slate-300"><Home className="h-5 w-5" /></Link>
            <Link to="/upscale" className="p-2 text-indigo-400"><Sparkles className="h-5 w-5" /></Link>
            <Link to="/settings" className="p-2 text-slate-300"><Settings className="h-5 w-5" /></Link>
          </div>
        </header>

        <main className="flex-1 overflow-y-auto">
          <OfflineTopBanner />
          <Outlet />
        </main>
      </div>

      <CommandPalette open={paletteOpen} onClose={() => setPaletteOpen(false)} />
      {profileOpen && <ProfileModal onClose={() => setProfileOpen(false)} />}
      {shortcutsOpen && (
        <div
          onClick={() => setShortcutsOpen(false)}
          className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4"
        >
          <div
            onClick={(e) => e.stopPropagation()}
            className="w-full max-w-md rounded-2xl bg-surface border border-white/15 p-6 shadow-2xl space-y-4"
          >
            <div className="flex items-center justify-between">
              <h3 className="font-semibold text-white">Keyboard Shortcuts</h3>
              <button onClick={() => setShortcutsOpen(false)} className="text-slate-400 hover:text-white">
                <X className="h-4 w-4" />
              </button>
            </div>
            <div className="grid grid-cols-2 gap-y-2 gap-x-4 text-xs">
              {[
                ['Ctrl / ⌘ + K', 'Command Palette'],
                ['/', 'Focus Search'],
                ['?', 'Show Shortcuts'],
                ['Space / K', 'Play / Pause'],
                ['← / →', 'Seek ±5s'],
                ['J / L', 'Seek ±10s'],
                ['↑ / ↓', 'Volume ±10%'],
                ['F / M', 'Fullscreen / Mute'],
                ['S', 'Skip Intro / +85s'],
                ['V / C', 'Version / Split Compare']
              ].map(([k, desc]) => (
                <div key={k} className="flex items-center justify-between gap-2">
                  <kbd className="rounded bg-obsidian border border-white/15 px-1.5 py-0.5 font-mono text-[11px] text-indigo-300">
                    {k}
                  </kbd>
                  <span className="text-slate-300 text-right">{desc}</span>
                </div>
              ))}
            </div>
          </div>
        </div>
      )}
    </div>
  );
};
