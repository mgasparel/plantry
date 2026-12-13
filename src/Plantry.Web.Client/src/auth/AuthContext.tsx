import { createContext, useContext, type ReactNode } from 'react';
import { useNavigate } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  authApi,
  type JoinRequest,
  type LoginRequest,
  type RegisterRequest,
  type SessionResponse,
} from '../api/client';

export const AUTH_SESSION_QUERY_KEY = ['auth', 'session'] as const;

interface AuthContextValue {
  session: SessionResponse | undefined;
  isLoading: boolean;
  login: (req: LoginRequest) => Promise<SessionResponse>;
  register: (req: RegisterRequest) => Promise<SessionResponse>;
  join: (req: JoinRequest) => Promise<SessionResponse>;
  logout: () => Promise<void>;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient();
  const navigate = useNavigate();

  const sessionQuery = useQuery({
    queryKey: AUTH_SESSION_QUERY_KEY,
    queryFn: authApi.getSession,
    staleTime: 60_000,
    retry: false,
  });

  const loginMutation = useMutation({
    mutationFn: authApi.login,
    onSuccess: (data) => {
      queryClient.setQueryData(AUTH_SESSION_QUERY_KEY, data);
      void queryClient.invalidateQueries({ queryKey: ['shell'] });
    },
  });

  const registerMutation = useMutation({
    mutationFn: authApi.register,
    onSuccess: (data) => {
      queryClient.setQueryData(AUTH_SESSION_QUERY_KEY, data);
      void queryClient.invalidateQueries({ queryKey: ['shell'] });
    },
  });

  const joinMutation = useMutation({
    mutationFn: authApi.join,
    onSuccess: (data) => {
      queryClient.setQueryData(AUTH_SESSION_QUERY_KEY, data);
      void queryClient.invalidateQueries({ queryKey: ['shell'] });
    },
  });

  const logoutMutation = useMutation({
    mutationFn: authApi.logout,
    onSuccess: async () => {
      queryClient.clear();
      const anonSession = await authApi.getSession();
      queryClient.setQueryData(AUTH_SESSION_QUERY_KEY, anonSession);
      navigate('/login', { replace: true, state: null });
    },
  });

  return (
    <AuthContext.Provider
      value={{
        session: sessionQuery.data,
        isLoading: sessionQuery.isLoading,
        login: loginMutation.mutateAsync,
        register: registerMutation.mutateAsync,
        join: joinMutation.mutateAsync,
        logout: logoutMutation.mutateAsync,
      }}
    >
      {children}
    </AuthContext.Provider>
  );
}

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth must be used inside AuthProvider');
  return ctx;
}
