import axios from 'axios';
import type { AxiosError, InternalAxiosRequestConfig } from 'axios';

import { useAuthStore } from '@/lib/stores/auth-store';
import { API_URL } from '@/lib/utils/constants';
import { getErrorStatus } from '@/lib/utils/error';
import type { ApiError } from '@/lib/types/common';

export const apiClient = axios.create({
  baseURL: API_URL,
  timeout: 10_000,
  headers: { 'Content-Type': 'application/json' },
});

// ---------------------------------------------------------------------------
// Request interceptor: attach Bearer token + profile ID from auth store
// ---------------------------------------------------------------------------
apiClient.interceptors.request.use((config: InternalAxiosRequestConfig) => {
  const { accessToken, activeProfile } = useAuthStore.getState();

  if (accessToken) {
    config.headers.Authorization = `Bearer ${accessToken}`;
  }
  if (activeProfile) {
    config.headers['X-Profile-Id'] = activeProfile.id;
  }

  return config;
});

// ---------------------------------------------------------------------------
// Session refresh: shared by every caller, the refresh token is single-use
// ---------------------------------------------------------------------------
let pending: Promise<string> | null = null;

/**
 * Returns a new access token. When the server refuses the refresh token, the
 * session ends and the user lands on /login. Any other failure keeps the session.
 */
export function refreshSession(): Promise<string> {
  const before = useAuthStore.getState();
  pending ??= oneTabAtATime(() => doRefresh(before)).finally(() => {
    pending = null;
  });
  return pending;
}

/** Two tabs that send the same refresh token at once would lose the session. */
async function oneTabAtATime(run: () => Promise<string>): Promise<string> {
  // Browsers offer locks on HTTPS and localhost only
  if (!globalThis.navigator?.locks) return run();
  return navigator.locks.request('streamvault-refresh', run);
}

type AuthSnapshot = ReturnType<typeof useAuthStore.getState>;

async function doRefresh(before: AuthSnapshot): Promise<string> {
  // Another tab may have changed the session while this one waited
  await useAuthStore.persist.rehydrate();
  const { user, accessToken, refreshToken } = useAuthStore.getState();
  if (user?.id !== before.user?.id) {
    throw new Error('Another tab changed the account');
  }
  if (accessToken && accessToken !== before.accessToken) {
    return accessToken;
  }

  // False when the user signed out, or in again, while the request was running,
  // in this tab or in another one
  const isSameSession = async () => {
    await useAuthStore.persist.rehydrate();
    return useAuthStore.getState().refreshToken === refreshToken;
  };

  try {
    if (!refreshToken) {
      throw new Error('No refresh token available');
    }

    // Use a plain axios call (not apiClient) to avoid interceptor recursion
    const { data } = await axios.post<{
      accessToken: string;
      refreshToken: string;
    }>(`${API_URL}/api/auth/refresh`, { refreshToken }, { timeout: 10_000 });

    if (!(await isSameSession())) {
      throw new Error('The session changed during the refresh');
    }

    useAuthStore.getState().setTokens(data.accessToken, data.refreshToken);

    return data.accessToken;
  } catch (error) {
    const status = getErrorStatus(error);
    const isRefused = !refreshToken || status === 400 || status === 401;

    if (isRefused && (await isSameSession())) {
      useAuthStore.getState().logout();

      if (typeof window !== 'undefined') {
        window.location.href = '/login';
      }
    }

    throw error;
  }
}

// ---------------------------------------------------------------------------
// Response interceptor: 401 → refresh token → retry original request
// ---------------------------------------------------------------------------

/** A 401 from below this path means bad credentials, not an expired session */
const AUTH_PATH = '/api/auth/';

apiClient.interceptors.response.use(
  (response) => response,
  async (error: AxiosError<ApiError>) => {
    const originalRequest = error.config as
      | (InternalAxiosRequestConfig & { _retry?: boolean })
      | undefined;

    // Only handle 401 on non-retry requests that have config
    if (
      error.response?.status !== 401 ||
      !originalRequest ||
      originalRequest._retry ||
      originalRequest.url?.startsWith(AUTH_PATH)
    ) {
      return Promise.reject(error);
    }

    originalRequest._retry = true;
    const token = await refreshSession();
    originalRequest.headers.Authorization = `Bearer ${token}`;
    return apiClient(originalRequest);
  }
);
