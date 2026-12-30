import type { SubscriptionTier } from '@/lib/types/common';

export interface Plan {
  id: string;
  name: string;
  tier: SubscriptionTier;
  priceMonthly: number;
  maxScreens: number;
  maxQuality: string;
  features: string;
  isActive: boolean;
}

export interface Subscription {
  id: string;
  userId: string;
  plan: Plan;
  status: string;
  periodStart: string;
  periodEnd: string;
  autoRenew: boolean;
  cancelledAt: string | null;
  createdAt: string;
}

export interface Invoice {
  id: string;
  subscriptionId: string;
  invoiceNumber: string;
  amount: number;
  currency: string;
  periodStart: string;
  periodEnd: string;
  issuedAt: string;
}

export interface Payment {
  id: string;
  subscriptionId: string;
  amount: number;
  currency: string;
  status: string;
  transactionId: string | null;
  cardLastFour: string;
  createdAt: string;
}

export interface CreateSubscriptionRequest {
  planId: string;
  cardNumber: string;
}

export interface CreateSubscriptionResult {
  subscriptionId: string;
  userId: string;
  planId: string;
  planName: string;
  tier: SubscriptionTier;
  status: string;
  periodStart: string;
  periodEnd: string;
  amountCharged: number;
  currency: string;
}

export interface ChangePlanRequest {
  newPlanId: string;
  cardNumber: string;
}

export interface ChangePlanResult {
  subscriptionId: string;
  oldPlanId: string;
  oldPlanName: string;
  newPlanId: string;
  newPlanName: string;
  newTier: SubscriptionTier;
  priceDifference: number;
  status: string;
}

export interface CancelSubscriptionResult {
  subscriptionId: string;
  status: string;
  cancelledAt: string;
  periodEnd: string;
}
