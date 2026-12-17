import React, { createContext, useCallback, useContext, useEffect, useState } from 'react';
import { registerUnauthorizedHandler, TOKEN_STORAGE_KEY } from '../api/client';
import { getCurrentUser, login as apiLogin } from '../api/endpoints';
import type { CreateAccessTokenRequest, CurrentUserResponse } from '../api/types';

export type RoleCategory = 'Customer' | 'Agent' | 'Support' | 'Admin';

export function normalizeRole(role: string | null | undefined): RoleCategory | null {
  if (!role) return null;
  const lower = role.toLowerCase();
  if (lower === 'customer') return 'Customer';
  if (lower === 'agent') return 'Agent';
  if (lower === 'support' || lower === 'supportemployee') return 'Support';
  if (lower === 'admin') return 'Admin';
  return null;
}

export function defaultRouteForRole(role: string | null | undefined): string {
  switch (normalizeRole(role)) {
    case 'Customer':
      return '/customer/overview';
    case 'Agent':
      return '/agent/terminal';
    case 'Support':
      return '/support/customers';
    case 'Admin':
      return '/admin/daily-totals';
    default:
      return '/login';
  }
}

interface AuthContextValue {
  user: CurrentUserResponse | null;
  token: string | null;
  loading: boolean;
  loginWithCredentials: (request: CreateAccessTokenRequest) => Promise<CurrentUserResponse>;
  logout: () => void;
  refreshUser: () => Promise<void>;
}

const AuthContext = createContext<AuthContextValue | undefined>(undefined);

export function AuthProvider({ children }: { children: React.ReactNode }) {
  const [token, setToken] = useState<string | null>(() => localStorage.getItem(TOKEN_STORAGE_KEY));
  const [user, setUser] = useState<CurrentUserResponse | null>(null);
  const [loading, setLoading] = useState<boolean>(() => Boolean(localStorage.getItem(TOKEN_STORAGE_KEY)));

  const logout = useCallback(() => {
    localStorage.removeItem(TOKEN_STORAGE_KEY);
    setToken(null);
    setUser(null);
  }, []);

  useEffect(() => {
    registerUnauthorizedHandler(logout);
    return () => registerUnauthorizedHandler(null);
  }, [logout]);

  const refreshUser = useCallback(async () => {
    const stored = localStorage.getItem(TOKEN_STORAGE_KEY);
    if (!stored) {
      setUser(null);
      setLoading(false);
      return;
    }

    try {
      const me = await getCurrentUser();
      setToken(stored);
      setUser(me);
    } catch {
      logout();
    } finally {
      setLoading(false);
    }
  }, [logout]);

  useEffect(() => {
    void refreshUser();
  }, [refreshUser]);

  const loginWithCredentials = useCallback(
    async (request: CreateAccessTokenRequest): Promise<CurrentUserResponse> => {
      const tokenResponse = await apiLogin(request);
      localStorage.setItem(TOKEN_STORAGE_KEY, tokenResponse.accessToken);
      setToken(tokenResponse.accessToken);
      const me = await getCurrentUser();
      setUser(me);
      return me;
    },
    [],
  );

  return (
    <AuthContext.Provider
      value={{
        user,
        token,
        loading,
        loginWithCredentials,
        logout,
        refreshUser,
      }}
    >
      {children}
    </AuthContext.Provider>
  );
}

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) {
    throw new Error('useAuth must be used inside AuthProvider.');
  }
  return ctx;
}
