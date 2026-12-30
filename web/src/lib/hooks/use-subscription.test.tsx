import type { ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, renderHook } from '@testing-library/react';
import { toast } from 'sonner';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { getCurrentUser } from '@/lib/api/auth';
import { refreshSession } from '@/lib/api/client';
import { cancelSubscription, getMySubscription, subscribe } from '@/lib/api/subscription';
import { useSubscription } from '@/lib/hooks/use-subscription';
import { useAuthStore } from '@/lib/stores/auth-store';
import type { CreateSubscriptionResult, Subscription } from '@/lib/types/subscription';

vi.mock('next-intl', () => ({ useTranslations: () => (key: string) => key }));
vi.mock('sonner', () => ({ toast: { info: vi.fn() } }));
vi.mock('@/lib/api/auth', () => ({ getCurrentUser: vi.fn() }));
vi.mock('@/lib/api/client', () => ({ refreshSession: vi.fn(async () => 'new-token') }));
vi.mock('@/lib/api/subscription', () => ({
  getPlans: vi.fn(async () => []),
  getInvoices: vi.fn(async () => []),
  getMySubscription: vi.fn(async () => null),
  subscribe: vi.fn(),
  changePlan: vi.fn(),
  cancelSubscription: vi.fn(async () => ({ status: 'Active' })),
}));

const user = (role: string) => ({ id: 'u1', email: 'a@b.co', role, profileCount: 0 });
const subscribed: CreateSubscriptionResult = {
  subscriptionId: 's1',
  userId: 'u1',
  planId: 'p1',
  planName: 'Standard',
  tier: 'Standard',
  status: 'Active',
  periodStart: '',
  periodEnd: '',
  amountCharged: 100,
  currency: 'TRY',
};
const activeSubscription: Subscription = {
  id: 's1',
  userId: 'u1',
  plan: {
    id: 'p1',
    name: 'Standard',
    tier: 'Standard',
    priceMonthly: 100,
    maxScreens: 2,
    maxQuality: '1080p',
    features: '',
    isActive: true,
  },
  status: 'Active',
  periodStart: '',
  periodEnd: '',
  autoRenew: true,
  cancelledAt: null,
  createdAt: '',
};
const payment = { planId: 'p1', cardNumber: '4242424242424242', idempotencyKey: 'k' };

function renderSubscription() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  return renderHook(() => useSubscription(), { wrapper }).result;
}

/** Runs a mutation and lets every wait inside it pass. */
async function run(start: () => Promise<unknown>) {
  await act(async () => {
    const done = start();
    await vi.advanceTimersByTimeAsync(30_000);
    await done;
  });
}

beforeEach(() => {
  vi.useFakeTimers();
  vi.clearAllMocks();
  vi.mocked(getMySubscription).mockReset().mockResolvedValue(null);
  vi.mocked(subscribe).mockReset().mockResolvedValue(subscribed);
  useAuthStore.getState().setAuth(user('Free'), 'access', 'refresh');
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  useAuthStore.getState().logout();
});

describe('useSubscription', () => {
  it('Subscribe — rol güncellenince — token yenilenir', async () => {
    vi.mocked(getCurrentUser)
      .mockResolvedValueOnce(user('Free'))
      .mockRejectedValueOnce(new Error('offline'))
      .mockResolvedValue(user('Standard'));
    vi.mocked(refreshSession).mockImplementationOnce(async () => {
      expect(getCurrentUser).toHaveBeenCalledTimes(3);
      return 'new-token';
    });
    const result = renderSubscription();

    await run(() => result.current.subscribe(payment));

    expect(refreshSession).toHaveBeenCalledTimes(1);
    expect(useAuthStore.getState().user?.role).toBe('Standard');
    expect(useAuthStore.getState().subscriptionTier).toBe('Standard');
    expect(toast.info).not.toHaveBeenCalled();
  });

  it('Subscribe — rol zamanında gelmez — token yenilenir ve kullanıcı bilgilendirilir', async () => {
    vi.mocked(getCurrentUser).mockResolvedValue(user('Free'));
    const result = renderSubscription();

    await run(() => result.current.subscribe(payment));

    expect(refreshSession).toHaveBeenCalledTimes(1);
    expect(toast.info).toHaveBeenCalledWith('roleUpdatePending');
  });

  it('Subscribe — token yenilenemez — ödeme başarısız sayılmaz', async () => {
    vi.mocked(getCurrentUser).mockResolvedValue(user('Standard'));
    vi.mocked(refreshSession).mockRejectedValueOnce(new Error('offline'));
    const result = renderSubscription();

    await run(() => result.current.subscribe(payment));

    expect(subscribe).toHaveBeenCalledTimes(1);
    expect(toast.info).toHaveBeenCalledWith('roleUpdatePending');
  });

  it('Subscribe — rol beklenirken çıkış yapılır — token yenilenmez', async () => {
    vi.mocked(getCurrentUser).mockImplementation(async () => {
      useAuthStore.getState().logout();
      return user('Free');
    });
    const result = renderSubscription();

    await run(() => result.current.subscribe(payment));

    expect(refreshSession).not.toHaveBeenCalled();
    expect(toast.info).not.toHaveBeenCalled();
  });

  it('Subscribe — ödeme sürerken çıkış yapılır — rol sorulmaz', async () => {
    vi.mocked(subscribe).mockImplementationOnce(async () => {
      useAuthStore.getState().logout();
      return subscribed;
    });
    const result = renderSubscription();

    await run(() => result.current.subscribe(payment));

    expect(getCurrentUser).not.toHaveBeenCalled();
    expect(refreshSession).not.toHaveBeenCalled();
    expect(toast.info).not.toHaveBeenCalled();
  });

  it('Subscribe — rol beklenirken — sayfadaki plan değişmez', async () => {
    vi.mocked(getCurrentUser).mockImplementation(async () => {
      expect(getMySubscription).toHaveBeenCalledTimes(1);
      return user('Standard');
    });
    const result = renderSubscription();

    await run(() => result.current.subscribe(payment));

    expect(useAuthStore.getState().user?.role).toBe('Standard');
    expect(getMySubscription).toHaveBeenCalledTimes(2);
  });

  it('Subscribe — yanıt kaybolur ama plan etkin — token yenilenir', async () => {
    vi.mocked(subscribe).mockRejectedValueOnce(new Error('timeout'));
    vi.mocked(getMySubscription).mockResolvedValueOnce(null).mockResolvedValue(activeSubscription);
    vi.mocked(getCurrentUser).mockResolvedValue(user('Standard'));
    const result = renderSubscription();

    await run(() => result.current.subscribe(payment).catch(() => undefined));

    expect(refreshSession).toHaveBeenCalledTimes(1);
    expect(useAuthStore.getState().user?.role).toBe('Standard');
  });

  it('Subscribe — yanıt kaybolur ve plan yok — rol sorulmaz', async () => {
    vi.mocked(subscribe).mockRejectedValueOnce(new Error('timeout'));
    const result = renderSubscription();

    await run(() => result.current.subscribe(payment).catch(() => undefined));

    expect(getCurrentUser).not.toHaveBeenCalled();
    expect(refreshSession).not.toHaveBeenCalled();
  });

  it('Subscribe — admin abone olur — rol beklenmez', async () => {
    vi.mocked(getCurrentUser).mockResolvedValue(user('Admin'));
    const result = renderSubscription();

    await run(() => result.current.subscribe(payment));

    expect(getCurrentUser).toHaveBeenCalledTimes(1);
    expect(useAuthStore.getState().user?.role).toBe('Admin');
  });

  it('İptal — rol beklenmeden — token yenilenir', async () => {
    const result = renderSubscription();

    await run(() => result.current.cancel());

    expect(cancelSubscription).toHaveBeenCalledTimes(1);
    expect(getCurrentUser).not.toHaveBeenCalled();
    expect(refreshSession).toHaveBeenCalledTimes(1);
  });
});
