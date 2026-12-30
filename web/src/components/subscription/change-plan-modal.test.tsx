import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { ChangePlanModal } from '@/components/subscription/change-plan-modal';
import type { Plan } from '@/lib/types/subscription';

vi.mock('next-intl', () => ({ useTranslations: () => (key: string) => key }));

const plan = (name: string, tier: Plan['tier'], priceMonthly: number): Plan => ({
  id: name,
  name,
  tier,
  priceMonthly,
  maxScreens: 1,
  maxQuality: '720p',
  features: '',
  isActive: true,
});

function renderDialog(isChanging: boolean) {
  const onClose = vi.fn();
  render(
    <ChangePlanModal
      isOpen
      onClose={onClose}
      currentPlan={plan('Basic', 'Basic', 50)}
      newPlan={plan('Premium', 'Premium', 120)}
      onConfirm={vi.fn()}
      isChanging={isChanging}
    />
  );
  return onClose;
}

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

describe('ChangePlanModal', () => {
  it('Kart numarası — yazılırken — odak alanda kalır', () => {
    renderDialog(false);
    vi.runAllTimers();
    const input = screen.getByPlaceholderText('cardNumberPlaceholder');
    input.focus();

    fireEvent.change(input, { target: { value: '4' } });
    vi.runAllTimers();

    expect(document.activeElement).toBe(input);
  });

  it('Escape — ödeme sürerken — pencere kapanmaz', () => {
    const onClose = renderDialog(true);

    fireEvent.keyDown(document, { key: 'Escape' });

    expect(onClose).not.toHaveBeenCalled();
  });

  it('Escape — ödeme yokken — pencere kapanır', () => {
    const onClose = renderDialog(false);

    fireEvent.keyDown(document, { key: 'Escape' });

    expect(onClose).toHaveBeenCalledTimes(1);
  });
});
