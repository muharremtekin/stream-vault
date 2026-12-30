import { cleanup, render, screen } from '@testing-library/react';
import { renderToString } from 'react-dom/server';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { AdminGuard } from '@/components/admin/admin-guard';
import { useAuthStore } from '@/lib/stores/auth-store';

const router = vi.hoisted(() => ({ replace: vi.fn() }));

vi.mock('next/navigation', () => ({ useRouter: () => router }));
vi.mock('next-intl', () => ({ useTranslations: () => (key: string) => key }));

/** Opens the page the way a reload does: server HTML first, then hydration. */
function loadPage(role: string) {
  useAuthStore
    .getState()
    .setAuth({ id: 'u1', email: 'a@b.co', role, profileCount: 0 }, 'access', 'refresh');
  const page = (
    <AdminGuard>
      <p>admin page</p>
    </AdminGuard>
  );
  const container = document.body.appendChild(document.createElement('div'));
  container.innerHTML = renderToString(page);
  render(page, { container, hydrate: true });
}

afterEach(() => {
  cleanup();
  document.body.innerHTML = '';
  useAuthStore.getState().logout();
  router.replace.mockClear();
});

describe('AdminGuard', () => {
  it('Sayfa yenilenir — kullanıcı admin — sayfada kalır', () => {
    loadPage('Admin');

    expect(screen.getByText('admin page')).toBeTruthy();
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('Sayfa yenilenir — kullanıcı admin değil — ana sayfaya gider', () => {
    loadPage('Premium');

    expect(screen.queryByText('admin page')).toBeNull();
    expect(router.replace).toHaveBeenCalledWith('/browse');
  });
});
