import React, { useState } from 'react';
import { LogOut, Save, X } from 'lucide-react';
import { api } from '../api';
import { useAuth } from '../context/AuthContext';
import { applyUserTheme, CINEMA_THEMES, getUserTheme, type CinemaThemeId } from '../theme';
import { AVATAR_OPTIONS, formatAvatarSpec, parseAvatarSpec, UserAvatar } from './UserAvatar';

const AVATAR_COLORS = ['#6366f1', '#ec4899', '#10b981', '#f59e0b', '#3b82f6', '#8b5cf6', '#ef4444', '#14b8a6'];

export const ProfileModal: React.FC<{ onClose: () => void }> = ({ onClose }) => {
  const { user, updateUser, logout } = useAuth();
  const initial = parseAvatarSpec(user?.avatarColor);
  const [displayName, setDisplayName] = useState(user?.displayName || '');
  const [avatarColor, setAvatarColor] = useState(initial.color);
  const [avatarIcon, setAvatarIcon] = useState(initial.iconId);
  const [theme, setTheme] = useState<CinemaThemeId>(() => getUserTheme(user?.id));
  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [saving, setSaving] = useState(false);
  const [msg, setMsg] = useState<string | null>(null);
  const [err, setErr] = useState<string | null>(null);

  if (!user) return null;

  const combinedAvatar = formatAvatarSpec(avatarColor, avatarIcon);

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    setMsg(null);
    setErr(null);
    try {
      const updated = await api.updateMe({
        displayName: displayName.trim() || user.displayName,
        avatarColor: combinedAvatar,
        ...(newPassword ? { currentPassword, newPassword } : {})
      });
      updateUser(updated);
      setCurrentPassword('');
      setNewPassword('');
      setMsg('Profile updated!');
    } catch (e: unknown) {
      setErr(e instanceof Error ? e.message : 'Failed to update profile');
    } finally {
      setSaving(false);
    }
  };

  return (
    <div
      onClick={onClose}
      className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4"
    >
      <div
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-md rounded-2xl bg-surface border border-white/10 shadow-2xl overflow-hidden"
      >
        <div className="flex items-center justify-between px-6 py-4 border-b border-white/10">
          <h2 className="text-lg font-semibold text-white">Your Profile</h2>
          <button onClick={onClose} className="rounded-lg p-1 text-slate-400 hover:bg-white/10 hover:text-white">
            <X className="h-5 w-5" />
          </button>
        </div>

        <form onSubmit={handleSave} className="p-6 space-y-5">
          <div className="flex items-center gap-4">
            <UserAvatar
              displayName={displayName || user.username}
              avatarColor={combinedAvatar}
              sizeClass="h-14 w-14 shadow-lg"
              textClass="text-2xl"
            />
            <div>
              <div className="text-sm font-bold text-white">{displayName || user.username}</div>
              <div className="text-xs text-slate-400">
                @{user.username} · {user.isAdmin ? 'Admin' : 'Member'}
              </div>
            </div>
          </div>

          <div>
            <label className="block text-xs text-slate-400 mb-1">Display Name</label>
            <input
              value={displayName}
              onChange={(e) => setDisplayName(e.target.value)}
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3.5 py-2 text-sm text-white focus:border-indigo-400 focus:outline-none"
            />
          </div>

          <div>
            <label className="block text-xs text-slate-400 mb-2">Avatar Icon</label>
            <div className="grid grid-cols-6 gap-2">
              {AVATAR_OPTIONS.map((opt) => {
                const active = avatarIcon === opt.id;
                return (
                  <button
                    key={opt.id || 'initial'}
                    type="button"
                    onClick={() => setAvatarIcon(opt.id)}
                    title={opt.label}
                    className={`h-10 rounded-xl flex items-center justify-center text-lg border transition-all ${
                      active
                        ? 'border-indigo-400 bg-indigo-500/25 scale-105'
                        : 'border-white/10 bg-obsidian/70 hover:border-white/30'
                    }`}
                  >
                    {opt.emoji || (displayName || user.username).slice(0, 1).toUpperCase()}
                  </button>
                );
              })}
            </div>
          </div>

          <div>
            <label className="block text-xs text-slate-400 mb-2">Avatar Color</label>
            <div className="flex flex-wrap gap-2">
              {AVATAR_COLORS.map((color) => (
                <button
                  key={color}
                  type="button"
                  onClick={() => setAvatarColor(color)}
                  style={{ backgroundColor: color }}
                  className={`h-7 w-7 rounded-full transition-transform ${
                    avatarColor === color ? 'scale-110 ring-2 ring-white ring-offset-2 ring-offset-surface' : 'opacity-75 hover:opacity-100'
                  }`}
                />
              ))}
            </div>
          </div>

          <div>
            <label className="block text-xs text-slate-400 mb-2">Cinema Theme</label>
            <div className="grid grid-cols-2 gap-2">
              {CINEMA_THEMES.map((t) => (
                <button
                  key={t.id}
                  type="button"
                  onClick={() => {
                    setTheme(t.id);
                    applyUserTheme(t.id, user.id);
                  }}
                  className={`flex items-center gap-2 rounded-xl px-3 py-2 text-xs font-medium border transition-all ${
                    theme === t.id
                      ? 'border-indigo-400 bg-indigo-500/15 text-white'
                      : 'border-white/10 bg-obsidian/70 text-slate-300 hover:border-white/25'
                  }`}
                >
                  <span
                    className="h-4 w-4 rounded-full border border-white/20 shrink-0"
                    style={{ background: `linear-gradient(135deg, ${t.bg} 50%, ${t.accent} 50%)` }}
                  />
                  <span className="truncate">{t.label}</span>
                </button>
              ))}
            </div>
          </div>

          <div className="pt-3 border-t border-white/10 space-y-3">
            <div className="text-xs font-semibold text-slate-300">Change Password (optional)</div>
            <input
              type="password"
              value={currentPassword}
              onChange={(e) => setCurrentPassword(e.target.value)}
              placeholder="Current password"
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3.5 py-2 text-xs text-white"
            />
            <input
              type="password"
              value={newPassword}
              onChange={(e) => setNewPassword(e.target.value)}
              placeholder="New password"
              className="w-full rounded-xl bg-obsidian border border-white/15 px-3.5 py-2 text-xs text-white"
            />
          </div>

          {msg && <div className="rounded-lg bg-emerald-500/15 border border-emerald-500/30 px-3 py-2 text-xs text-emerald-300">{msg}</div>}
          {err && <div className="rounded-lg bg-red-500/15 border border-red-500/30 px-3 py-2 text-xs text-red-300">{err}</div>}

          <div className="flex items-center justify-between pt-2">
            <button
              type="button"
              onClick={() => {
                onClose();
                logout();
              }}
              className="inline-flex items-center gap-1.5 rounded-xl bg-white/5 hover:bg-red-500/20 hover:text-red-300 px-3.5 py-2 text-xs font-semibold text-slate-300"
            >
              <LogOut className="h-3.5 w-3.5" /> Switch Profile / Sign Out
            </button>
            <button
              type="submit"
              disabled={saving}
              className="inline-flex items-center gap-1.5 rounded-xl bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 px-4 py-2 text-xs font-semibold text-white"
            >
              <Save className="h-3.5 w-3.5" /> {saving ? 'Saving...' : 'Save'}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
};
