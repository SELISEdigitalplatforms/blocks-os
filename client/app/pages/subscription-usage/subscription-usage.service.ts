import { http } from "@/lib/http/http-client";

const BILLING_SUBPATH = "/api/os/Billing";

export const BILLING_ENDPOINTS = {
  /** The catalog's active plans. */
  PLANS: `${BILLING_SUBPATH}/Plans`,
  /** What each active plan costs and includes: a pricing page per product line. */
  PLAN_PREVIEWS: `${BILLING_SUBPATH}/PlanPreviews`,
  /** The project's billing subject and its subscriptions, newest first. */
  PROJECT_SUBSCRIPTION: `${BILLING_SUBPATH}/ProjectSubscription`,
  /** The project's usage per meter over [from, to) (UTC days); this month by default. */
  PROJECT_USAGE: `${BILLING_SUBPATH}/ProjectUsage`,
  /** The project's invoices, a page at a time. */
  PROJECT_INVOICES: `${BILLING_SUBPATH}/ProjectInvoices`,
  /** Changes (or, with `preview`, prices) the plan of the project's subscription. Owner only. */
  CHANGE_PLAN: `${BILLING_SUBPATH}/ChangePlan`,
} as const;

/** The error key the API answers (with 503) when billing is not set up on the host. */
export const BILLING_NOT_CONFIGURED = "billing_not_configured";

/**
 * An enum of billing's domain types. The OS API may write it as its name (`PastDue`, `PAST_DUE`)
 * or as its number, so the page reads it through `billingEnumName`.
 */
export type BillingEnum = string | number;

/** Billing's decimals (usage quantities) may come as numbers or as strings. */
export type BillingDecimal = number | string;

/** The body of every billing answer (the driver's response). */
export interface IBillingResponse<T> {
  isSuccess: boolean;
  data?: T | null;
  error?: string | null;
  message?: string | null;
  errors?: Record<string, string> | null;
}

/** One page of a billing list: `next` is the cursor for the next page, null at the end. */
export interface IBillingList<T> {
  items: T[];
  next?: string | null;
}

export interface IBillingPlan {
  code: string;
  name: string;
  description?: string | null;
  /** `Standard`, `Free` or `Custom` (contact sales), by name or number (see `PLAN_TYPES`). */
  type?: BillingEnum;
  ladderRank?: number;
  pricingPage?: {
    tagline?: string | null;
    highlights?: string[] | null;
    popular?: boolean;
    order?: number | null;
    contactSalesUrl?: string | null;
  } | null;
}

/** A catalog plan and whether it is its product line's default. */
export interface IBillingPlanEntry {
  plan: IBillingPlan;
  isDefault: boolean;
}

/** A price tier: `upTo` units at `unitPrice` (major units); no `upTo` is the rest. */
export interface IBillingPriceTier {
  upTo?: BillingDecimal | null;
  unitPrice: BillingDecimal;
}

export interface IBillingUsagePrice {
  meter: string;
  /** What is counted, singular (`API call`). */
  name: string;
  unitPrice?: BillingDecimal | null;
  /** How many units `unitPrice` buys; 1 when missing. */
  unitSize?: BillingDecimal | null;
  includedUnits?: BillingDecimal | null;
  tiers?: IBillingPriceTier[] | null;
}

/** A plan's prices for one billing period. */
export interface IBillingPlanOption {
  alias: string;
  name: string;
  /** The fixed fee in minor units; null when there is none (a free or custom plan, or a hidden price). */
  price?: { amount: number; cadence: BillingEnum } | null;
  /** Seat and overage prices, in major units. */
  unitPrices?: { name: string; unitPrice: BillingDecimal; unit: string }[] | null;
  usagePrices?: IBillingUsagePrice[] | null;
}

/** A plan as billing's pricing page shows it. */
export interface IBillingPlanPreview {
  code: string;
  description?: string | null;
  tagline?: string | null;
  highlights?: string[] | null;
  hidePrice?: boolean;
  options: IBillingPlanOption[];
  /** What the plan includes: `true`, a number, `unlimited` or a text. */
  features: { code: string; name: string; value?: string | null }[];
}

export interface IBillingPricingPage {
  productLine: string;
  currency: string;
  plans: IBillingPlanPreview[];
}

export interface IBillingScheduledEvent {
  id: string;
  type: BillingEnum;
  effectiveAt: string;
  status: BillingEnum;
  change?: { plan?: string | null } | null;
}

export interface IBillingSubscription {
  id: string;
  plan: string;
  option: string;
  currency: string;
  status: BillingEnum;
  startAt: string;
  trialEndAt?: string | null;
  scheduledCancelAt?: string | null;
  endAt?: string | null;
  scheduledEvents?: IBillingScheduledEvent[] | null;
}

export interface IProjectBillingSubscription {
  subject: { id: string; name: string };
  subscriptions: IBillingSubscription[];
  /** The project pays by invoice (collected offline): our team changes its plan, so the page offers no switch. */
  offline?: boolean;
}

export interface IBillingUsageGroup {
  scope?: string | null;
  label?: string | null;
  quantity: BillingDecimal;
}

export interface IBillingMeterUsage {
  meter: string;
  total: BillingDecimal;
  unit: string;
  groups?: IBillingUsageGroup[] | null;
}

/** A project's usage over the UTC days [from, to). */
export interface IBillingSubjectUsage {
  from: string;
  to: string;
  meters: IBillingMeterUsage[];
}

/** An invoice; amounts are in minor units of `currency`. */
export interface IBillingInvoice {
  id: string;
  number?: string | null;
  status: BillingEnum;
  paymentStatus: BillingEnum;
  currency: string;
  total: number;
  amountDue: number;
  amountRemaining?: number;
  issueDate?: string | null;
  periodStart?: string | null;
  periodEnd?: string | null;
  createdAt?: string;
}

export interface IBillingIntentLine {
  charge: string;
  start: string;
  end: string;
  amount: number;
}

/** What a plan change bills: its lines' amounts are minor units of `currency`. */
export interface IBillingIntent {
  kind: BillingEnum;
  currency: string;
  periodStart: string;
  periodEnd: string;
  lines: IBillingIntentLine[];
}

/** A plan change, or its preview. */
export interface IBillingTermsChange {
  subscription: IBillingSubscription;
  intents: IBillingIntent[];
  classification?: BillingEnum | null;
  scheduledEvent?: { id: string; effectiveAt: string } | null;
}

/**
 * The answer of a plan change that must be paid first (the account has no payment method and the change
 * bills now): nothing changed yet, and the customer pays at `checkoutUrl` (billing's checkout).
 */
export interface IProjectPlanCheckout {
  checkoutUrl: string;
  sessionId: string;
  amountDueNow: number;
  currency: string;
  expiresAt: string;
}

/** The checkout URL of a plan change's answer, when it must be paid first. */
export const planCheckoutUrl = (
  change: IBillingTermsChange | IProjectPlanCheckout | null | undefined,
): string | null => {
  const url = (change as IProjectPlanCheckout | null | undefined)?.checkoutUrl;
  return typeof url === "string" && url ? url : null;
};

export interface IUsageQuery {
  tenantGroupId: string;
  /** `yyyy-MM-dd`, inclusive. */
  from?: string;
  /** `yyyy-MM-dd`, exclusive. */
  to?: string;
  byScope?: boolean;
}

export interface IInvoicesQuery {
  tenantGroupId: string;
  after?: string | null;
  limit?: number;
}

export interface IChangePlanPayload {
  tenantGroupId: string;
  plan: string;
  option?: string | null;
  subscriptionId?: string | null;
  preview?: boolean;
}

const query = (values: Record<string, string | number | boolean | null | undefined>) => {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(values)) {
    if (value === undefined || value === null || value === "") continue;
    params.set(key, String(value));
  }
  return params.toString();
};

export class SubscriptionUsageService {
  getPlans(): Promise<IBillingResponse<IBillingList<IBillingPlanEntry>>> {
    return http.get(BILLING_ENDPOINTS.PLANS);
  }

  /** Prices are in `currency`, or in the default plan's when it is missing. */
  getPlanPreviews(currency?: string | null): Promise<IBillingResponse<IBillingPricingPage[]>> {
    const search = query({ currency });
    return http.get(
      search ? `${BILLING_ENDPOINTS.PLAN_PREVIEWS}?${search}` : BILLING_ENDPOINTS.PLAN_PREVIEWS,
    );
  }

  getProjectSubscription(
    tenantGroupId: string,
  ): Promise<IBillingResponse<IProjectBillingSubscription>> {
    return http.get(`${BILLING_ENDPOINTS.PROJECT_SUBSCRIPTION}?${query({ tenantGroupId })}`);
  }

  getProjectUsage(usage: IUsageQuery): Promise<IBillingResponse<IBillingSubjectUsage>> {
    return http.get(
      `${BILLING_ENDPOINTS.PROJECT_USAGE}?${query({
        tenantGroupId: usage.tenantGroupId,
        from: usage.from,
        to: usage.to,
        byScope: usage.byScope ? true : undefined,
      })}`,
    );
  }

  getProjectInvoices(
    invoices: IInvoicesQuery,
  ): Promise<IBillingResponse<IBillingList<IBillingInvoice>>> {
    return http.get(
      `${BILLING_ENDPOINTS.PROJECT_INVOICES}?${query({
        tenantGroupId: invoices.tenantGroupId,
        after: invoices.after,
        limit: invoices.limit,
      })}`,
    );
  }

  /** A preview answers the change; a change answers it, or a checkout when it must be paid first. */
  changePlan(
    payload: IChangePlanPayload,
  ): Promise<IBillingResponse<IBillingTermsChange | IProjectPlanCheckout>> {
    return http.post(BILLING_ENDPOINTS.CHANGE_PLAN, {
      tenantGroupId: payload.tenantGroupId,
      plan: payload.plan,
      option: payload.option ?? null,
      subscriptionId: payload.subscriptionId ?? null,
      preview: payload.preview ?? false,
    });
  }
}

export const subscriptionUsageService = new SubscriptionUsageService();
