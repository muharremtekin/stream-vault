import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, within } from '@testing-library/react';
import { NextIntlClientProvider } from 'next-intl';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { EncodingStatus } from '@/components/admin/encoding-status';
import { getJobs } from '@/lib/api/encoding';
import type { EncodingJob, EncodingStatus as Status } from '@/lib/types/encoding';

import messages from '../../../messages/en.json';

vi.mock('@/lib/api/encoding', () => ({ getJobs: vi.fn(), getJob: vi.fn() }));

const job = (status: Status): EncodingJob => ({
  jobId: 'j1',
  contentId: 'c1',
  status,
  progressPercentage: 0,
  currentStep: '',
  outputs: [],
  createdAt: '2026-12-30T10:00:00Z',
});

function renderList(status: Status) {
  vi.mocked(getJobs).mockResolvedValue({ jobs: [job(status)], totalCount: 1 });
  render(
    <NextIntlClientProvider locale="en" messages={messages}>
      <QueryClientProvider client={new QueryClient()}>
        <EncodingStatus />
      </QueryClientProvider>
    </NextIntlClientProvider>
  );
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  vi.mocked(getJobs).mockReset();
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

describe('EncodingStatus', () => {
  it.each([
    ['queued', 'Queued'],
    ['cancelled', 'Cancelled'],
  ] as const)('Liste — %s job — çeviri görünür', async (status, label) => {
    renderList(status);

    const row = (await screen.findByText('c1')).closest('tr');

    expect(row && within(row).getByText(label)).toBeTruthy();
  });

  it('Liste — queued job — kendiliğinden yenilenir', async () => {
    renderList('queued');
    await screen.findByText('c1');

    await vi.advanceTimersByTimeAsync(10_000);

    expect(getJobs).toHaveBeenCalledTimes(2);
  });

  it('Liste — biten job — yenilenmez', async () => {
    renderList('completed');
    await screen.findByText('c1');

    await vi.advanceTimersByTimeAsync(30_000);

    expect(getJobs).toHaveBeenCalledTimes(1);
  });
});
