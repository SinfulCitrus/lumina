import React, { useEffect, useState } from 'react';
import { FolderOpen, FolderPlus, Loader2, X } from 'lucide-react';
import { api } from '../api';
import { FolderPickerModal } from './FolderPickerModal';
import type { LibraryDto, LibraryType, StorageNodeDto } from '../types';

export interface QuickAddLibraryModalProps {
  defaultType?: LibraryType;
  onAdded: (lib: LibraryDto) => void;
  onClose: () => void;
}

export const QuickAddLibraryModal: React.FC<QuickAddLibraryModalProps> = ({
  defaultType,
  onAdded,
  onClose
}) => {
  const [name, setName] = useState('');
  const [path, setPath] = useState('');
  const [type, setType] = useState<LibraryType>(defaultType ?? 'Movies');
  const [storageNodeId, setStorageNodeId] = useState('');
  const [storageNodes, setStorageNodes] = useState<StorageNodeDto[]>([]);
  const [presets, setPresets] = useState<{ id: string; name: string }[]>([]);
  const [autoUpscale, setAutoUpscale] = useState(false);
  const [preset, setPreset] = useState('nvenc-fast-1080p');
  const [pickerOpen, setPickerOpen] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api.getStorageNodes().then((ov) => setStorageNodes(ov.remoteNodes)).catch(() => {});
    api.getPresets().then((list) => setPresets(list)).catch(() => {});
  }, []);

  useEffect(() => {
    if (pickerOpen) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [pickerOpen, onClose]);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!path.trim()) {
      setError('Choose or enter a folder path first.');
      return;
    }
    setSaving(true);
    setError(null);
    try {
      const cleaned = path.trim().replace(/[/\\]+$/, '');
      const fallbackName = cleaned.split(/[/\\]/).filter(Boolean).pop() || 'Library';
      const created = await api.createLibrary({
        name: name.trim() || fallbackName,
        path: path.trim(),
        type,
        autoUpscaleEnabled: autoUpscale,
        defaultUpscalePreset: autoUpscale ? preset : undefined,
        storageNodeId: storageNodeId || undefined
      });
      onAdded(created);
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : 'Failed to add media library');
    } finally {
      setSaving(false);
    }
  };

  const selectedNode = storageNodes.find((s) => s.id === storageNodeId);

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4"
      onClick={onClose}
    >
      <div
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-lg rounded-2xl bg-surface border border-white/15 shadow-2xl overflow-hidden"
      >
        <div className="flex items-center justify-between gap-3 px-5 py-4 border-b border-white/10">
          <div className="flex items-center gap-2.5">
            <div className="h-8 w-8 rounded-xl bg-indigo-500/20 border border-indigo-400/30 flex items-center justify-center">
              <FolderPlus className="h-4 w-4 text-indigo-300" />
            </div>
            <div>
              <h3 className="font-semibold text-white text-sm">Add Media Folder</h3>
              <p className="text-[11px] text-slate-400">
                Choose a local or Storage Node folder and start scanning right away
              </p>
            </div>
          </div>
          <button
            type="button"
            onClick={onClose}
            className="rounded-lg p-1.5 text-slate-400 hover:bg-white/10 hover:text-white"
            aria-label="Close modal"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        <form onSubmit={handleSubmit} className="p-5 space-y-4">
          {storageNodes.length > 0 && (
            <div>
              <label className="block text-xs text-slate-400 mb-1">Storage Location</label>
              <select
                value={storageNodeId}
                onChange={(e) => {
                  setStorageNodeId(e.target.value);
                  setPath('');
                }}
                className="w-full rounded-xl bg-obsidian border border-white/10 px-3.5 py-2 text-sm text-white"
              >
                <option value="">Local Server (This PC)</option>
                {storageNodes.map((sn) => (
                  <option key={sn.id} value={sn.id}>
                    Storage Node: {sn.name}
                  </option>
                ))}
              </select>
            </div>
          )}

          <div>
            <label className="block text-xs text-slate-400 mb-1">Media Folder</label>
            <div className="flex gap-2">
              <input
                required
                value={path}
                onChange={(e) => setPath(e.target.value)}
                placeholder={
                  storageNodeId
                    ? 'Shared folder path on Storage Node'
                    : 'Folder path (e.g., D:\\Movies)'
                }
                className="flex-1 rounded-xl bg-obsidian border border-white/10 px-3.5 py-2 text-sm text-white font-mono"
              />
              <button
                type="button"
                onClick={() => setPickerOpen(true)}
                className="inline-flex items-center gap-1.5 rounded-xl bg-indigo-500/20 hover:bg-indigo-500/30 border border-indigo-400/30 px-4 py-2 text-xs font-semibold text-indigo-100 shrink-0"
              >
                <FolderOpen className="h-3.5 w-3.5" /> Browse
              </button>
            </div>
          </div>

          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <div>
              <label className="block text-xs text-slate-400 mb-1">Library Name</label>
              <input
                required
                value={name}
                onChange={(e) => setName(e.target.value)}
                placeholder="e.g., Movies or Anime"
                className="w-full rounded-xl bg-obsidian border border-white/10 px-3.5 py-2 text-sm text-white"
              />
            </div>
            <div>
              <label className="block text-xs text-slate-400 mb-1">Content Type</label>
              <select
                value={type}
                onChange={(e) => setType(e.target.value as LibraryType)}
                className="w-full rounded-xl bg-obsidian border border-white/10 px-3.5 py-2 text-sm text-white"
              >
                <option value="Movies">Movies</option>
                <option value="TvShows">TV Shows</option>
              </select>
            </div>
          </div>

          <div className="space-y-2">
            <label className="flex items-center gap-2 text-xs text-slate-300 cursor-pointer">
              <input
                type="checkbox"
                checked={autoUpscale}
                onChange={(e) => setAutoUpscale(e.target.checked)}
              />
              Auto-upscale newly scanned videos (≤ 720p)
            </label>
            {autoUpscale && presets.length > 0 && (
              <select
                value={preset}
                onChange={(e) => setPreset(e.target.value)}
                className="w-full rounded-xl bg-obsidian border border-white/10 px-3 py-1.5 text-xs text-white"
              >
                {presets.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.name}
                  </option>
                ))}
              </select>
            )}
          </div>

          {error && (
            <div className="rounded-xl bg-red-500/15 border border-red-500/30 px-3.5 py-2 text-xs text-red-200">
              {error}
            </div>
          )}

          <div className="flex items-center justify-end gap-2 pt-2 border-t border-white/10">
            <button
              type="button"
              onClick={onClose}
              className="rounded-xl px-4 py-2 text-xs font-semibold text-slate-300 hover:bg-white/10"
            >
              Cancel
            </button>
            <button
              type="submit"
              disabled={saving}
              className="inline-flex items-center gap-1.5 rounded-xl bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 px-5 py-2 text-xs font-semibold text-white"
            >
              {saving && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
              {saving ? 'Adding & Scanning...' : 'Add & Scan Library'}
            </button>
          </div>
        </form>
      </div>

      {pickerOpen && (
        <FolderPickerModal
          initialPath={path || undefined}
          storageNodeId={storageNodeId || undefined}
          storageNodeName={selectedNode?.name}
          storageNodeUrl={selectedNode?.baseUrl}
          showMediaPreview
          onClose={() => setPickerOpen(false)}
          onSelect={(chosenPath) => {
            setPath(chosenPath);
            const cleaned = chosenPath.replace(/[/\\]+$/, '');
            const base = cleaned.split(/[/\\]/).filter(Boolean).pop() || '';
            if (base && !name.trim()) {
              setName(base.charAt(0).toUpperCase() + base.slice(1));
            }
            if (!defaultType) {
              if (/\b(tv|shows?|series|anime|seasons?|cartoons?)\b/i.test(base)) {
                setType('TvShows');
              } else if (/\b(movies?|films?|cinema)\b/i.test(base)) {
                setType('Movies');
              }
            }
            setPickerOpen(false);
          }}
        />
      )}
    </div>
  );
};
