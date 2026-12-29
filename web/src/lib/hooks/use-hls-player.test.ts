import { act, cleanup, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { useHlsPlayer } from '@/lib/hooks/use-hls-player';

const hlsMock = vi.hoisted(() => ({
  isSupported: true,
  handlers: new Map<string, () => void>(),
}));

vi.mock('hls.js', () => ({
  default: class {
    static isSupported = () => hlsMock.isSupported;
    static Events = { MANIFEST_PARSED: 'parsed', ERROR: 'error' };
    on = (event: string, handler: () => void) => hlsMock.handlers.set(event, handler);
    loadSource = vi.fn();
    attachMedia = vi.fn();
    destroy = vi.fn();
  },
}));

const videoRef = { current: document.createElement('video') };

function renderPlayer() {
  return renderHook(
    ({ url }: { url: string | null }) =>
      useHlsPlayer(videoRef, { manifestUrl: url, isEnabled: !!url }),
    { initialProps: { url: 'a.m3u8' as string | null } }
  );
}

function parseManifest() {
  act(() => hlsMock.handlers.get('parsed')?.());
}

beforeEach(() => {
  hlsMock.isSupported = true;
  hlsMock.handlers.clear();
});

afterEach(cleanup);

describe('useHlsPlayer', () => {
  it('useHlsPlayer — manifest parsed — is ready', () => {
    const { result } = renderPlayer();

    parseManifest();

    expect(result.current.isReady).toBe(true);
  });

  it('useHlsPlayer — manifest url changes — is not ready until parsed again', () => {
    const { result, rerender } = renderPlayer();
    parseManifest();

    rerender({ url: 'b.m3u8' });

    expect(result.current.isReady).toBe(false);
  });

  it('useHlsPlayer — same url enabled again — is not ready until parsed again', () => {
    const { result, rerender } = renderPlayer();
    parseManifest();

    rerender({ url: null });
    rerender({ url: 'a.m3u8' });

    expect(result.current.isReady).toBe(false);
  });

  it('useHlsPlayer — no HLS support — reports unsupported', () => {
    hlsMock.isSupported = false;

    const { result } = renderPlayer();

    expect(result.current.error).toBe('unsupported');
  });
});
