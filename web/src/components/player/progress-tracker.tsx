'use client';

import { useEffect, useRef } from 'react';
import type { RefObject } from 'react';

import { usePlayer } from '@/lib/hooks/use-player';

interface ProgressTrackerProps {
  videoRef: RefObject<HTMLVideoElement | null>;
  contentId: string;
}

// Minimum seconds of progress before seeking on resume (avoids seeking for near-start positions)
const MIN_RESUME_POSITION = 5;

export function ProgressTracker({ videoRef, contentId }: ProgressTrackerProps) {
  const { resumePosition, saveCurrentProgress, saveBeforeUnload } = usePlayer(contentId);
  const resumedContentRef = useRef<string | null>(null);

  // Seek to the saved position once. A later answer would move the video back.
  useEffect(() => {
    if (resumePosition === undefined || !videoRef.current) return;
    if (resumedContentRef.current === contentId) return;
    resumedContentRef.current = contentId;

    if (resumePosition > MIN_RESUME_POSITION) videoRef.current.currentTime = resumePosition;
  }, [resumePosition, contentId, videoRef]);

  // Save progress when the user closes or navigates away from the page
  useEffect(() => {
    window.addEventListener('beforeunload', saveBeforeUnload);
    return () => {
      window.removeEventListener('beforeunload', saveBeforeUnload);
    };
  }, [saveBeforeUnload]);

  // Save progress when the tab becomes hidden (user switches tabs or minimises)
  useEffect(() => {
    const handleVisibilityChange = () => {
      if (document.visibilityState === 'hidden') {
        saveCurrentProgress();
      }
    };

    document.addEventListener('visibilitychange', handleVisibilityChange);
    return () => {
      document.removeEventListener('visibilitychange', handleVisibilityChange);
    };
  }, [saveCurrentProgress]);

  return null;
}
