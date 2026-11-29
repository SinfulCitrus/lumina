import React, { createContext, useContext, useEffect, useState } from 'react';
import { api, getToken, setToken } from '../api';
import { applyUserTheme, getUserTheme } from '../theme';
import type { UserDto } from '../types';

interface AuthContextValue {
  user: UserDto | null;
  loading: boolean;
  loginSuccess: (token: string, user: UserDto) => void;
  updateUser: (user: UserDto) => void;
  logout: () => void;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export const AuthProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const [user, setUser] = useState<UserDto | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    const token = getToken();
    if (!token) {
      setLoading(false);
      return;
    }
    api
      .me()
      .then((u) => {
        setUser(u);
        applyUserTheme(getUserTheme(u.id), u.id);
      })
      .catch(() => setToken(null))
      .finally(() => setLoading(false));
  }, []);

  const loginSuccess = (token: string, u: UserDto) => {
    setToken(token);
    setUser(u);
    applyUserTheme(getUserTheme(u.id), u.id);
  };

  const updateUser = (u: UserDto) => setUser(u);

  const logout = () => {
    setToken(null);
    setUser(null);
  };

  return (
    <AuthContext.Provider value={{ user, loading, loginSuccess, updateUser, logout }}>
      {children}
    </AuthContext.Provider>
  );
};

export function useAuth() {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth must be used inside AuthProvider');
  return ctx;
}
