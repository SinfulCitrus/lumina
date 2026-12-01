import React, { useCallback, useEffect, useState } from 'react';
import { api } from '../api';
import { LuminaLogo } from '../components/LuminaLogo';
import { ServerOfflineState } from '../components/ServerOfflineState';
import { UserAvatar } from '../components/UserAvatar';
import { useAuth } from '../context/AuthContext';
import type { AuthStatusResponse } from '../types';

export const LoginPage: React.FC = () => {
  const { loginSuccess } = useAuth();
  const [status, setStatus] = useState<AuthStatusResponse | null>(null);
  const [offline, setOffline] = useState(false);
  const [username, setUsername] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [serverName, setServerName] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const loadStatus = useCallback(() => {
    api
      .getAuthStatus()
      .then((s) => {
        setStatus(s);
        setOffline(false);
        setServerName(s.serverName);
        if (s.profiles.length === 1) setUsername(s.profiles[0].username);
      })
      .catch(() => setOffline(true));
  }, []);

  useEffect(() => {
    loadStatus();
  }, [loadStatus]);

  useEffect(() => {
    if (!offline) return;
    const onOnline = () => loadStatus();
    window.addEventListener('online', onOnline);
    const t = window.setInterval(loadStatus, 5000);
    return () => {
      window.removeEventListener('online', onOnline);
      window.clearInterval(t);
    };
  }, [offline, loadStatus]);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const resp = status?.needsSetup
        ? await api.setup({ username, displayName: displayName || username, password, serverName })
        : await api.login(username, password);
      loginSuccess(resp.token, resp.user);
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : 'Authentication failed');
    } finally {
      setBusy(false);
    }
  };

  if (!status && offline) {
    return <ServerOfflineState fullScreen onRetry={loadStatus} />;
  }

  if (!status) {
    return (
      <div className="min-h-screen flex items-center justify-center bg-obsidian text-slate-400">
        Connecting to Lumina Server...
      </div>
    );
  }

  return (
    <div className="min-h-screen flex items-center justify-center bg-obsidian px-4 py-12 relative overflow-hidden">
      <div className="pointer-events-none absolute -top-40 -left-40 h-96 w-96 rounded-full bg-indigo-600/20 blur-3xl" />
      <div className="pointer-events-none absolute -bottom-40 -right-40 h-96 w-96 rounded-full bg-fuchsia-600/20 blur-3xl" />

      <div className="relative w-full max-w-md rounded-2xl bg-surface/90 backdrop-blur-xl border border-white/10 p-8 shadow-2xl">
        <div className="flex flex-col items-center text-center mb-6">
          <LuminaLogo size={56} className="mb-3" />
          <h1 className="text-2xl font-bold text-white">
            {status.needsSetup ? 'Welcome to Lumina' : status.serverName}
          </h1>
          <p className="mt-1 text-sm text-slate-400">
            {status.needsSetup
              ? 'Create your admin profile to start hosting your local media library.'
              : 'Select your profile or sign in to continue.'}
          </p>
        </div>

        {!status.needsSetup && status.profiles.length > 0 && (
          <div className="mb-5 flex flex-wrap justify-center gap-3">
            {status.profiles.map((p) => (
              <button
                key={p.id}
                type="button"
                onClick={() => setUsername(p.username)}
                className={`flex flex-col items-center gap-1.5 rounded-xl px-3 py-2 border transition-all ${
                  username === p.username
                    ? 'border-indigo-400 bg-indigo-500/15'
                    : 'border-white/5 bg-card/50 hover:border-white/20'
                }`}
              >
                <UserAvatar displayName={p.displayName} avatarColor={p.avatarColor} sizeClass="h-11 w-11" textClass="text-lg" />
                <span className="text-xs font-medium text-slate-200">{p.displayName}</span>
              </button>
            ))}
          </div>
        )}

        <form onSubmit={handleSubmit} className="space-y-4">
          {status.needsSetup && (
            <div>
              <label className="block text-xs font-medium text-slate-400 mb-1">Server Name</label>
              <input
                type="text"
                value={serverName}
                onChange={(e) => setServerName(e.target.value)}
                className="w-full rounded-xl bg-obsidian border border-white/10 px-3.5 py-2.5 text-sm text-white focus:border-indigo-400 focus:outline-none"
                placeholder="Home Cinema"
              />
            </div>
          )}

          <div>
            <label className="block text-xs font-medium text-slate-400 mb-1">Username</label>
            <input
              type="text"
              required
              value={username}
              onChange={(e) => setUsername(e.target.value)}
              className="w-full rounded-xl bg-obsidian border border-white/10 px-3.5 py-2.5 text-sm text-white focus:border-indigo-400 focus:outline-none"
              placeholder="admin"
            />
          </div>

          {status.needsSetup && (
            <div>
              <label className="block text-xs font-medium text-slate-400 mb-1">Display Name</label>
              <input
                type="text"
                value={displayName}
                onChange={(e) => setDisplayName(e.target.value)}
                className="w-full rounded-xl bg-obsidian border border-white/10 px-3.5 py-2.5 text-sm text-white focus:border-indigo-400 focus:outline-none"
                placeholder="Your Name"
              />
            </div>
          )}

          <div>
            <label className="block text-xs font-medium text-slate-400 mb-1">Password</label>
            <input
              type="password"
              required
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              className="w-full rounded-xl bg-obsidian border border-white/10 px-3.5 py-2.5 text-sm text-white focus:border-indigo-400 focus:outline-none"
              placeholder="••••••••"
            />
          </div>

          {error && (
            <div className="rounded-lg bg-red-500/15 border border-red-500/30 px-3 py-2 text-xs text-red-300">
              {error}
            </div>
          )}

          <button
            type="submit"
            disabled={busy}
            className="w-full rounded-xl bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 py-2.5 text-sm font-semibold text-white shadow-lg shadow-indigo-600/30 transition-colors"
          >
            {busy ? 'Please wait...' : status.needsSetup ? 'Create Admin & Launch' : 'Sign In'}
          </button>
        </form>
      </div>
    </div>
  );
};
