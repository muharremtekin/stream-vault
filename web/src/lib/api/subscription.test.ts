import { AxiosError } from 'axios';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { apiClient } from '@/lib/api/client';
import { getMySubscription } from '@/lib/api/subscription';

vi.mock('@/lib/api/client', () => ({ apiClient: { get: vi.fn() } }));

function httpError(status: number) {
  const response = { status, data: {}, statusText: '', headers: {}, config: {} };
  return new AxiosError('failed', undefined, undefined, undefined, response as never);
}

afterEach(() => {
  vi.mocked(apiClient.get).mockReset();
});

describe('getMySubscription', () => {
  it('404 — null döner', async () => {
    vi.mocked(apiClient.get).mockRejectedValue(httpError(404));

    await expect(getMySubscription()).resolves.toBeNull();
  });

  it('500 — hata iletilir', async () => {
    const error = httpError(500);
    vi.mocked(apiClient.get).mockRejectedValue(error);

    await expect(getMySubscription()).rejects.toBe(error);
  });
});
