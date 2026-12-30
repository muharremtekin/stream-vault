import { cleanup, render } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { ProgressTracker } from '@/components/player/progress-tracker';

const player = vi.hoisted(() => ({ resumePosition: undefined as number | undefined }));

vi.mock('@/lib/hooks/use-player', () => ({
  usePlayer: () => ({ ...player, saveCurrentProgress: vi.fn(), saveBeforeUnload: vi.fn() }),
}));

/** Renders the tracker with each answer in turn and returns the video position. */
function resumeWith(...answers: Array<number | undefined>): number {
  const videoRef = { current: document.createElement('video') };
  const { rerender } = render(<ProgressTracker videoRef={videoRef} contentId="c1" />);
  for (const answer of answers) {
    player.resumePosition = answer;
    rerender(<ProgressTracker videoRef={videoRef} contentId="c1" />);
  }
  return videoRef.current.currentTime;
}

afterEach(() => {
  cleanup();
  player.resumePosition = undefined;
});

describe('ProgressTracker', () => {
  it('Devam etme — kayıtlı konum gelir — video oraya gider', () => {
    expect(resumeWith(undefined, 60)).toBe(60);
  });

  it('Devam etme — yanıt ikinci kez gelir — video geri sarmaz', () => {
    expect(resumeWith(60, 30)).toBe(60);
  });

  it('Devam etme — ilk yanıtta kayıt yok — sonraki yanıt videoyu oynatmaz', () => {
    expect(resumeWith(0, 30)).toBe(0);
  });
});
