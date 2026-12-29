'use client';

import { useEffect, useRef, useState } from 'react';

import Hls from 'hls.js';

import { useAuthStore } from '@/lib/stores/auth-store';

interface UseHlsPlayerOptions {
  manifestUrl: string | null;
  isEnabled: boolean;
}

interface UseHlsPlayerResult {
  isReady: boolean;
  error: string | null;
  hlsRef: React.RefObject<Hls | null>;
}

interface PlayerState {
  url: string | null;
  isReady: boolean;
  error: string | null;
}

const INITIAL_STATE: PlayerState = { url: null, isReady: false, error: null };
const HLS_MIME_TYPE = 'application/vnd.apple.mpegurl';

function canPlayHls(): boolean {
  return Hls.isSupported() || document.createElement('video').canPlayType(HLS_MIME_TYPE) !== '';
}

export function useHlsPlayer(
  videoRef: React.RefObject<HTMLVideoElement | null>,
  options: UseHlsPlayerOptions,
): UseHlsPlayerResult {
  const { manifestUrl, isEnabled } = options;
  const hlsRef = useRef<Hls | null>(null);
  const [state, setState] = useState(INITIAL_STATE);

  useEffect(() => {
    if (!isEnabled || !manifestUrl) return;

    const video = videoRef.current;
    if (!video) return;

    const markReady = () => setState({ url: manifestUrl, isReady: true, error: null });

    // Safari: native HLS support — no hls.js needed
    if (!Hls.isSupported()) {
      if (video.canPlayType(HLS_MIME_TYPE)) {
        video.src = manifestUrl;
        video.addEventListener('loadedmetadata', markReady);
        return () => {
          video.removeEventListener('loadedmetadata', markReady);
          setState(INITIAL_STATE);
        };
      }
      return;
    }

    const token = useAuthStore.getState().accessToken;
    const hls = new Hls({
      startLevel: -1,
      enableWorker: true,
      xhrSetup(xhr) {
        if (token) {
          xhr.setRequestHeader('Authorization', `Bearer ${token}`);
        }
      },
    });
    hlsRef.current = hls;

    hls.loadSource(manifestUrl);
    hls.attachMedia(video);

    hls.on(Hls.Events.MANIFEST_PARSED, markReady);

    hls.on(Hls.Events.ERROR, (_event, data) => {
      if (!data.fatal) return;

      if (data.type === Hls.ErrorTypes.NETWORK_ERROR) {
        hls.startLoad();
      } else if (data.type === Hls.ErrorTypes.MEDIA_ERROR) {
        hls.recoverMediaError();
      } else {
        setState({ url: manifestUrl, isReady: false, error: 'fatal' });
        hls.destroy();
        hlsRef.current = null;
      }
    });

    return () => {
      hls.destroy();
      hlsRef.current = null;
      setState(INITIAL_STATE);
    };
  }, [manifestUrl, isEnabled, videoRef]);

  const isCurrent = state.url === manifestUrl;
  const isUnsupported = isEnabled && !!manifestUrl && !canPlayHls();

  return {
    isReady: isCurrent && state.isReady,
    error: isUnsupported ? 'unsupported' : isCurrent ? state.error : null,
    hlsRef,
  };
}
