import { http } from "@/lib/http/http-client";

const BILLING_SUBPATH = "/api/os/Billing";

export const BILLING_ENDPOINTS = {
  /** The catalog's active plans. */
  PLANS: `${BILLING_SUBPATH}/Plans`,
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
  ladderRank?: number;
  pricingPage?: {
    tagline?: string | null;
    highlights?: string[] | null;
    popular?: boolean;
    order?: number | null;
  } | null;
}

/** A catalog plan and whether it is its product line's default. */
export interface IBillingPlanEntry {
  plan: IBillingPlan;
  isDefault: boolean;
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

  changePlan(payload: IChangePlanPayload): Promise<IBillingResponse<IBillingTermsChange>> {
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
