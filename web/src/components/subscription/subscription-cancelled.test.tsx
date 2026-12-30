import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { ActiveSubscriptionView } from '@/components/subscription/active-subscription-view';
import type { Plan, Subscription } from '@/lib/types/subscription';

vi.mock('next-intl', () => ({ useTranslations: () => (key: string) => key }));

const plan: Plan = {
  id: 'p1',
  name: 'Basic',
  tier: 'Basic',
  priceMonthly: 50,
  maxScreens: 1,
  maxQuality: '720p',
  features: '[]',
  isActive: true,
};

function renderView(cancelledAt: string | null) {
  const subscription: Subscription = {
    id: 's1',
    userId: 'u1',
    plan,
    status: 'Active',
    periodStart: '2026-12-01T00:00:00Z',
    periodEnd: '2027-01-01T00:00:00Z',
    autoRenew: cancelledAt === null,
    cancelledAt,
    createdAt: '2026-12-01T00:00:00Z',
  };
  const noop = () => {};

  render(
    <ActiveSubscriptionView
      subscription={subscription}
      plans={[plan]}
      invoices={[]}
      currentTier="Basic"
      isLoadingPlans={false}
      isChangingPlan={false}
      isCancelling={false}
      changePlan={undefined}
      isChangePlanOpen={false}
      isCancelOpen={false}
      onSelectPlan={noop}
      onChangePlanConfirm={noop}
      onChangePlanClose={noop}
      onCancelOpen={noop}
      onCancelClose={noop}
      onCancelConfirm={noop}
    />
  );
}

afterEach(cleanup);

describe('cancelled subscription', () => {
  it('shows when it ends and offers no change or second cancel', () => {
    renderView('2026-12-15T00:00:00Z');

    expect(screen.getByText('cancelled')).toBeTruthy();
    expect(screen.queryByText('active')).toBeNull();
    expect(screen.getByText('endsOn')).toBeTruthy();
    expect(screen.getByText('endDate')).toBeTruthy();
    expect(screen.queryByText('renewalDate')).toBeNull();
    expect(screen.queryByText('changePlan')).toBeNull();
    expect(screen.queryByRole('button', { name: 'title' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'currentPlan' })).toBeNull();
  });

  it('leaves a renewing subscription as it was', () => {
    renderView(null);

    expect(screen.getByText('active')).toBeTruthy();
    expect(screen.getByText('renewalDate')).toBeTruthy();
    expect(screen.queryByText('endsOn')).toBeNull();
    expect(screen.getByRole('button', { name: 'title' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'currentPlan' })).toBeTruthy();
  });
});
