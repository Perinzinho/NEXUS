import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { api, tokenStore } from './api';

export type AdminUser = { id: string; name: string; email: string; role: string; lastLoginAt?: string | null; createdAt?: string };

type AuthState = {
  user: AdminUser | null;
  loading: boolean;
  login: (email: string, password: string) => Promise<void>;
  logout: () => void;
};

const AuthContext = createContext<AuthState | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<AdminUser | null>(null);
  const [loading, setLoading] = useState(true);

  const logout = useCallback(() => {
    tokenStore.clear();
    setUser(null);
  }, []);

  useEffect(() => {
    let alive = true;
    if (!tokenStore.get()) {
      setLoading(false);
      return;
    }
    api<{ user: AdminUser }>('/auth/me')
      .then((res) => { if (alive) setUser(res.user); })
      .catch(() => { if (alive) { tokenStore.clear(); setUser(null); } })
      .finally(() => { if (alive) setLoading(false); });
    const onUnauthorized = () => setUser(null);
    window.addEventListener('nexus:unauthorized', onUnauthorized);
    return () => { alive = false; window.removeEventListener('nexus:unauthorized', onUnauthorized); };
  }, []);

  const login = useCallback(async (email: string, password: string) => {
    const res = await api<{ token: string; expiresAt: string; user: AdminUser }>('/auth/login', {
      method: 'POST',
      body: { email, password },
      auth: false,
    });
    tokenStore.set(res.token);
    setUser(res.user);
  }, []);

  const value = useMemo(() => ({ user, loading, login, logout }), [user, loading, login, logout]);
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthState {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth precisa estar dentro de AuthProvider');
  return ctx;
}
