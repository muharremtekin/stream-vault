'use client';

import { useCallback, useEffect, useRef } from 'react';

import { useQuery } from '@tanstack/react-query';

import { getProgress, saveProgress, saveProgressOnExit } from '@/lib/api/streaming';
import { usePlayerStore } from '@/lib/stores/player-store';
import { PROGRESS_SAVE_INTERVAL } from '@/lib/utils/constants';
import { getErrorStatus } from '@/lib/utils/error';
import type { SaveProgressRequest } from '@/lib/types/streaming';

const SHORT_VISIT_SECONDS = PROGRESS_SAVE_INTERVAL / 1000;

interface PlaybackTrack {
  position: number;
  duration: number;
  /** Null while the position on the server is unknown. */
  savedPosition: number | null;
}

const newTrack = (): PlaybackTrack => ({ position: 0, duration: 0, savedPosition: null });

/** Returns null when nothing was played or the position is already saved. */
function getUnsavedProgress(track: PlaybackTrack): SaveProgressRequest | null {
  if (track.duration <= 0) return null;
  // After a failed read, a short visit must not replace the saved position
  if (track.savedPosition === null && track.position < SHORT_VISIT_SECONDS) return null;
  if (track.savedPosition !== null && Math.abs(track.position - track.savedPosition) < 1) return null;
  return {
    position_seconds: Math.floor(track.position),
    duration_seconds: Math.floor(track.duration),
  };
}

export function usePlayer(contentId: string | null) {
  const isPlaying = usePlayerStore((s) => s.isPlaying);
  const trackRef = useRef<PlaybackTrack>(newTrack());

  const progressQuery = useQuery({
    queryKey: ['streaming', 'progress', contentId],
    queryFn: () => getProgress(contentId ?? ''),
    enabled: !!contentId,
    // Playback moves the position, so a cached answer is always old
    staleTime: 0,
  });

  const saveCurrentProgress = useCallback(async () => {
    const track = trackRef.current;
    const progress = getUnsavedProgress(track);
    if (!contentId || !progress) return;

    const { position } = track;
    try {
      await saveProgress(contentId, progress);
      track.savedPosition = position;
    } catch {
      // Silently ignore save errors to avoid disrupting playback
    }
  }, [contentId]);

  const saveBeforeUnload = useCallback(() => {
    const track = trackRef.current;
    const progress = getUnsavedProgress(track);
    if (!contentId || !progress) return;

    track.savedPosition = track.position;
    saveProgressOnExit(contentId, progress);
  }, [contentId]);

  // The player clears its store before this cleanup runs, so the last position
  // is kept here
  useEffect(() => {
    trackRef.current = newTrack();

    const unsubscribe = usePlayerStore.subscribe((state) => {
      if (state.contentId !== contentId || !(state.duration > 0)) return;
      // Until playback starts, 0 is not a position that the user chose
      if (state.currentTime === 0 && trackRef.current.duration === 0) return;
      trackRef.current.position = state.currentTime;
      trackRef.current.duration = state.duration;
    });

    return () => {
      unsubscribe();
      void saveCurrentProgress();
    };
  }, [contentId, saveCurrentProgress]);

  const isAnswered =
    progressQuery.isFetchedAfterMount &&
    (progressQuery.isSuccess || getErrorStatus(progressQuery.error) === 404);
  const serverPosition = isAnswered ? (progressQuery.data?.position_seconds ?? 0) : null;

  useEffect(() => {
    trackRef.current.savedPosition ??= serverPosition;
  }, [contentId, serverPosition]);

  // Auto-save progress at regular intervals while playing
  useEffect(() => {
    if (!isPlaying || !contentId) return;

    const interval = setInterval(saveCurrentProgress, PROGRESS_SAVE_INTERVAL);
    return () => clearInterval(interval);
  }, [isPlaying, contentId, saveCurrentProgress]);

  return {
    /** Undefined while the request runs; 0 when nothing is saved or it failed. */
    resumePosition: progressQuery.isFetchedAfterMount
      ? (progressQuery.data?.position_seconds ?? 0)
      : undefined,
    saveCurrentProgress,
    saveBeforeUnload,
  };
}
