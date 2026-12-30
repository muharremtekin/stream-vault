import { act, cleanup, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { refreshSession } from '@/lib/api/client';
import { useHlsPlayer } from '@/lib/hooks/use-hls-player';
import { useAuthStore } from '@/lib/stores/auth-store';

const hlsMock = vi.hoisted(() => ({
  isSupported: true,
  handlers: new Map<string, (...args: unknown[]) => void>(),
  config: undefined as { xhrSetup: (xhr: unknown) => void } | undefined,
  loadSource: vi.fn(),
  startLoad: vi.fn(),
  destroy: vi.fn(),
}));

vi.mock('@/lib/api/client', () => ({ refreshSession: vi.fn() }));
vi.mock('hls.js', () => ({
  default: class {
    static isSupported = () => hlsMock.isSupported;
    static Events = { MANIFEST_PARSED: 'parsed', FRAG_LOADED: 'fragment', ERROR: 'error' };
    static ErrorTypes = { NETWORK_ERROR: 'network', MEDIA_ERROR: 'media' };
    constructor(config: { xhrSetup: (xhr: unknown) => void }) {
      hlsMock.config = config;
    }
    on = (event: string, handler: () => void) => hlsMock.handlers.set(event, handler);
    loadSource = hlsMock.loadSource;
    startLoad = hlsMock.startLoad;
    attachMedia = vi.fn();
    destroy = hlsMock.destroy;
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

/** A network error. It is fatal when hls.js could not get past it on its own. */
async function failRequest(code: number, fatal = true) {
  await act(async () => {
    hlsMock.handlers.get('error')?.('error', { fatal, type: 'network', response: { code } });
  });
}

function sentToken(): string | undefined {
  const setRequestHeader = vi.fn();
  hlsMock.config?.xhrSetup({ setRequestHeader });
  return setRequestHeader.mock.calls[0]?.[1];
}

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(refreshSession).mockResolvedValue('new');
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

  it('İstek — token oynatma sırasında değişir — yeni token gönderilir', () => {
    useAuthStore.setState({ accessToken: 'old' });
    renderPlayer();
    expect(sentToken()).toBe('Bearer old');

    useAuthStore.setState({ accessToken: 'new' });

    expect(sentToken()).toBe('Bearer new');
  });

  it('Segment — 401 — token yenilenip devam eder', async () => {
    const { result } = renderPlayer();
    parseManifest();

    await failRequest(401);

    expect(refreshSession).toHaveBeenCalledTimes(1);
    expect(hlsMock.startLoad).toHaveBeenCalledTimes(1);
    expect(result.current.error).toBeNull();
  });

  it('Segment — 401, hls.js yeniden deneyecek — token hemen yenilenir', async () => {
    const { result } = renderPlayer();
    parseManifest();

    await failRequest(503, false);
    expect(refreshSession).not.toHaveBeenCalled();
    await failRequest(401, false);

    expect(refreshSession).toHaveBeenCalledTimes(1);
    expect(hlsMock.startLoad).not.toHaveBeenCalled();
    expect(result.current.error).toBeNull();
  });

  it('Manifest — 401 — token yenilenip manifest yeniden istenir', async () => {
    renderPlayer();

    await failRequest(401);

    expect(hlsMock.loadSource).toHaveBeenCalledTimes(2);
    expect(hlsMock.startLoad).not.toHaveBeenCalled();
  });

  it('Segment — 401, token yenilenemez — hata gösterilir', async () => {
    vi.mocked(refreshSession).mockRejectedValue(new Error('refused'));
    const { result } = renderPlayer();
    parseManifest();

    await failRequest(401);

    expect(result.current.error).toBe('fatal');
  });

  it('Segment — token yenilenirken sayfadan çıkılır — yükleme sürmez', async () => {
    let finishRefresh: (token: string) => void = () => {};
    vi.mocked(refreshSession).mockReturnValue(new Promise((resolve) => (finishRefresh = resolve)));
    const { unmount } = renderPlayer();
    parseManifest();
    await failRequest(401);

    unmount();
    await act(async () => finishRefresh('new'));

    expect(hlsMock.startLoad).not.toHaveBeenCalled();
  });

  it('Ağ hatası — üst üste dördüncü kez — denemeler biter', async () => {
    const { result } = renderPlayer();
    parseManifest();

    for (let i = 0; i < 3; i++) await failRequest(503);
    expect(result.current.error).toBeNull();
    await failRequest(503);

    expect(hlsMock.startLoad).toHaveBeenCalledTimes(3);
    expect(result.current.error).toBe('fatal');
  });

  it('Ağ hatası — arada segment yüklenir — sayaç sıfırlanır', async () => {
    const { result } = renderPlayer();
    parseManifest();

    for (let i = 0; i < 3; i++) await failRequest(503);
    act(() => hlsMock.handlers.get('fragment')?.());
    for (let i = 0; i < 3; i++) await failRequest(503);

    expect(result.current.error).toBeNull();
  });
});
