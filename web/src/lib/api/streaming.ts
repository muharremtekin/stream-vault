import axios from 'axios';

import { apiClient } from '@/lib/api/client';
import { useAuthStore } from '@/lib/stores/auth-store';
import { API_URL } from '@/lib/utils/constants';
import type {
  StreamingInfo,
  WatchProgress,
  SaveProgressRequest,
  ContinueWatchingResponse,
} from '@/lib/types/streaming';

export async function getStreamingInfo(
  contentId: string
): Promise<StreamingInfo> {
  const response = await apiClient.get<StreamingInfo>(
    `/api/stream/${contentId}/info`
  );
  return response.data;
}

export async function getProgress(contentId: string): Promise<WatchProgress> {
  const response = await apiClient.get<WatchProgress>(
    `/api/stream/${contentId}/progress`
  );
  return response.data;
}

export async function saveProgress(
  contentId: string,
  data: SaveProgressRequest
): Promise<{ status: string }> {
  const response = await apiClient.post<{ status: string }>(
    `/api/stream/${contentId}/progress`,
    data
  );
  return response.data;
}

/** Saves while the page closes: the browser finishes a keepalive request, but drops the ones axios sends. */
export function saveProgressOnExit(contentId: string, data: SaveProgressRequest): void {
  const { accessToken, activeProfile } = useAuthStore.getState();

  void fetch(`${API_URL}/api/stream/${contentId}/progress`, {
    method: 'POST',
    keepalive: true,
    headers: {
      'Content-Type': 'application/json',
      ...(accessToken ? { Authorization: `Bearer ${accessToken}` } : {}),
      ...(activeProfile ? { 'X-Profile-Id': activeProfile.id } : {}),
    },
    body: JSON.stringify(data),
  }).catch(() => {
    // The page is gone, nobody is left to tell
  });
}

export async function getContinueWatching(
  limit?: number
): Promise<ContinueWatchingResponse> {
  const response = await apiClient.get<ContinueWatchingResponse>(
    '/api/stream/continue-watching',
    { params: limit ? { limit } : undefined }
  );
  return response.data;
}

export interface UploadResponse {
  job_id: string;
  content_id: string;
  status: string;
}

/**
 * Upload a video file for encoding (admin-only).
 * Uses a separate axios instance with extended timeout for large files.
 */
export async function uploadVideo(
  formData: FormData,
  onUploadProgress?: (percentage: number) => void
): Promise<UploadResponse> {
  const { accessToken } = useAuthStore.getState();

  const response = await axios.post<UploadResponse>(`${API_URL}/api/stream/upload`, formData, {
    timeout: 30 * 60_000, // same limit as upload.timeout in the gateway
    headers: {
      'Content-Type': 'multipart/form-data',
      ...(accessToken ? { Authorization: `Bearer ${accessToken}` } : {}),
    },
    onUploadProgress: (event) => {
      if (onUploadProgress && event.total) {
        const percentage = Math.round((event.loaded * 100) / event.total);
        onUploadProgress(percentage);
      }
    },
  });
  return response.data;
}
