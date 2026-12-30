/** Matches JobStatus in encoding-service */
export const ENCODING_STATUSES = {
  Queued: 'queued',
  Processing: 'processing',
  Completed: 'completed',
  Failed: 'failed',
  Cancelled: 'cancelled',
} as const;

export type EncodingStatus = (typeof ENCODING_STATUSES)[keyof typeof ENCODING_STATUSES];

export interface EncodingOutput {
  quality: string;
  width: number;
  height: number;
  bitrateKbps: number;
  fileSizeBytes: number;
  segmentCount: number;
  playlistPath: string;
  storagePath: string;
}

export interface EncodingJob {
  jobId: string;
  contentId: string;
  status: EncodingStatus;
  progressPercentage: number;
  currentStep: string;
  outputs: EncodingOutput[];
  errorMessage?: string;
  createdAt: string;
  startedAt?: string;
  completedAt?: string;
}

export interface EncodingJobsResponse {
  jobs: EncodingJob[];
  totalCount: number;
}

export interface EncodingJobsParams {
  status?: EncodingStatus;
  content_id?: string;
  limit?: number;
  offset?: number;
}

export const ENCODING_STATUS_BADGE: Record<
  EncodingStatus,
  'default' | 'warning' | 'success' | 'error'
> = {
  queued: 'default',
  processing: 'warning',
  completed: 'success',
  failed: 'error',
  cancelled: 'default',
};

/** The job still changes on its own, so its page keeps asking for news */
export function isActiveEncodingStatus(status: EncodingStatus): boolean {
  return status === ENCODING_STATUSES.Queued || status === ENCODING_STATUSES.Processing;
}

export const ENCODING_PROGRESS_VARIANT: Record<
  EncodingStatus,
  'primary' | 'success' | 'warning'
> = {
  queued: 'primary',
  processing: 'warning',
  completed: 'success',
  failed: 'primary',
  cancelled: 'primary',
};
