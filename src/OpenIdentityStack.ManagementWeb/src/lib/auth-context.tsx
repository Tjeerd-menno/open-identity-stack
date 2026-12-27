/* eslint-disable react-refresh/only-export-components */
import { createContext, useContext } from 'react';

export type AuthContextValue = {
  isAuthenticated: boolean;
  isLoading: boolean;
  displayName: string;
  permissions: string[];
  login: () => Promise<void>;
  logout: () => Promise<void>;
  getAccessToken: () => Promise<string | null>;
};

const AuthContext = createContext<AuthContextValue | null>(null);

export const AuthContextProvider = AuthContext.Provider;

export function useAuth(): AuthContextValue {
  const context = useContext(AuthContext);
  if (!context) {
    throw new Error('useAuth must be used within an AuthProvider');
  }

  return context;
}
