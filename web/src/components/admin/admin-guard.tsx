'use client';

import { useEffect } from 'react';
import { useRouter } from 'next/navigation';
import { useTranslations } from 'next-intl';

import { useAuthStore } from '@/lib/stores/auth-store';
import { SUBSCRIPTION_TIERS } from '@/lib/types/common';

interface AdminGuardProps {
  children: React.ReactNode;
}

export function AdminGuard({ children }: AdminGuardProps) {
  const t = useTranslations('admin');
  const router = useRouter();
  const user = useAuthStore((s) => s.user);
  const isAdmin = user?.role === SUBSCRIPTION_TIERS.Admin;

  useEffect(() => {
    // Ask the store: the first render after a page load has no user yet
    if (useAuthStore.getState().user?.role !== SUBSCRIPTION_TIERS.Admin) {
      router.replace('/browse');
    }
  }, [isAdmin, router]);

  if (!user) {
    return (
      <div className="flex min-h-[60vh] items-center justify-center">
        <p className="text-muted-foreground">{t('redirecting')}</p>
      </div>
    );
  }

  if (!isAdmin) {
    return (
      <div className="flex min-h-[60vh] items-center justify-center">
        <p className="text-muted-foreground">{t('accessDenied')}</p>
      </div>
    );
  }

  return <>{children}</>;
}
