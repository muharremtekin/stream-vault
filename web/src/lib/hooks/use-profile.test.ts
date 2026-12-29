import { createElement } from 'react';
import type { ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { updateProfile } from '@/lib/api/auth';
import { useProfile } from '@/lib/hooks/use-profile';
import { useAuthStore } from '@/lib/stores/auth-store';

vi.mock('@/lib/api/auth', () => ({
  getProfiles: vi.fn(async () => []),
  createProfile: vi.fn(),
  updateProfile: vi.fn(),
  deleteProfile: vi.fn(),
}));

const active = { id: 'p1', name: 'Ali', icon: 'cat', isKids: false };

function renderProfile() {
  const queryClient = new QueryClient();
  return renderHook(() => useProfile(), {
    wrapper: ({ children }: { children: ReactNode }) =>
      createElement(QueryClientProvider, { client: queryClient }, children),
  });
}

beforeEach(() => {
  useAuthStore.getState().setActiveProfile(active);
});

afterEach(() => {
  cleanup();
  useAuthStore.getState().logout();
});

describe('useProfile', () => {
  it('Silme — aktif profil — seçim temizlenir', async () => {
    const { result } = renderProfile();

    await act(() => result.current.deleteProfile('p1'));

    expect(useAuthStore.getState().activeProfile).toBeNull();
  });

  it('Silme — başka profil — seçim korunur', async () => {
    const { result } = renderProfile();

    await act(() => result.current.deleteProfile('p2'));

    expect(useAuthStore.getState().activeProfile).toEqual(active);
  });

  it('Düzenleme — aktif profil — seçim güncellenir', async () => {
    const updated = { ...active, name: 'Veli' };
    vi.mocked(updateProfile).mockResolvedValue(updated);
    const { result } = renderProfile();

    await act(() => result.current.updateProfile({ id: 'p1', data: updated }));

    expect(useAuthStore.getState().activeProfile).toEqual(updated);
  });

  it('Düzenleme — başka profil — seçim korunur', async () => {
    const other = { ...active, id: 'p2', name: 'Veli' };
    vi.mocked(updateProfile).mockResolvedValue(other);
    const { result } = renderProfile();

    await act(() => result.current.updateProfile({ id: 'p2', data: other }));

    expect(useAuthStore.getState().activeProfile).toEqual(active);
  });
});
