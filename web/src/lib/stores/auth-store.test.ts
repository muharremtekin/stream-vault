import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { useAuthStore } from '@/lib/stores/auth-store';

const user = { id: 'u1', email: 'a@b.co', role: 'Free', profileCount: 0 };
const reload = vi.fn();

const stored = () => JSON.parse(localStorage.getItem('streamvault-auth')!).state;

/** Changes the storage and sends the event the browser sends to the other tabs. */
function otherTabWrites(state: object) {
  const value = { state: { ...stored(), ...state }, version: 0 };
  localStorage.setItem('streamvault-auth', JSON.stringify(value));
  window.dispatchEvent(new StorageEvent('storage', { key: 'streamvault-auth' }));
}

beforeEach(() => {
  vi.stubGlobal('location', { href: '', reload });
  useAuthStore.getState().setAuth(user, 'access', 'refresh');
});

afterEach(() => {
  useAuthStore.getState().logout();
  vi.unstubAllGlobals();
  reload.mockClear();
});

describe('auth-store, birden çok sekme', () => {
  it('Store — başka sekme token yeniledi — sonraki yazma eski token’ı geri getirmez', () => {
    otherTabWrites({ accessToken: 'new-access', refreshToken: 'new-refresh' });

    useAuthStore.getState().setSubscriptionTier('Premium');

    expect(stored().refreshToken).toBe('new-refresh');
    expect(reload).not.toHaveBeenCalled();
  });

  it('Store — başka sekmede çıkış yapıldı — bu sekme de çıkar', () => {
    otherTabWrites({ user: null, accessToken: null, refreshToken: null });

    expect(useAuthStore.getState().accessToken).toBeNull();
    expect(reload).toHaveBeenCalledTimes(1);
  });
});
