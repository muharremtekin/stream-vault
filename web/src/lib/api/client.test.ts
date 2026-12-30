import axios, { AxiosError } from 'axios';
import type { AxiosAdapter } from 'axios';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { apiClient, refreshSession } from '@/lib/api/client';
import { useAuthStore } from '@/lib/stores/auth-store';

const user = { id: 'u1', email: 'a@b.co', role: 'Free', profileCount: 0 };

/** Rejects every request with 401 unless it carries the refreshed token. */
const adapter = vi.fn<AxiosAdapter>(async (config) => {
  const response = { data: {}, statusText: '', headers: {}, config };
  if (config.headers.Authorization === 'Bearer new-access') {
    return { ...response, status: 200 };
  }
  throw new AxiosError('Unauthorized', undefined, config, undefined, {
    ...response,
    status: 401,
  });
});

function acceptRefresh() {
  return vi.spyOn(axios, 'post').mockResolvedValue({
    data: { accessToken: 'new-access', refreshToken: 'new-refresh' },
  });
}

function refreshError(status?: number) {
  const response = status && { status, data: {}, statusText: '', headers: {}, config: {} };
  return new AxiosError('rejected', undefined, undefined, undefined, response as never);
}

function rejectRefresh(status?: number) {
  return vi.spyOn(axios, 'post').mockRejectedValue(refreshError(status));
}

const stored = () => JSON.parse(localStorage.getItem('streamvault-auth')!).state;

/** Changes the shared storage the way another tab does it. */
function otherTabWrites(state: object) {
  const value = { state: { ...stored(), ...state }, version: 0 };
  localStorage.setItem('streamvault-auth', JSON.stringify(value));
}

const signedOut = { user: null, accessToken: null, refreshToken: null };

beforeEach(() => {
  apiClient.defaults.adapter = adapter;
  vi.stubGlobal('location', { href: '' });
  useAuthStore.getState().setAuth(user, 'old-access', 'old-refresh');
});

afterEach(() => {
  useAuthStore.getState().logout();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  adapter.mockClear();
});

describe('refreshSession', () => {
  it('Refresh — reddedilen token — cookie silinir', async () => {
    rejectRefresh(401);
    expect(document.cookie).toContain('sv-access-token=old-access');

    await expect(refreshSession()).rejects.toThrow('rejected');

    expect(document.cookie).not.toContain('sv-access-token');
    expect(useAuthStore.getState().refreshToken).toBeNull();
    expect(window.location.href).toBe('/login');
  });

  it('Refresh — paralel iki çağrı — tek istek', async () => {
    const post = acceptRefresh();

    const tokens = await Promise.all([refreshSession(), refreshSession()]);

    expect(tokens).toEqual(['new-access', 'new-access']);
    expect(post).toHaveBeenCalledTimes(1);
  });

  it('Refresh — kabul edilen token — cookie güncellenir', async () => {
    acceptRefresh();

    await refreshSession();

    expect(document.cookie).toContain('sv-access-token=new-access');
    expect(document.cookie).not.toContain('sv-refresh-token');
  });

  it('Refresh — istek sürerken çıkış — oturum geri gelmez', async () => {
    let respond: (value: unknown) => void = () => {};
    vi.spyOn(axios, 'post').mockReturnValue(new Promise((resolve) => (respond = resolve)));

    const refresh = refreshSession();
    await vi.waitFor(() => expect(axios.post).toHaveBeenCalled());
    useAuthStore.getState().logout();
    respond({ data: { accessToken: 'new-access', refreshToken: 'new-refresh' } });

    await expect(refresh).rejects.toThrow();
    expect(document.cookie).not.toContain('sv-access-token');
    expect(useAuthStore.getState().refreshToken).toBeNull();
  });

  it('Refresh — istek sürerken yeniden giriş — yeni oturum kapanmaz', async () => {
    let reject: (error: Error) => void = () => {};
    vi.spyOn(axios, 'post').mockReturnValue(new Promise((_, fail) => (reject = fail)));

    const refresh = refreshSession();
    await vi.waitFor(() => expect(axios.post).toHaveBeenCalled());
    useAuthStore.getState().setAuth(user, 'other-access', 'other-refresh');
    reject(refreshError(401));

    await expect(refresh).rejects.toThrow('rejected');
    expect(useAuthStore.getState().refreshToken).toBe('other-refresh');
    expect(window.location.href).toBe('');
  });

  it('Refresh — başka sekme token yenilemiş — güncel token kullanılır', async () => {
    const post = acceptRefresh();
    otherTabWrites({ refreshToken: 'from-other-tab' });

    await refreshSession();

    expect(post).toHaveBeenCalledWith(
      expect.any(String),
      { refreshToken: 'from-other-tab' },
      expect.anything()
    );
  });

  it.each([
    ['istek sınırı', 429],
    ['sunucu hatası', 502],
    ['yanıt gelmedi', undefined],
  ])('Refresh — %s — oturum açık kalır', async (_name, status) => {
    rejectRefresh(status);

    await expect(refreshSession()).rejects.toThrow('rejected');

    expect(useAuthStore.getState().refreshToken).toBe('old-refresh');
    expect(document.cookie).toContain('sv-access-token=old-access');
    expect(window.location.href).toBe('');
  });

  it('Refresh — aynı token ile başka sekme önce davranmış — onun oturumu silinmez', async () => {
    vi.spyOn(axios, 'post').mockImplementation(async () => {
      otherTabWrites({ accessToken: 'other-access', refreshToken: 'other-refresh' });
      throw refreshError(401);
    });

    await expect(refreshSession()).rejects.toThrow('rejected');

    expect(stored().refreshToken).toBe('other-refresh');
    expect(useAuthStore.getState().refreshToken).toBe('other-refresh');
    expect(document.cookie).toContain('sv-access-token');
    expect(window.location.href).toBe('');
  });

  it('Refresh — istek sürerken başka sekmede çıkış — oturum geri gelmez', async () => {
    vi.spyOn(axios, 'post').mockImplementation(async () => {
      otherTabWrites(signedOut);
      return { data: { accessToken: 'new-access', refreshToken: 'new-refresh' } };
    });

    await expect(refreshSession()).rejects.toThrow();

    expect(stored().refreshToken).toBeNull();
    expect(document.cookie).not.toContain('new-access');
  });

  describe('sekmeler arası kilit', () => {
    /** Runs `meanwhile` as the tab that holds the lock, then lets this tab in. */
    const waitFor = (meanwhile: () => void) =>
      vi.stubGlobal('navigator', {
        locks: {
          request: async (_name: string, run: () => Promise<string>) => {
            meanwhile();
            return run();
          },
        },
      });

    it('Refresh — sıra beklerken başka sekme yeniledi — ikinci istek atılmaz', async () => {
      const post = acceptRefresh();
      waitFor(() => otherTabWrites({ accessToken: 'other-access', refreshToken: 'other-refresh' }));

      await expect(refreshSession()).resolves.toBe('other-access');

      expect(post).not.toHaveBeenCalled();
    });

    it('Refresh — sıra beklerken başka hesaba geçildi — eski istek yeni hesapla gitmez', async () => {
      const post = acceptRefresh();
      waitFor(() =>
        otherTabWrites({ user: { ...user, id: 'u2' }, accessToken: 'u2-access', refreshToken: 'u2' })
      );

      await expect(refreshSession()).rejects.toThrow();

      expect(post).not.toHaveBeenCalled();
      expect(stored().refreshToken).toBe('u2');
    });
  });
});

describe('apiClient 401', () => {
  it('Refresh — paralel 401 alan istekler — tek refresh ile tekrarlanır', async () => {
    const post = acceptRefresh();

    const responses = await Promise.all([apiClient.get('/a'), apiClient.get('/b')]);

    expect(responses.map((r) => r.status)).toEqual([200, 200]);
    expect(post).toHaveBeenCalledTimes(1);
  });

  it('Refresh — paralel 401 ve reddedilen token — oturum kapanır', async () => {
    const post = rejectRefresh(401);

    const results = await Promise.allSettled([apiClient.get('/a'), apiClient.get('/b')]);

    expect(results.map((r) => r.status)).toEqual(['rejected', 'rejected']);
    expect(post).toHaveBeenCalledTimes(1);
    expect(document.cookie).not.toContain('sv-access-token');
    expect(useAuthStore.getState().accessToken).toBeNull();
    expect(window.location.href).toBe('/login');
  });

  it.each(['/api/auth/login', '/api/auth/register', '/api/auth/refresh', '/api/auth/logout'])(
    'Refresh — %s 401 döner — denenmez',
    async (url) => {
      const post = acceptRefresh();

      await expect(apiClient.post(url, {})).rejects.toThrow('Unauthorized');

      expect(post).not.toHaveBeenCalled();
      expect(window.location.href).toBe('');
    }
  );
});
