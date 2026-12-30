import { afterEach, describe, expect, it, vi } from 'vitest';

import { randomId } from '@/lib/utils/random-id';

afterEach(() => vi.unstubAllGlobals());

describe('randomId', () => {
  it('Kimlik — HTTPS olmayan sayfa (randomUUID yok) — yine üretilir', () => {
    const { crypto } = globalThis;
    vi.stubGlobal('crypto', { getRandomValues: crypto.getRandomValues.bind(crypto) });

    const ids = [randomId(), randomId()];

    expect(ids[0]).toMatch(/^[0-9a-f]{32}$/);
    expect(ids[1]).not.toBe(ids[0]);
  });
});
