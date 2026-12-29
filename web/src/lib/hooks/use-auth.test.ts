import { createElement } from 'react';
import type { ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { logout as logoutApi } from '@/lib/api/auth';
import { useAuth } from '@/lib/hooks/use-auth';
import { useAuthStore } from '@/lib/stores/auth-store';

vi.mock('@/lib/api/auth', () => ({ login: vi.fn(), register: vi.fn(), logout: vi.fn() }));

const user = { id: 'u1', email: 'a@b.co', role: 'Free', profileCount: 0 };

function renderAuth() {
  const queryClient = new QueryClient();
  return renderHook(() => useAuth(), {
    wrapper: ({ children }: { children: ReactNode }) =>
      createElement(QueryClientProvider, { client: queryClient }, children),
  });
}

beforeEach(() => {
  useAuthStore.getState().setAuth(user, 'access', 'refresh');
});

afterEach(() => {
  cleanup();
  useAuthStore.getState().logout();
  vi.mocked(logoutApi).mockReset();
});

describe('useAuth', () => {
  it('Çıkış — açık oturum — refresh token sunucuda iptal edilir', () => {
    vi.mocked(logoutApi).mockResolvedValue();
    const { result } = renderAuth();

    act(() => result.current.logout());

    expect(logoutApi).toHaveBeenCalledWith('refresh');
  });

  it('Çıkış — API hatası — yerel oturum yine kapanır', () => {
    vi.mocked(logoutApi).mockRejectedValue(new Error('down'));
    const { result } = renderAuth();

    act(() => result.current.logout());

    expect(useAuthStore.getState().refreshToken).toBeNull();
    expect(document.cookie).not.toContain('sv-access-token');
  });
});
