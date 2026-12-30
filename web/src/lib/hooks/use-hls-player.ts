'use client';

import { useEffect, useRef, useState } from 'react';

import Hls from 'hls.js';

import { refreshSession } from '@/lib/api/client';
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
/** Tries after a fatal network error, on top of the retries inside hls.js */
const MAX_NETWORK_RETRIES = 3;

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

    const hls = new Hls({
      startLevel: -1,
      enableWorker: true,
      xhrSetup(xhr) {
        // Read for every request: the token changes while the video plays
        const token = useAuthStore.getState().accessToken;
        if (token) {
          xhr.setRequestHeader('Authorization', `Bearer ${token}`);
        }
      },
    });
    hlsRef.current = hls;

    hls.loadSource(manifestUrl);
    hls.attachMedia(video);

    let isActive = true;
    let isManifestLoaded = false;
    let networkRetries = 0;

    const fail = () => {
      isActive = false;
      setState({ url: manifestUrl, isReady: false, error: 'fatal' });
      hls.destroy();
      hlsRef.current = null;
    };

    const resumeLoading = () => {
      if (!isActive) return;
      if (isManifestLoaded) hls.startLoad();
      else hls.loadSource(manifestUrl);
    };

    const handleNetworkError = (status: number | undefined) => {
      networkRetries += 1;
      if (networkRetries > MAX_NETWORK_RETRIES) {
        fail();
      } else if (status === 401) {
        refreshSession().then(resumeLoading, () => {
          if (isActive) fail();
        });
      } else {
        resumeLoading();
      }
    };

    hls.on(Hls.Events.MANIFEST_PARSED, () => {
      isManifestLoaded = true;
      markReady();
    });

    hls.on(Hls.Events.FRAG_LOADED, () => {
      networkRetries = 0;
    });

    hls.on(Hls.Events.ERROR, (_event, data) => {
      if (!data.fatal) {
        // hls.js asks again for up to 30 s before it gives up. A new token lets
        // the next of those requests through; a failed refresh ends as fatal.
        if (data.response?.code === 401) refreshSession().catch(() => undefined);
        return;
      }

      if (data.type === Hls.ErrorTypes.NETWORK_ERROR) {
        handleNetworkError(data.response?.code);
      } else if (data.type === Hls.ErrorTypes.MEDIA_ERROR) {
        hls.recoverMediaError();
      } else {
        fail();
      }
    });

    return () => {
      isActive = false;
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
