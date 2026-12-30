import type { ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import { AxiosError, AxiosHeaders } from 'axios';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { getProgress, saveProgress, saveProgressOnExit } from '@/lib/api/streaming';
import { usePlayer } from '@/lib/hooks/use-player';
import { usePlayerStore } from '@/lib/stores/player-store';

vi.mock('@/lib/api/streaming', () => ({
  getProgress: vi.fn(),
  saveProgress: vi.fn(async () => ({ status: 'saved' })),
  saveProgressOnExit: vi.fn(),
}));

function renderPlayer(client = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  return renderHook(({ id }) => usePlayer(id), { wrapper, initialProps: { id: 'c1' } });
}

function playTo(contentId: string, position: number) {
  act(() => {
    usePlayerStore.getState().setContent(contentId, 'movie');
    usePlayerStore.getState().setDuration(100);
    usePlayerStore.getState().setCurrentTime(position);
  });
}

const waitForAnswer = (result: { current: ReturnType<typeof usePlayer> }) =>
  waitFor(() => expect(result.current.resumePosition).toBeDefined());

const notFound = new AxiosError('Not found', undefined, undefined, undefined, {
  status: 404,
  statusText: 'Not Found',
  data: null,
  headers: {},
  config: { headers: new AxiosHeaders() },
});

const progress = (position: number) => ({ position_seconds: position, duration_seconds: 100 });

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(getProgress).mockResolvedValue({ ...progress(0) } as never);
});

afterEach(() => {
  cleanup();
  usePlayerStore.getState().reset();
});

describe('usePlayer', () => {
  it('Unmount — store sıfırlanmış — son konum kaydedilir', async () => {
    const { result, unmount } = renderPlayer();
    await waitForAnswer(result);
    playTo('c1', 42.7);

    act(() => usePlayerStore.getState().reset());
    unmount();

    expect(saveProgress).toHaveBeenCalledExactlyOnceWith('c1', progress(42));
  });

  it('İçerik değişir — yeni bölüm başlar — eski bölümün konumu kendi adıyla kaydedilir', async () => {
    const { result, rerender } = renderPlayer();
    await waitForAnswer(result);
    playTo('c1', 42);

    rerender({ id: 'c2' });
    playTo('c2', 7);

    expect(saveProgress).toHaveBeenCalledExactlyOnceWith('c1', progress(42));
  });

  it('Unmount — video başa sarılmış — 0 kaydedilir', async () => {
    vi.mocked(getProgress).mockResolvedValue({ ...progress(60) } as never);
    const { result, unmount } = renderPlayer();
    await waitForAnswer(result);
    playTo('c1', 63);
    act(() => usePlayerStore.getState().setCurrentTime(0));

    unmount();

    expect(saveProgress).toHaveBeenCalledExactlyOnceWith('c1', progress(0));
  });

  it('Unmount — video hiç oynatılmamış — kayıtlı konum değişmez', async () => {
    vi.mocked(getProgress).mockResolvedValue({ ...progress(60) } as never);
    const { result, unmount } = renderPlayer();
    await waitForAnswer(result);
    playTo('c1', 0);

    unmount();

    expect(saveProgress).not.toHaveBeenCalled();
  });

  it('Kayıtlı konum okunamamış — kısa ziyaret — hiçbir çıkış yolu onu değiştirmez', async () => {
    vi.mocked(getProgress).mockRejectedValue(new Error('500'));
    const { result, unmount } = renderPlayer();
    await waitForAnswer(result);
    playTo('c1', 4);

    act(() => result.current.saveBeforeUnload());
    await act(() => result.current.saveCurrentProgress());
    unmount();

    expect(saveProgressOnExit).not.toHaveBeenCalled();
    expect(saveProgress).not.toHaveBeenCalled();
  });

  it('Kayıtlı konum okunamamış — uzun ziyaret — yeni konum kaydedilir', async () => {
    vi.mocked(getProgress).mockRejectedValue(new Error('500'));
    const { result, unmount } = renderPlayer();
    await waitForAnswer(result);
    playTo('c1', 40);

    unmount();

    expect(saveProgress).toHaveBeenCalledExactlyOnceWith('c1', progress(40));
  });

  it('Unmount — ilk izleme — konum kaydedilir', async () => {
    vi.mocked(getProgress).mockRejectedValue(notFound);
    const { result, unmount } = renderPlayer();
    await waitForAnswer(result);
    playTo('c1', 4);

    unmount();

    expect(saveProgress).toHaveBeenCalledExactlyOnceWith('c1', progress(4));
  });

  it('Sayfa kapanır — konum kaydedilmemiş — keepalive ile bir kez kaydedilir', () => {
    const { result, unmount } = renderPlayer();
    playTo('c1', 42);

    act(() => result.current.saveBeforeUnload());
    unmount();

    expect(saveProgressOnExit).toHaveBeenCalledExactlyOnceWith('c1', progress(42));
    expect(saveProgress).not.toHaveBeenCalled();
  });

  it('Video yeniden açılır — önbellekte eski konum var — sunucunun yanıtı beklenir', async () => {
    const client = new QueryClient();
    client.setQueryData(['streaming', 'progress', 'c1'], progress(10));
    vi.mocked(getProgress).mockResolvedValue({ ...progress(60) } as never);

    const { result } = renderPlayer(client);

    expect(result.current.resumePosition).toBeUndefined();
    await waitFor(() => expect(result.current.resumePosition).toBe(60));
  });

  it('İlk izleme — kayıtlı konum yok — baştan başlar', async () => {
    vi.mocked(getProgress).mockRejectedValue(new Error('404'));

    const { result } = renderPlayer();

    await waitFor(() => expect(result.current.resumePosition).toBe(0));
  });
});
