'use client';

import { useEffect } from 'react';

import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';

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
import type {
  CreateSubscriptionRequest,
  ChangePlanRequest,
} from '@/lib/types/subscription';

type WithIdempotencyKey<T> = T & { idempotencyKey: string };

export function useSubscription() {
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

  // The payment may have gone through without us hearing of it, so look again
  const refreshAfterUnclearResult = (error: unknown) => {
    const status = getErrorStatus(error);
    if (status === undefined || status === 409 || status >= 500) {
      queryClient.invalidateQueries({ queryKey: ['subscription'] });
    }
  };

  const subscribeMutation = useMutation({
    mutationFn: ({ idempotencyKey, ...data }: WithIdempotencyKey<CreateSubscriptionRequest>) =>
      subscribe(data, idempotencyKey),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['subscription'] });
    },
    onError: refreshAfterUnclearResult,
  });

  const changePlanMutation = useMutation({
    mutationFn: ({ idempotencyKey, ...data }: WithIdempotencyKey<ChangePlanRequest>) =>
      changePlan(data, idempotencyKey),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['subscription'] });
    },
    onError: refreshAfterUnclearResult,
  });

  const cancelMutation = useMutation({
    mutationFn: cancelSubscription,
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['subscription'] });
    },
    onError: refreshAfterUnclearResult,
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
