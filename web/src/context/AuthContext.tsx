import React, { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { api, getToken, isOfflineError, setToken } from '../api';
import { applyUserTheme, getUserTheme } from '../theme';
import type { UserDto } from '../types';

interface AuthContextValue {
  user: UserDto | null;
  loading: boolean;
  serverOffline: boolean;
  retryAuth: () => void;
  loginSuccess: (token: string, user: UserDto) => void;
  updateUser: (user: UserDto) => void;
  logout: () => void;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export const AuthProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const [user, setUser] = useState<UserDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [serverOffline, setServerOffline] = useState(false);
  const hasUserRef = useRef(false);
  hasUserRef.current = Boolean(user);

  const checkAuth = useCallback(() => {
    const token = getToken();
    if (!token) {
      setServerOffline(false);
      setLoading(false);
      return;
    }

    setLoading((prev) => prev || !hasUserRef.current);
    api
      .me()
      .then((u) => {
        setUser(u);
        setServerOffline(false);
        applyUserTheme(getUserTheme(u.id), u.id);
      })
      .catch((err) => {
        if (isOfflineError(err)) {
          setServerOffline(true);
        } else {
          setServerOffline(false);
          setToken(null);
          setUser(null);
        }
      })
      .finally(() => setLoading(false));
  }, []);

  useEffect(() => {
    checkAuth();
  }, [checkAuth]);

  // Stepped visibility-gated offline retry backoff: 5s -> 10s -> 20s -> 30s
  useEffect(() => {
    if (!serverOffline) return;
    let delayMs = 5000;
    let timerId: number | null = null;
    let cancelled = false;

    const scheduleNext = () => {
      if (cancelled) return;
      timerId = window.setTimeout(() => {
        if (cancelled) return;
        if (!document.hidden) {
          checkAuth();
        }
        delayMs = Math.min(30000, delayMs * 2);
        scheduleNext();
      }, delayMs);
    };

    const onWake = () => {
      if (!document.hidden) {
        delayMs = 5000;
        checkAuth();
      }
    };

    window.addEventListener('online', onWake);
    document.addEventListener('visibilitychange', onWake);
    scheduleNext();

    return () => {
      cancelled = true;
      if (timerId !== null) window.clearTimeout(timerId);
      window.removeEventListener('online', onWake);
      document.removeEventListener('visibilitychange', onWake);
    };
  }, [serverOffline, checkAuth]);

  const loginSuccess = useCallback((token: string, u: UserDto) => {
    setToken(token);
    setUser(u);
    setServerOffline(false);
    applyUserTheme(getUserTheme(u.id), u.id);
  }, []);

  const updateUser = useCallback((u: UserDto) => setUser(u), []);

  const logout = useCallback(() => {
    setToken(null);
    setUser(null);
    setServerOffline(false);
  }, []);

  const value = useMemo<AuthContextValue>(
    () => ({
      user,
      loading,
      serverOffline,
      retryAuth: checkAuth,
      loginSuccess,
      updateUser,
      logout
    }),
    [user, loading, serverOffline, checkAuth, loginSuccess, updateUser, logout]
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
};

export function useAuth() {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth must be used inside AuthProvider');
  return ctx;
}
