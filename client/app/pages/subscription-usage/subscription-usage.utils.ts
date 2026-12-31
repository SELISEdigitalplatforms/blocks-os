import { formatUiDate, formatUiNumber, uiDateLocale } from "@/lib/ui-locale";
import {
  BILLING_NOT_CONFIGURED,
  BillingDecimal,
  BillingEnum,
  IBillingIntent,
  IBillingPlan,
  IBillingPlanEntry,
  IBillingPlanPreview,
  IBillingPricingPage,
  IBillingScheduledEvent,
  IBillingSubscription,
  IBillingTermsChange,
} from "./subscription-usage.service";

// Billing's enums, in their numeric order (the numbers start at 1).
export const SUBSCRIPTION_STATUSES = [
  "Pending",
  "Trialing",
  "Active",
  "PastDue",
  "Unpaid",
  "TrialExpired",
  "Cancelled",
  "Aborted",
  "Ended",
] as const;
export const INVOICE_STATUSES = ["Draft", "Finalized", "Void", "Uncollectible", "Closed"] as const;
export const INVOICE_PAYMENT_STATUSES = [
  "Unpaid",
  "PartiallyPaid",
  "Paid",
  "Processing",
  "Failed",
  "Carried",
] as const;
export const CHANGE_KINDS = ["Upgrade", "Downgrade", "Lateral"] as const;
const INTENT_KINDS = ["Opening", "Renewal", "Adjustment", "CreditNote", "Final"] as const;
export const PLAN_TYPES = ["Standard", "Free", "Custom"] as const;
const SCHEDULED_EVENT_TYPES = [
  "PlanChange",
  "Cancel",
  "EndTrial",
  "QuantityChange",
  "Amendment",
  "RenewalTerms",
] as const;
const SCHEDULED_EVENT_STATUSES = ["Pending", "Applied", "Revoked"] as const;

const squash = (value: string) => value.replace(/[_\s-]/g, "").toLowerCase();

/**
 * The name of a billing enum value, as one of `names`: a number is its 1-based position, a string
 * matches ignoring case and underscores (`PAST_DUE`, `pastDue`, `PastDue`). An unknown value comes
 * back as its text, so the page still shows something.
 */
export function billingEnumName<T extends string>(
  value: BillingEnum | null | undefined,
  names: readonly T[],
): T | string {
  if (value === null || value === undefined) return "";
  if (typeof value === "number") return names[value - 1] ?? String(value);
  const wanted = squash(value);
  return names.find((name) => squash(name) === wanted) ?? value;
}

export const toNumber = (value: BillingDecimal | null | undefined): number => {
  const n = typeof value === "number" ? value : Number(value ?? 0);
  return Number.isFinite(n) ? n : 0;
};

const OVER: readonly string[] = ["Cancelled", "Aborted", "Ended"];

/**
 * The newest invoice: the latest issue date (else creation time), and on the same day the later id (billing's ids grow
 * with time). Billing lists invoices oldest first, so the first one is not the latest.
 */
export function latestInvoice<T extends { id: string; issueDate?: string | null; createdAt?: string | null }>(
  invoices: readonly T[],
): T | undefined {
  const keyOf = (invoice: T) => `${invoice.issueDate ?? invoice.createdAt ?? ""}|${invoice.id}`;
  return invoices.reduce<T | undefined>((latest, invoice) => (!latest || keyOf(invoice) > keyOf(latest) ? invoice : latest), undefined);
}

/** The project's live subscription (billing lists newest first), or null when none is live. */
export function currentSubscription(
  subscriptions: IBillingSubscription[] | null | undefined,
): IBillingSubscription | null {
  return (
    (subscriptions ?? []).find(
      (s) => !OVER.includes(billingEnumName(s.status, SUBSCRIPTION_STATUSES)),
    ) ?? null
  );
}

/** The plan change the subscription has scheduled and not yet applied, or null. */
export function pendingPlanChange(
  subscription: IBillingSubscription | null,
): IBillingScheduledEvent | null {
  return (
    subscription?.scheduledEvents?.find(
      (e) =>
        billingEnumName(e.type, SCHEDULED_EVENT_TYPES) === "PlanChange" &&
        billingEnumName(e.status, SCHEDULED_EVENT_STATUSES) === "Pending",
    ) ?? null
  );
}

/** Whether a plan is custom (priced by sales): it cannot be picked in the console. */
export function isCustomPlan(plan: IBillingPlan): boolean {
  return billingEnumName(plan.type, PLAN_TYPES) === "Custom";
}

/**
 * Whether a new project pays for the plan before it starts on it. Every project begins on the default plan, so only
 * another, standard plan has something to pay; `price` is its fee when known (a plan without one starts at once).
 */
export function mustBePaidFirst(entry: IBillingPlanEntry, price?: number | null): boolean {
  return (
    !entry.isDefault &&
    billingEnumName(entry.plan.type ?? "Standard", PLAN_TYPES) === "Standard" &&
    price !== 0
  );
}

/** A contact-sales link the page may open: an absolute http(s) URL or a mailto, else none. */
export function contactSalesHref(url?: string | null): string | undefined {
  const value = url?.trim();
  if (!value) return undefined;
  try {
    const parsed = new URL(value);
    return ["http:", "https:", "mailto:"].includes(parsed.protocol) ? parsed.href : undefined;
  } catch {
    return undefined;
  }
}

/** The plans in the catalog's order: the pricing page's order, then the ladder rank, then the name. */
export function sortPlans(entries: IBillingPlanEntry[] | null | undefined): IBillingPlanEntry[] {
  const order = (e: IBillingPlanEntry) => e.plan.pricingPage?.order ?? Number.MAX_SAFE_INTEGER;
  return [...(entries ?? [])].sort(
    (a, b) =>
      order(a) - order(b) ||
      (a.plan.ladderRank ?? 0) - (b.plan.ladderRank ?? 0) ||
      a.plan.name.localeCompare(b.plan.name),
  );
}

/** A plan's preview and the currency its prices are in. */
export type PlanPreview = IBillingPlanPreview & { currency: string };

export function planPreviewsByCode(
  pages: IBillingPricingPage[] | null | undefined,
): Record<string, PlanPreview> {
  return Object.fromEntries(
    (pages ?? []).flatMap((page) =>
      page.plans.map((plan) => [plan.code, { ...plan, currency: page.currency }] as const),
    ),
  );
}

// Billing numbers a cadence by its length in months, not by position.
const CADENCES: Record<string, string> = {
  "1": "MONTHLY",
  "3": "QUARTERLY",
  "6": "SEMIANNUAL",
  "12": "ANNUAL",
};

/** `MONTHLY`, `QUARTERLY`, `SEMIANNUAL` or `ANNUAL`, from billing's name or number. */
export const cadenceName = (cadence: BillingEnum): string =>
  CADENCES[String(cadence)] ?? String(cadence).toUpperCase();

/** A unit price in major units, with every decimal it has (`CHF 0.0005`). */
export function formatUnitPrice(value: BillingDecimal, currency: string): string {
  const code = currency.toUpperCase();
  const digits = fractionDigits(code);
  return formatUiNumber(toNumber(value), {
    style: "currency",
    currency: code,
    minimumFractionDigits: digits,
    maximumFractionDigits: Math.max(digits, 10),
  });
}

/** How many minor units make a major one (2 for USD, 0 for JPY); the digits do not depend on the language. */
const fractionDigits = (currency: string): number => {
  try {
    return (
      new Intl.NumberFormat(uiDateLocale(), { style: "currency", currency }).resolvedOptions()
        .maximumFractionDigits ?? 2
    );
  } catch {
    return 2;
  }
};

/** An amount in minor units (cents) of `currency`, formatted in the UI language (`$12.50`). */
export function formatMinor(amount: number, currency: string): string {
  const code = (currency || "").toUpperCase();
  const digits = fractionDigits(code || "USD");
  const major = amount / 10 ** digits;
  try {
    return formatUiNumber(major, { style: "currency", currency: code });
  } catch {
    return `${formatUiNumber(major, { minimumFractionDigits: digits, maximumFractionDigits: digits })} ${code}`.trim();
  }
}

const BARE_DATE = /^\d{4}-\d{2}-\d{2}$/;

/** A `yyyy-MM-dd` date or an ISO instant, as a short date in the UI language; "" when missing. */
export function formatBillingDate(value: string | null | undefined): string {
  if (!value) return "";
  // A bare date is a UTC calendar day: read and show it in UTC so it does not shift a day west of UTC.
  const bare = BARE_DATE.test(value);
  const date = new Date(bare ? `${value}T00:00:00Z` : value);
  if (Number.isNaN(date.getTime())) return value;
  return formatUiDate(date, {
    intl: { year: "numeric", month: "short", day: "numeric", timeZone: bare ? "UTC" : undefined },
    englishLocale: "en-US",
  });
}

export type UsageRangeId = "THIS_MONTH" | "LAST_7_DAYS" | "LAST_30_DAYS" | "LAST_90_DAYS";
export const USAGE_RANGES: readonly UsageRangeId[] = [
  "THIS_MONTH",
  "LAST_7_DAYS",
  "LAST_30_DAYS",
  "LAST_90_DAYS",
];

const isoDay = (date: Date) => date.toISOString().slice(0, 10);

/** The UTC days [from, to) of a range: up to and including today. */
export function usageRange(
  range: UsageRangeId,
  now: Date = new Date(),
): { from: string; to: string } {
  const today = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate()));
  const to = new Date(today);
  to.setUTCDate(to.getUTCDate() + 1);
  if (range === "THIS_MONTH") {
    return {
      from: isoDay(new Date(Date.UTC(today.getUTCFullYear(), today.getUTCMonth(), 1))),
      to: isoDay(to),
    };
  }
  const days = range === "LAST_7_DAYS" ? 7 : range === "LAST_30_DAYS" ? 30 : 90;
  const from = new Date(to);
  from.setUTCDate(from.getUTCDate() - days);
  return { from: isoDay(from), to: isoDay(to) };
}

/** Whether a request failed because billing is not configured on the host (503 `billing_not_configured`). */
export function isBillingNotConfigured(error: unknown): boolean {
  if (typeof error !== "object" || error === null) return false;
  const { status, errors } = error as { status?: unknown; errors?: unknown };
  if (status !== 503 || typeof errors !== "object" || errors === null) return false;
  // The client keeps the body's `errors`; fall back to a whole body in case it kept that instead.
  const body = errors as Record<string, unknown>;
  const nested = body.errors as Record<string, unknown> | undefined;
  return BILLING_NOT_CONFIGURED in body || Boolean(nested && BILLING_NOT_CONFIGURED in nested);
}

export const httpStatusOf = (error: unknown): number | undefined => {
  const status = (error as { status?: unknown } | null)?.status;
  return typeof status === "number" ? status : undefined;
};

/** The first readable message of a failed request (the API's field errors or billing's detail). */
export function billingErrorMessage(error: unknown): string | undefined {
  const errors = (error as { errors?: unknown } | null)?.errors;
  if (typeof errors !== "object" || errors === null) return undefined;
  const body = errors as Record<string, unknown>;
  if (typeof body.message === "string" && body.message) return body.message;
  const nested =
    typeof body.errors === "object" && body.errors
      ? (body.errors as Record<string, unknown>)
      : body;
  const first = Object.values(nested).find((v) => typeof v === "string" && v.trim());
  return typeof first === "string" ? first : undefined;
}

export interface IPlanChangeSummary {
  kind: string;
  /** When the change takes effect; null when it is immediate. */
  effectiveAt: string | null;
  currency: string;
  /** What the change charges at once (minor units), before any credit. */
  dueNow: number;
  /**
   * What is given back for the unused time of the old plan (minor units, positive). It is a credit note of its own: it goes
   * to the invoice it corrects when that is unpaid, else to the balance, and does not lower `dueNow`.
   */
  credit: number;
  lines: { charge: string; start: string; end: string; amount: number }[];
}

/** What a plan change (or its preview) bills, flattened for display. */
export function summarizePlanChange(
  change: IBillingTermsChange | null | undefined,
  fallbackCurrency = "",
): IPlanChangeSummary {
  const intents: IBillingIntent[] = change?.intents ?? [];
  const sumOf = (some: IBillingIntent[]) =>
    some.flatMap((intent) => intent.lines ?? []).reduce((sum, l) => sum + toNumber(l.amount), 0);
  const isCreditNote = (intent: IBillingIntent) =>
    billingEnumName(intent.kind, INTENT_KINDS) === "CreditNote";
  const lines = intents.flatMap((intent) =>
    (intent.lines ?? []).map((line) => ({
      charge: line.charge,
      start: line.start,
      end: line.end,
      amount: toNumber(line.amount),
    })),
  );
  const effectiveAt = change?.scheduledEvent?.effectiveAt ?? null;
  return {
    kind: billingEnumName(change?.classification, CHANGE_KINDS),
    effectiveAt,
    currency: intents[0]?.currency || change?.subscription?.currency || fallbackCurrency,
    dueNow: Math.max(0, sumOf(intents.filter((intent) => !isCreditNote(intent)))),
    credit: Math.max(0, -sumOf(intents.filter(isCreditNote))),
    lines,
  };
}
