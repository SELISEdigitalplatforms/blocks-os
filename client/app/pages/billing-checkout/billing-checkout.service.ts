import { getRuntimeEnv } from "@/lib/runtime-env";

/**
 * Billing's public checkout API (`/checkout/v1/sessions/{id}` on billing's host, `BLOCKS_BILLING_BASE_URL`).
 * The session's own key (`Checkout-Key`) is the only credential: no Blocks token or cookie is sent.
 * Enums come as SNAKE_CASE_UPPER names; amounts are minor units of the quote's currency.
 */

/** A checkout session's status (`CheckoutStatus`). */
export type CheckoutStatus = "CREATED" | "AWAITING_PAYMENT" | "COMPLETED" | "EXPIRED" | "CANCELLED";

/** What the page does next (`PaymentUiState`): `REDIRECT` sends the customer to `redirectUrl`. */
export type PaymentUiState =
  "NONE" | "REDIRECT" | "EMBEDDED" | "PROCESSING" | "SUCCEEDED" | "FAILED";

export interface ICheckoutQuote {
  quoteId: string;
  lines: { description: string; amount: number }[];
  subtotal: number;
  discount: number;
  tax: number;
  total: number;
  amountDueNow: number;
  currency: string;
  nextCharge?: { date: string; amount: number } | null;
}

export interface ICheckoutView {
  id: string;
  status: CheckoutStatus | number;
  kind: string | number;
  expiresAt: string;
  subject: { name: string };
  plan: { code: string; name: string; option?: string | null; optionName?: string | null };
  quote?: ICheckoutQuote | null;
  payment: {
    state: PaymentUiState | number;
    provider?: string | null;
    redirectUrl?: string | null;
    failure?: { code: string; message: string } | null;
  };
  lastPaymentFailure?: { code: string; message: string } | null;
  successUrl: string;
  cancelUrl: string;
}

/** A refusal of the checkout API (a problem body: `code`, `detail`). */
export class CheckoutApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    message: string,
  ) {
    super(message);
    this.name = "CheckoutApiError";
  }
}

const STATUSES: CheckoutStatus[] = [
  "CREATED",
  "AWAITING_PAYMENT",
  "COMPLETED",
  "EXPIRED",
  "CANCELLED",
];
const PAYMENT_STATES: PaymentUiState[] = [
  "NONE",
  "REDIRECT",
  "EMBEDDED",
  "PROCESSING",
  "SUCCEEDED",
  "FAILED",
];

const enumName = <T extends string>(value: T | number | null | undefined, names: T[]): T | "" => {
  if (value === null || value === undefined) return "";
  if (typeof value === "number") return names[value - 1] ?? "";
  const wanted = value.replace(/[_\s-]/g, "").toUpperCase();
  return names.find((name) => name.replace(/_/g, "") === wanted) ?? "";
};

export const checkoutStatusOf = (view: ICheckoutView | null | undefined) =>
  enumName(view?.status, STATUSES);

export const paymentStateOf = (view: ICheckoutView | null | undefined) =>
  enumName(view?.payment?.state, PAYMENT_STATES);

/** Billing's host without a trailing slash; empty when the console is not configured with it. */
export const billingBaseUrl = () =>
  (getRuntimeEnv("BLOCKS_BILLING_BASE_URL") ?? "").trim().replace(/\/+$/, "");

const sessionUrl = (id: string, path = "") =>
  `${billingBaseUrl()}/checkout/v1/sessions/${encodeURIComponent(id)}${path}`;

async function send<T>(url: string, init: RequestInit): Promise<T> {
  let response: Response;
  try {
    response = await fetch(url, { ...init, credentials: "omit", cache: "no-store" });
  } catch {
    throw new CheckoutApiError(0, "network_error", "");
  }
  const body = (await response.json().catch(() => null)) as Record<string, unknown> | null;
  if (!response.ok) {
    const code = typeof body?.code === "string" ? body.code : "";
    const detail = typeof body?.detail === "string" ? body.detail : "";
    throw new CheckoutApiError(response.status, code, detail);
  }
  return body as T;
}

export const billingCheckoutService = {
  getSession(id: string, key: string): Promise<ICheckoutView> {
    return send(sessionUrl(id), {
      method: "GET",
      headers: { Accept: "application/json", "Checkout-Key": key },
    });
  },

  /** Confirms the quote the customer saw; the idempotency key makes a double click one request. */
  confirm(
    id: string,
    key: string,
    quoteId: string,
    idempotencyKey: string,
  ): Promise<ICheckoutView> {
    return send(sessionUrl(id, "/confirm"), {
      method: "POST",
      headers: {
        Accept: "application/json",
        "Content-Type": "application/json",
        "Checkout-Key": key,
        "Idempotency-Key": idempotencyKey,
      },
      body: JSON.stringify({ quoteId }),
    });
  },
};
