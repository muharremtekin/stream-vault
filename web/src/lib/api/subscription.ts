import { apiClient } from '@/lib/api/client';
import { getErrorStatus } from '@/lib/utils/error';
import type {
  Plan,
  Subscription,
  Invoice,
  Payment,
  CreateSubscriptionRequest,
  CreateSubscriptionResult,
  ChangePlanRequest,
  ChangePlanResult,
  CancelSubscriptionResult,
} from '@/lib/types/subscription';

export async function getPlans(): Promise<Plan[]> {
  const response = await apiClient.get<Plan[]>('/api/plans');
  return response.data;
}

/** `idempotencyKey` names the payment attempt: a repeated key is never charged twice. */
export async function subscribe(
  data: CreateSubscriptionRequest,
  idempotencyKey: string
): Promise<CreateSubscriptionResult> {
  const response = await apiClient.post<CreateSubscriptionResult>(
    '/api/subscriptions',
    data,
    { headers: { 'Idempotency-Key': idempotencyKey } }
  );
  return response.data;
}

/**
 * Null when the user has none. A 404 must not be an error here: React Query would
 * keep showing the old subscription after it has expired.
 */
export async function getMySubscription(): Promise<Subscription | null> {
  try {
    const response = await apiClient.get<Subscription>('/api/subscriptions/me');
    return response.data;
  } catch (error: unknown) {
    if (getErrorStatus(error) === 404) return null;
    throw error;
  }
}

/** See `subscribe` for `idempotencyKey`. */
export async function changePlan(
  data: ChangePlanRequest,
  idempotencyKey: string
): Promise<ChangePlanResult> {
  const response = await apiClient.put<ChangePlanResult>(
    '/api/subscriptions/me/plan',
    data,
    { headers: { 'Idempotency-Key': idempotencyKey } }
  );
  return response.data;
}

export async function cancelSubscription(): Promise<CancelSubscriptionResult> {
  const response = await apiClient.post<CancelSubscriptionResult>(
    '/api/subscriptions/me/cancel'
  );
  return response.data;
}

export async function getInvoices(): Promise<Invoice[]> {
  const response = await apiClient.get<Invoice[]>(
    '/api/subscriptions/me/invoices'
  );
  return response.data;
}

export async function getPayments(
  limit?: number,
  offset?: number
): Promise<Payment[]> {
  const response = await apiClient.get<Payment[]>(
    '/api/subscriptions/me/payments',
    { params: { ...(limit ? { limit } : {}), ...(offset ? { offset } : {}) } }
  );
  return response.data;
}
