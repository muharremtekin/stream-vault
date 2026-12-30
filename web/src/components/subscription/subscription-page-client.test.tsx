import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { AxiosError } from 'axios';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { SubscriptionPageClient } from '@/components/subscription/subscription-page-client';
import { changePlan, getInvoices, getMySubscription, subscribe } from '@/lib/api/subscription';
import { useAuthStore } from '@/lib/stores/auth-store';

vi.mock('next-intl', () => ({ useTranslations: () => (key: string) => key }));
vi.mock('sonner', () => ({ toast: { success: vi.fn(), error: vi.fn() } }));
// The wait for the new role has its own tests; here the role is always accepted
vi.mock('@/lib/api/client', () => ({ refreshSession: vi.fn(async () => 'token') }));
vi.mock('@/lib/api/auth', () => ({
  getCurrentUser: vi.fn(async () => ({ id: 'u1', email: 'a@b.co', role: 'Admin', profileCount: 0 })),
}));
vi.mock('@/lib/api/subscription', () => ({
  getPlans: vi.fn(async () => plans),
  getInvoices: vi.fn(async () => []),
  getMySubscription: vi.fn(),
  subscribe: vi.fn(),
  changePlan: vi.fn(),
  cancelSubscription: vi.fn(),
}));

const plan = (id: string, name: string, priceMonthly: number) => ({
  id,
  name,
  tier: name,
  priceMonthly,
  maxScreens: 1,
  maxQuality: '720p',
  features: '{}',
  isActive: true,
});
const plans = [plan('p1', 'Basic', 50), plan('p2', 'Premium', 150)];

function httpError(status?: number) {
  const response = status && { status, data: {}, statusText: '', headers: {}, config: {} };
  return new AxiosError('failed', undefined, undefined, undefined, response as never);
}

/** The Idempotency-Key of every call, in order. */
const sentKeys = (api: typeof subscribe | typeof changePlan) =>
  vi.mocked(api).mock.calls.map(([, key]) => key);

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <SubscriptionPageClient />
    </QueryClientProvider>
  );
}

async function openPaymentForm() {
  const [selectButton] = await screen.findAllByRole('button', { name: /^(select|upgrade)$/ });
  fireEvent.click(selectButton);
}

/** Sends the payment form and waits until the call number `count` has ended. */
async function pay(count: number) {
  fireEvent.change(await screen.findByLabelText('cardNumber'), {
    target: { value: '4242424242424242' },
  });
  fireEvent.change(screen.getByLabelText('expiry'), { target: { value: '12/30' } });
  fireEvent.change(screen.getByLabelText('cvv'), { target: { value: '123' } });
  fireEvent.click(screen.getByRole('button', { name: 'confirmPayment' }));
  await waitFor(() => expect(subscribe).toHaveBeenCalledTimes(count));
  await waitFor(async () =>
    expect(await screen.findByRole('button', { name: 'confirmPayment' })).toHaveProperty(
      'disabled',
      false
    )
  );
}

beforeEach(() => {
  useAuthStore
    .getState()
    .setAuth({ id: 'u1', email: 'a@b.co', role: 'Free', profileCount: 0 }, 'access', 'refresh');
  vi.mocked(getMySubscription).mockReset().mockResolvedValue(null);
});

afterEach(() => {
  cleanup();
  useAuthStore.getState().logout();
  vi.mocked(subscribe).mockReset();
  vi.mocked(changePlan).mockReset();
});

describe('SubscriptionPageClient', () => {
  it('Abonelik yok — eski faturalar var — plan kartları ve faturalar görünür', async () => {
    vi.mocked(getInvoices).mockResolvedValueOnce([
      {
        id: 'i1',
        invoiceNumber: 'INV-1',
        amount: 50,
        currency: 'TRY',
        periodStart: '2026-11-01T00:00:00Z',
        periodEnd: '2026-12-01T00:00:00Z',
        issuedAt: '2026-11-01T00:00:00Z',
      } as never,
    ]);
    renderPage();

    expect(await screen.findByText('INV-1')).toBeTruthy();
    expect(await screen.findAllByRole('button', { name: /^(select|upgrade)$/ })).toHaveLength(2);
  });

  it.each([
    ['yanıt gelmedi', undefined],
    ['sunucu hatası', 502],
    ['çakışma', 409],
    ['istek sınırı', 429],
  ])('Ödeme — %s, tekrar gönderilir — aynı anahtar kullanılır', async (_name, status) => {
    vi.mocked(subscribe).mockRejectedValue(httpError(status));
    renderPage();
    await openPaymentForm();

    await pay(1);
    await pay(2);

    const [first, second] = sentKeys(subscribe);
    expect(first).toMatch(/^[0-9a-f]{32}$/);
    expect(second).toBe(first);
  });

  it('Ödeme — yanıt gelmedi — form dolu kalır', async () => {
    vi.mocked(subscribe).mockRejectedValue(httpError());
    vi.mocked(getMySubscription)
      .mockResolvedValueOnce(null)
      .mockReturnValue(new Promise(() => {})); // the second answer is still on its way
    renderPage();
    await openPaymentForm();

    await pay(1);
    await waitFor(() => expect(getMySubscription).toHaveBeenCalledTimes(2));
    // The page renders the refetch a moment later
    await new Promise((resolve) => setTimeout(resolve, 50));

    expect(screen.getByLabelText('cardNumber')).toHaveProperty('value', '4242424242424242');
  });

  it('Ödeme — kart reddedildi, tekrar gönderilir — yeni anahtar kullanılır', async () => {
    vi.mocked(subscribe).mockRejectedValue(httpError(422));
    renderPage();
    await openPaymentForm();

    await pay(1);
    await pay(2);

    const [first, second] = sentKeys(subscribe);
    expect(second).toMatch(/^[0-9a-f]{32}$/);
    expect(second).not.toBe(first);
  });

  it('Ödeme — form yeniden açılır — yeni anahtar kullanılır', async () => {
    vi.mocked(subscribe).mockRejectedValue(httpError());
    renderPage();

    await openPaymentForm();
    await pay(1);
    await openPaymentForm();
    await pay(2);

    const [first, second] = sentKeys(subscribe);
    expect(second).not.toBe(first);
  });

  it('Plan değişikliği — yanıt gelmedi, tekrar gönderilir — aynı anahtar kullanılır', async () => {
    vi.mocked(getMySubscription).mockResolvedValue({
      id: 's1',
      userId: 'u1',
      plan: plans[0],
      status: 'Active',
      periodStart: '2026-12-01T00:00:00Z',
      periodEnd: '2027-01-01T00:00:00Z',
      autoRenew: true,
    } as never);
    vi.mocked(changePlan).mockRejectedValue(httpError());
    renderPage();

    fireEvent.click(await screen.findByRole('button', { name: 'upgrade' }));
    for (const count of [1, 2]) {
      fireEvent.change(await screen.findByPlaceholderText('cardNumberPlaceholder'), {
        target: { value: '4242424242424242' },
      });
      await waitFor(() =>
        expect(screen.getByRole('button', { name: 'confirm' })).toHaveProperty('disabled', false)
      );
      fireEvent.click(screen.getByRole('button', { name: 'confirm' }));
      await waitFor(() => expect(changePlan).toHaveBeenCalledTimes(count));
    }

    const [first, second] = sentKeys(changePlan);
    expect(first).toMatch(/^[0-9a-f]{32}$/);
    expect(second).toBe(first);
  });
});
