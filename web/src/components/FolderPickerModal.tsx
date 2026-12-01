import React, { useEffect, useMemo, useState } from 'react';
import {
  ChevronRight,
  CornerLeftUp,
  ExternalLink,
  Film,
  Folder,
  FolderPlus,
  HardDrive,
  Loader2,
  Search,
  Sparkles,
  X
} from 'lucide-react';
import { api, formatBytes } from '../api';
import type { BrowseFsResponse, DirectoryEntryDto } from '../types';

export interface FolderPickerModalProps {
  title?: string;
  initialPath?: string;
  storageNodeId?: string;
  storageNodeName?: string;
  storageNodeUrl?: string;
  showMediaPreview?: boolean;
  onSelect: (path: string) => void;
  onClose: () => void;
}

function buildBreadcrumbs(path?: string): { label: string; fullPath: string }[] {
  if (!path) return [];
  const clean = path.replace(/[/\\]+$/, '');
  const isUnc = path.startsWith('\\\\');
  const sep = path.includes('\\') ? '\\' : '/';
  const parts = clean.split(/[/\\]+/).filter(Boolean);
  if (parts.length === 0) return path.startsWith('/') ? [{ label: '/', fullPath: '/' }] : [];

  const crumbs: { label: string; fullPath: string }[] = [];
  let acc = '';
  for (let i = 0; i < parts.length; i++) {
    const part = parts[i];
    if (i === 0) {
      if (isUnc) {
        acc = `\\\\${part}`;
      } else if (/^[a-zA-Z]:$/.test(part)) {
        acc = `${part}\\`;
      } else if (path.startsWith('/')) {
        acc = `/${part}`;
      } else {
        acc = part;
      }
    } else {
      acc = acc.endsWith('\\') || acc.endsWith('/') ? `${acc}${part}` : `${acc}${sep}${part}`;
    }
    crumbs.push({ label: part, fullPath: acc });
  }
  return crumbs;
}

export const FolderPickerModal: React.FC<FolderPickerModalProps> = ({
  title,
  initialPath,
  storageNodeId,
  storageNodeName,
  storageNodeUrl,
  showMediaPreview = true,
  onSelect,
  onClose
}) => {
  const [data, setData] = useState<BrowseFsResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [filterText, setFilterText] = useState('');
  const [manualPath, setManualPath] = useState('');
  const [showNewFolder, setShowNewFolder] = useState(false);
  const [newFolderName, setNewFolderName] = useState('');
  const [creatingFolder, setCreatingFolder] = useState(false);

  const navigate = async (targetPath?: string, fallbackToRootOnError = false) => {
    setLoading(true);
    setError(null);
    setFilterText('');
    try {
      const res = await api.browseFs(targetPath || undefined, storageNodeId || undefined);
      setData(res);
      setManualPath(res.currentPath ?? '');
    } catch (err: unknown) {
      if (fallbackToRootOnError && targetPath) {
        try {
          const root = await api.browseFs(undefined, storageNodeId || undefined);
          setData(root);
          setManualPath('');
          return;
        } catch (rootErr: unknown) {
          setError(rootErr instanceof Error ? rootErr.message : 'Failed to browse folders');
          return;
        }
      }
      setError(err instanceof Error ? err.message : 'Folder path not found or inaccessible');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void navigate(initialPath?.trim() || undefined, true);
  }, [storageNodeId, initialPath]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  const filteredDirs = useMemo(() => {
    if (!data) return [];
    const q = filterText.trim().toLowerCase();
    if (!q) return data.directories;
    return data.directories.filter(
      (d) => d.name.toLowerCase().includes(q) || d.fullPath.toLowerCase().includes(q)
    );
  }, [data, filterText]);

  const crumbs = useMemo(() => buildBreadcrumbs(data?.currentPath), [data?.currentPath]);

  const handleManualJump = (e: React.FormEvent) => {
    e.preventDefault();
    void navigate(manualPath.trim() || undefined, false);
  };

  const handleCreateFolder = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!data?.currentPath || !newFolderName.trim()) return;
    setCreatingFolder(true);
    setError(null);
    try {
      const created = await api.createDirectory(data.currentPath, newFolderName.trim(), storageNodeId || undefined);
      setNewFolderName('');
      setShowNewFolder(false);
      await navigate(created.fullPath, false);
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : 'Could not create folder');
    } finally {
      setCreatingFolder(false);
    }
  };

  const heading =
    title ?? (storageNodeName ? `Select Folder on ${storageNodeName}` : 'Select Folder on This PC');
  const rootLabel = storageNodeId ? 'Shared Roots' : 'Drives';

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4"
      onClick={onClose}
    >
      <div
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-2xl rounded-2xl bg-surface border border-white/15 shadow-2xl overflow-hidden flex flex-col max-h-[88vh]"
      >
        {/* Header */}
        <div className="flex items-center justify-between gap-3 px-5 py-4 border-b border-white/10">
          <div className="flex items-center gap-2.5 min-w-0">
            <div className="h-8 w-8 rounded-xl bg-indigo-500/20 border border-indigo-400/30 flex items-center justify-center shrink-0">
              <Folder className="h-4 w-4 text-indigo-300" />
            </div>
            <div className="min-w-0">
              <h3 className="font-semibold text-white text-sm truncate">{heading}</h3>
              <p className="text-[11px] text-slate-400 truncate">
                {storageNodeId
                  ? 'Browse shared roots or jump to a subfolder inside them'
                  : 'Pick an existing folder, jump by path, or create a new subfolder'}
              </p>
            </div>
          </div>
          <button
            type="button"
            onClick={onClose}
            className="rounded-lg p-1.5 text-slate-400 hover:bg-white/10 hover:text-white"
            aria-label="Close folder picker"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        {/* Body */}
        <div className="p-5 space-y-3 overflow-y-auto flex-1">
          {/* Quick-Access Shortcuts */}
          {((data?.shortcuts && data.shortcuts.length > 0) || data?.currentPath) && (
            <div className="flex flex-wrap items-center gap-1.5">
              <button
                type="button"
                onClick={() => void navigate(undefined, false)}
                className={`inline-flex items-center gap-1 rounded-lg px-2.5 py-1 text-[11px] font-medium border transition-colors ${
                  !data?.currentPath
                    ? 'bg-indigo-600/25 border-indigo-400/40 text-indigo-200'
                    : 'bg-obsidian/80 border-white/10 text-slate-300 hover:bg-white/10'
                }`}
              >
                <HardDrive className="h-3 w-3" /> {rootLabel}
              </button>
              {data?.shortcuts?.map((sc: DirectoryEntryDto) => {
                const active =
                  data.currentPath?.toLowerCase() === sc.fullPath.toLowerCase();
                return (
                  <button
                    key={sc.fullPath}
                    type="button"
                    onClick={() => void navigate(sc.fullPath, false)}
                    className={`inline-flex items-center gap-1 rounded-lg px-2.5 py-1 text-[11px] font-medium border transition-colors ${
                      active
                        ? 'bg-indigo-600/25 border-indigo-400/40 text-indigo-200'
                        : 'bg-obsidian/80 border-white/10 text-slate-300 hover:bg-white/10'
                    }`}
                  >
                    <Folder className="h-3 w-3 text-amber-400" /> {sc.name}
                  </button>
                );
              })}
            </div>
          )}

          {/* Direct Path Jump + Breadcrumbs */}
          <form onSubmit={handleManualJump} className="flex gap-2">
            <input
              value={manualPath}
              onChange={(e) => setManualPath(e.target.value)}
              placeholder={
                storageNodeId
                  ? 'Type or paste a path on this Storage Node...'
                  : 'Type or paste a folder path (e.g., D:\\Movies)...'
              }
              className="flex-1 rounded-xl bg-obsidian border border-white/15 px-3 py-1.5 text-xs text-white font-mono focus:border-indigo-400 focus:outline-none"
            />
            <button
              type="submit"
              className="rounded-xl bg-white/10 hover:bg-white/20 px-3 py-1.5 text-xs font-semibold text-white shrink-0"
            >
              Go
            </button>
          </form>

          {crumbs.length > 0 && (
            <div className="flex flex-wrap items-center gap-1 text-xs text-slate-400 bg-obsidian/50 border border-white/5 rounded-xl px-3 py-1.5">
              <button
                type="button"
                onClick={() => void navigate(undefined, false)}
                className="hover:text-white font-medium"
              >
                {rootLabel}
              </button>
              {crumbs.map((c, idx) => (
                <React.Fragment key={c.fullPath}>
                  <ChevronRight className="h-3.5 w-3.5 text-slate-600 shrink-0" />
                  <button
                    type="button"
                    onClick={() => void navigate(c.fullPath, false)}
                    className={`truncate max-w-[180px] ${
                      idx === crumbs.length - 1
                        ? 'text-indigo-300 font-semibold'
                        : 'hover:text-white'
                    }`}
                  >
                    {c.label}
                  </button>
                </React.Fragment>
              ))}
            </div>
          )}

          {/* Search Filter & New Folder Actions */}
          <div className="flex flex-wrap items-center gap-2">
            <div className="relative flex-1 min-w-[180px]">
              <Search className="h-3.5 w-3.5 text-slate-400 absolute left-3 top-1/2 -translate-y-1/2" />
              <input
                value={filterText}
                onChange={(e) => setFilterText(e.target.value)}
                placeholder="Filter folders in current view..."
                className="w-full rounded-xl bg-obsidian border border-white/10 pl-8 pr-3 py-1.5 text-xs text-white focus:border-indigo-400 focus:outline-none"
              />
            </div>
            {data?.currentPath && (
              <button
                type="button"
                onClick={() => {
                  setShowNewFolder((s) => !s);
                  setNewFolderName('');
                }}
                className="inline-flex items-center gap-1.5 rounded-xl bg-white/10 hover:bg-white/20 px-3 py-1.5 text-xs font-semibold text-white"
              >
                <FolderPlus className="h-3.5 w-3.5 text-emerald-300" /> New Folder
              </button>
            )}
          </div>

          {/* Inline New Folder Creator */}
          {showNewFolder && data?.currentPath && (
            <form
              onSubmit={handleCreateFolder}
              className="flex items-center gap-2 rounded-xl bg-emerald-500/10 border border-emerald-500/30 p-2.5"
            >
              <input
                autoFocus
                required
                value={newFolderName}
                onChange={(e) => setNewFolderName(e.target.value)}
                placeholder="New subfolder name (e.g., 4K Movies)"
                className="flex-1 rounded-lg bg-obsidian border border-white/15 px-3 py-1.5 text-xs text-white focus:border-emerald-400 focus:outline-none"
              />
              <button
                type="submit"
                disabled={creatingFolder}
                className="rounded-lg bg-emerald-600 hover:bg-emerald-500 px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50"
              >
                {creatingFolder ? 'Creating...' : 'Create & Open'}
              </button>
              <button
                type="button"
                onClick={() => setShowNewFolder(false)}
                className="rounded-lg px-2.5 py-1.5 text-xs text-slate-300 hover:bg-white/10"
              >
                Cancel
              </button>
            </form>
          )}

          {error && (
            <div className="rounded-xl bg-red-500/15 border border-red-500/30 px-3.5 py-2.5 text-xs text-red-200">
              {error}
            </div>
          )}

          {/* Directory Listing */}
          <div className="rounded-xl bg-obsidian/60 border border-white/10 max-h-72 overflow-y-auto divide-y divide-white/5">
            {loading ? (
              <div className="flex items-center justify-center gap-2 py-10 text-xs text-slate-400">
                <Loader2 className="h-4 w-4 animate-spin text-indigo-400" /> Loading folders...
              </div>
            ) : (
              <>
                {data?.currentPath && (
                  <button
                    type="button"
                    onClick={() => void navigate(data.parentPath, false)}
                    className="w-full flex items-center gap-2.5 text-left px-3.5 py-2.5 text-xs text-slate-300 hover:bg-white/5"
                  >
                    <CornerLeftUp className="h-3.5 w-3.5 text-slate-400 shrink-0" />
                    <span>.. (Up to {data.parentPath ? data.parentPath : rootLabel})</span>
                  </button>
                )}

                {filteredDirs.length === 0 ? (
                  <div className="p-6 text-center space-y-2">
                    <div className="text-xs text-slate-400">
                      {storageNodeId && !data?.currentPath
                        ? `No shared folders configured on ${storageNodeName || 'this Storage Node'} yet.`
                        : filterText.trim()
                        ? `No folders match "${filterText}".`
                        : 'No subfolders inside this directory.'}
                    </div>
                    {storageNodeId && !data?.currentPath && storageNodeUrl && (
                      <a
                        href={storageNodeUrl}
                        target="_blank"
                        rel="noreferrer"
                        className="inline-flex items-center gap-1.5 rounded-lg bg-sky-500/20 border border-sky-400/30 px-3 py-1.5 text-xs font-semibold text-sky-200 hover:bg-sky-500/30"
                      >
                        <ExternalLink className="h-3.5 w-3.5" /> Share a folder on {storageNodeName || 'Node'}
                      </a>
                    )}
                  </div>
                ) : (
                  filteredDirs.map((d) => {
                    const pct =
                      d.freeBytes != null && d.totalBytes && d.totalBytes > 0
                        ? Math.round(((d.totalBytes - d.freeBytes) / d.totalBytes) * 100)
                        : null;
                    return (
                      <div
                        key={d.fullPath}
                        className="group flex items-center justify-between gap-2 px-3.5 py-2.5 hover:bg-white/5 transition-colors"
                      >
                        <button
                          type="button"
                          onClick={() => void navigate(d.fullPath, false)}
                          className="flex-1 min-w-0 flex items-center gap-2.5 text-left"
                        >
                          {d.isDrive ? (
                            <HardDrive className="h-4 w-4 text-sky-400 shrink-0" />
                          ) : (
                            <Folder className="h-4 w-4 text-amber-400 shrink-0" />
                          )}
                          <div className="min-w-0 flex-1">
                            <div className="text-xs font-medium text-slate-100 truncate">{d.name}</div>
                            {d.freeBytes != null && d.totalBytes != null && (
                              <div className="mt-1 flex items-center gap-2">
                                <div className="h-1.5 w-24 rounded-full bg-white/10 overflow-hidden">
                                  <div
                                    className="h-full bg-gradient-to-r from-sky-400 to-emerald-400"
                                    style={{ width: `${pct ?? 0}%` }}
                                  />
                                </div>
                                <span className="text-[10px] text-slate-400">
                                  {formatBytes(d.freeBytes)} free / {formatBytes(d.totalBytes)}
                                </span>
                              </div>
                            )}
                          </div>
                          {d.videoCount !== undefined && d.videoCount !== null && d.videoCount > 0 && (
                            <span className="inline-flex items-center gap-1 rounded-full bg-indigo-500/20 border border-indigo-400/30 px-2 py-0.5 text-[10px] font-medium text-indigo-200 shrink-0">
                              <Film className="h-2.5 w-2.5" /> {d.videoCount}
                            </span>
                          )}
                        </button>

                        {(!d.isDrive || storageNodeId) && (
                          <button
                            type="button"
                            onClick={() => onSelect(d.fullPath)}
                            className="shrink-0 rounded-lg bg-white/10 hover:bg-indigo-600 px-2.5 py-1 text-[11px] font-semibold text-slate-200 hover:text-white opacity-85 group-hover:opacity-100 transition-all"
                          >
                            Select
                          </button>
                        )}
                      </div>
                    );
                  })
                )}
              </>
            )}
          </div>

          {/* Current Folder Media Preview */}
          {showMediaPreview && data?.currentPath && (() => {
            const videoCount = data.currentVideoCount ?? 0;
            return (
              <div className="rounded-xl bg-obsidian/70 border border-white/10 px-3.5 py-2.5 text-xs space-y-1.5">
                <div className="flex items-center justify-between gap-2">
                  <span className="inline-flex items-center gap-1.5 font-medium text-slate-200">
                    <Sparkles className="h-3.5 w-3.5 text-indigo-400" />
                    {videoCount > 0
                      ? `${videoCount} video file${videoCount === 1 ? '' : 's'} detected directly in this folder`
                      : 'No videos directly in this folder (subfolders will also be scanned)'}
                  </span>
                </div>
                {data.sampleVideos && data.sampleVideos.length > 0 && (
                  <div className="flex flex-wrap gap-1.5">
                    {data.sampleVideos.map((v) => (
                      <span
                        key={v}
                        className="rounded-md bg-white/5 border border-white/10 px-2 py-0.5 text-[10px] font-mono text-slate-300 truncate max-w-[220px]"
                      >
                        {v}
                      </span>
                    ))}
                    {videoCount > data.sampleVideos.length && (
                      <span className="text-[10px] text-slate-400 self-center">
                        +{videoCount - data.sampleVideos.length} more
                      </span>
                    )}
                  </div>
                )}
              </div>
            );
          })()}
        </div>

        {/* Footer */}
        <div className="flex items-center justify-between gap-3 px-5 py-3.5 border-t border-white/10 bg-obsidian/40">
          <div className="text-[11px] font-mono text-slate-400 truncate">
            {data?.currentPath || `Open a folder or click Select on a ${rootLabel.toLowerCase()} entry`}
          </div>
          <div className="flex items-center gap-2 shrink-0">
            <button
              type="button"
              onClick={onClose}
              className="rounded-xl px-3.5 py-2 text-xs font-semibold text-slate-300 hover:bg-white/10"
            >
              Cancel
            </button>
            <button
              type="button"
              disabled={!data?.currentPath}
              onClick={() => data?.currentPath && onSelect(data.currentPath)}
              className="rounded-xl bg-indigo-600 hover:bg-indigo-500 disabled:opacity-40 disabled:cursor-not-allowed px-4 py-2 text-xs font-semibold text-white"
            >
              Use Current Folder
            </button>
          </div>
        </div>
      </div>
    </div>
  );
};
