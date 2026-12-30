'use client';

import { useEffect } from 'react';

import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { useTranslations } from 'next-intl';
import { toast } from 'sonner';

import { getCurrentUser } from '@/lib/api/auth';
import { refreshSession } from '@/lib/api/client';
import {
  getPlans,
  getMySubscription,
  subscribe,
  changePlan,
  cancelSubscription,
  getInvoices,
} from '@/lib/api/subscription';
import { useAuthStore } from '@/lib/stores/auth-store';
import { getErrorStatus } from '@/lib/utils/error';
import type { User } from '@/lib/types/auth';
import type { SubscriptionTier } from '@/lib/types/common';
import type {
  CreateSubscriptionRequest,
  ChangePlanRequest,
  Subscription,
} from '@/lib/types/subscription';

type WithIdempotencyKey<T> = T & { idempotencyKey: string };

const ROLE_CHECK_COUNT = 10;
const ROLE_CHECK_INTERVAL = 1_000;

const getUserId = () => useAuthStore.getState().user?.id;

/** Returns null when the role does not arrive in time or the account changes. */
async function waitForRole(
  tier: SubscriptionTier,
  isSameAccount: () => boolean
): Promise<User | null> {
  for (let check = 0; check < ROLE_CHECK_COUNT; check++) {
    if (check > 0) await new Promise((resolve) => setTimeout(resolve, ROLE_CHECK_INTERVAL));
    if (!isSameAccount()) return null;

    // A failed check counts as "not yet": the plan is already paid for
    const user = await getCurrentUser().catch(() => null);
    // A plan never changes the role of an admin
    if (user?.role === tier || user?.role === 'Admin') return user;
  }
  return null;
}

/**
 * Gives the session the role of the new plan. user-service learns the role
 * through RabbitMQ, and the other services see it only in a new token.
 * Returns false when the session still has the old role.
 */
async function applyRoleToSession(
  tier: SubscriptionTier,
  userId: string | undefined
): Promise<boolean> {
  const isSameAccount = () => getUserId() === userId;

  try {
    const user = await waitForRole(tier, isSameAccount);
    // After a sign-out there is no session left to update
    if (!isSameAccount()) return true;

    await refreshSession();
    if (!user) return false;

    useAuthStore.getState().setUser(user);
    if (user.role === tier) useAuthStore.getState().setSubscriptionTier(tier);
    return true;
  } catch {
    // The payment went through, so this must not look like a failed payment
    return false;
  }
}

export function useSubscription() {
  const t = useTranslations('api');
  const queryClient = useQueryClient();
  const isAuthenticated = useAuthStore((s) => s.accessToken !== null);
  const setSubscriptionTier = useAuthStore((s) => s.setSubscriptionTier);

  const plansQuery = useQuery({
    queryKey: ['subscription', 'plans'],
    queryFn: getPlans,
    staleTime: 10 * 60_000,
  });

  const subscriptionQuery = useQuery({
    queryKey: ['subscription', 'me'],
    queryFn: getMySubscription,
    enabled: isAuthenticated,
    staleTime: 2 * 60_000,
  });

  // Sync subscription tier to auth store
  useEffect(() => {
    if (subscriptionQuery.data?.plan?.tier) {
      setSubscriptionTier(subscriptionQuery.data.plan.tier);
    }
  }, [subscriptionQuery.data, setSubscriptionTier]);

  const updateRole = async (tier: SubscriptionTier, userId: string | undefined) => {
    const isApplied = await applyRoleToSession(tier, userId);
    if (!isApplied) toast.info(t('roleUpdatePending'));
  };

  // The page shows the new plan only when the user can watch with it
  const handleNewPlan = async (tier: SubscriptionTier, userId: string | undefined) => {
    await updateRole(tier, userId);
    queryClient.invalidateQueries({ queryKey: ['subscription'] });
  };

  // The payment may have gone through without us hearing of it, so look again
  const refreshAfterUnclearResult = async (error: unknown, userId: string | undefined) => {
    const status = getErrorStatus(error);
    if (status !== undefined && status !== 409 && status < 500) return;

    await queryClient.invalidateQueries({ queryKey: ['subscription'] });
    const current = queryClient.getQueryData<Subscription | null>(['subscription', 'me']);
    if (current?.status !== 'Active') return;
    if (current.plan.tier !== useAuthStore.getState().user?.role) {
      await updateRole(current.plan.tier, userId);
    }
  };

  const subscribeMutation = useMutation({
    mutationFn: ({ idempotencyKey, ...data }: WithIdempotencyKey<CreateSubscriptionRequest>) =>
      subscribe(data, idempotencyKey),
    // The user may sign out before the answer comes
    onMutate: getUserId,
    onSuccess: (result, _request, userId) => handleNewPlan(result.tier, userId),
    onError: (error, _request, userId) => {
      void refreshAfterUnclearResult(error, userId);
    },
  });

  const changePlanMutation = useMutation({
    mutationFn: ({ idempotencyKey, ...data }: WithIdempotencyKey<ChangePlanRequest>) =>
      changePlan(data, idempotencyKey),
    onMutate: getUserId,
    onSuccess: (result, _request, userId) => handleNewPlan(result.newTier, userId),
    onError: (error, _request, userId) => {
      void refreshAfterUnclearResult(error, userId);
    },
  });

  const cancelMutation = useMutation({
    mutationFn: cancelSubscription,
    onMutate: getUserId,
    onSuccess: async () => {
      queryClient.invalidateQueries({ queryKey: ['subscription'] });
      // The role stays until the period ends, so a failed refresh changes nothing
      await refreshSession().catch(() => undefined);
    },
    onError: (error, _request, userId) => {
      void refreshAfterUnclearResult(error, userId);
    },
  });

  const invoicesQuery = useQuery({
    queryKey: ['subscription', 'invoices'],
    queryFn: getInvoices,
    enabled: isAuthenticated,
    staleTime: 5 * 60_000,
  });

  return {
    plans: plansQuery.data ?? [],
    subscription: subscriptionQuery.data,
    invoices: invoicesQuery.data ?? [],
    isLoadingPlans: plansQuery.isLoading,
    isLoadingSubscription: subscriptionQuery.isLoading,
    subscribe: subscribeMutation.mutateAsync,
    changePlan: changePlanMutation.mutateAsync,
    cancel: cancelMutation.mutateAsync,
    isSubscribing: subscribeMutation.isPending,
    isChangingPlan: changePlanMutation.isPending,
    isCancelling: cancelMutation.isPending,
  };
}
