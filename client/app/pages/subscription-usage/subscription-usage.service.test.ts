import { beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/lib/http/http-client";
import {
  BILLING_ENDPOINTS,
  SubscriptionUsageService,
} from "@/pages/subscription-usage/subscription-usage.service";
import {
  billingEnumName,
  billingErrorMessage,
  currentSubscription,
  formatMinor,
  isBillingNotConfigured,
  pendingPlanChange,
  sortPlans,
  SUBSCRIPTION_STATUSES,
  summarizePlanChange,
  usageRange,
} from "@/pages/subscription-usage/subscription-usage.utils";

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());

describe("SubscriptionUsageService", () => {
  let service: SubscriptionUsageService;

  beforeEach(() => {
    service = new SubscriptionUsageService();
    vi.clearAllMocks();
    vi.mocked(http.get).mockResolvedValue({ isSuccess: true, data: null });
    vi.mocked(http.post).mockResolvedValue({ isSuccess: true, data: null });
  });

  it("reads the plans", async () => {
    await service.getPlans();
    expect(http.get).toHaveBeenCalledWith("/api/os/Billing/Plans");
  });

  it("reads the project's subscription", async () => {
    await service.getProjectSubscription("grp 1");
    expect(http.get).toHaveBeenCalledWith(
      `${BILLING_ENDPOINTS.PROJECT_SUBSCRIPTION}?tenantGroupId=grp+1`,
    );
  });

  it("reads the usage of the given days, per environment when asked", async () => {
    await service.getProjectUsage({
      tenantGroupId: "grp-1",
      from: "2026-12-01",
      to: "2026-12-11",
      byScope: true,
    });
    expect(http.get).toHaveBeenCalledWith(
      `${BILLING_ENDPOINTS.PROJECT_USAGE}?tenantGroupId=grp-1&from=2026-12-01&to=2026-12-11&byScope=true`,
    );
  });

  it("leaves out the usage filters that are not set", async () => {
    await service.getProjectUsage({ tenantGroupId: "grp-1" });
    expect(http.get).toHaveBeenCalledWith(`${BILLING_ENDPOINTS.PROJECT_USAGE}?tenantGroupId=grp-1`);
  });

  it("reads a page of invoices after a cursor", async () => {
    await service.getProjectInvoices({ tenantGroupId: "grp-1", after: "c1", limit: 20 });
    expect(http.get).toHaveBeenCalledWith(
      `${BILLING_ENDPOINTS.PROJECT_INVOICES}?tenantGroupId=grp-1&after=c1&limit=20`,
    );
  });

  it("posts a plan change, a preview unless told otherwise", async () => {
    await service.changePlan({ tenantGroupId: "grp-1", plan: "pro", preview: true });
    expect(http.post).toHaveBeenCalledWith("/api/os/Billing/ChangePlan", {
      tenantGroupId: "grp-1",
      plan: "pro",
      option: null,
      subscriptionId: null,
      preview: true,
    });

    await service.changePlan({ tenantGroupId: "grp-1", plan: "pro", subscriptionId: "sub_1" });
    expect(http.post).toHaveBeenLastCalledWith(BILLING_ENDPOINTS.CHANGE_PLAN, {
      tenantGroupId: "grp-1",
      plan: "pro",
      option: null,
      subscriptionId: "sub_1",
      preview: false,
    });
  });
});

describe("subscription usage mapping", () => {
  it("reads billing enums as names, numbers or upper snake case", () => {
    expect(billingEnumName("PastDue", SUBSCRIPTION_STATUSES)).toBe("PastDue");
    expect(billingEnumName("PAST_DUE", SUBSCRIPTION_STATUSES)).toBe("PastDue");
    expect(billingEnumName(4, SUBSCRIPTION_STATUSES)).toBe("PastDue");
    expect(billingEnumName("Mystery", SUBSCRIPTION_STATUSES)).toBe("Mystery");
    expect(billingEnumName(null, SUBSCRIPTION_STATUSES)).toBe("");
  });

  it("picks the newest live subscription", () => {
    const sub = (id: string, status: string | number) =>
      ({ id, status, plan: "p", option: "", currency: "USD", startAt: "" }) as const;
    expect(currentSubscription([sub("a", "Cancelled"), sub("b", 3), sub("c", "Active")])?.id).toBe(
      "b",
    );
    expect(currentSubscription([sub("a", "ENDED")])).toBeNull();
    expect(currentSubscription(undefined)).toBeNull();
  });

  it("finds a pending scheduled plan change", () => {
    const event = {
      id: "e1",
      type: "PlanChange",
      status: "Pending",
      effectiveAt: "2027-01-01",
      change: { plan: "pro" },
    };
    const subscription = {
      id: "s",
      plan: "starter",
      option: "",
      currency: "USD",
      status: "Active",
      startAt: "",
      scheduledEvents: [{ ...event, id: "e0", status: "Applied" }, event],
    };
    expect(pendingPlanChange(subscription)?.id).toBe("e1");
    expect(pendingPlanChange(null)).toBeNull();
  });

  it("orders plans by the pricing page, then the ladder", () => {
    const entry = (code: string, ladderRank: number, order?: number) => ({
      plan: { code, name: code, ladderRank, pricingPage: { order } },
      isDefault: false,
    });
    expect(
      sortPlans([entry("c", 3), entry("b", 2), entry("a", 9, 1)]).map((e) => e.plan.code),
    ).toEqual(["a", "b", "c"]);
  });

  it("formats minor units in the currency's own decimals", () => {
    expect(formatMinor(4900, "usd")).toBe("$49.00");
    expect(formatMinor(500, "JPY")).toBe("¥500");
  });

  it("covers today in every usage range", () => {
    const now = new Date("2026-12-10T15:00:00Z");
    expect(usageRange("THIS_MONTH", now)).toEqual({ from: "2026-12-01", to: "2026-12-11" });
    expect(usageRange("LAST_7_DAYS", now)).toEqual({ from: "2026-12-04", to: "2026-12-11" });
    expect(usageRange("LAST_30_DAYS", now)).toEqual({ from: "2026-11-11", to: "2026-12-11" });
  });

  it("recognises the billing-not-configured refusal and nothing else", () => {
    expect(isBillingNotConfigured({ status: 503, errors: { billing_not_configured: "x" } })).toBe(
      true,
    );
    expect(
      isBillingNotConfigured({ status: 503, errors: { errors: { billing_not_configured: "x" } } }),
    ).toBe(true);
    expect(isBillingNotConfigured({ status: 503, errors: { unavailable: "x" } })).toBe(false);
    expect(isBillingNotConfigured({ status: 400, errors: { billing_not_configured: "x" } })).toBe(
      false,
    );
    expect(isBillingNotConfigured(undefined)).toBe(false);
  });

  it("reads a refusal's message", () => {
    expect(billingErrorMessage({ status: 409, errors: { plan: "Unknown plan" } })).toBe(
      "Unknown plan",
    );
    expect(billingErrorMessage({ status: 409, errors: { message: "Detail", errors: {} } })).toBe(
      "Detail",
    );
    expect(billingErrorMessage({ status: 500 })).toBeUndefined();
  });

  it("sums what a plan change bills", () => {
    const summary = summarizePlanChange(
      {
        subscription: { id: "s", plan: "pro", option: "", currency: "EUR", status: 3, startAt: "" },
        classification: 2,
        scheduledEvent: { id: "", effectiveAt: "2027-01-01T00:00:00Z" },
        intents: [
          {
            kind: "CREDIT_NOTE",
            currency: "EUR",
            periodStart: "2026-12-10",
            periodEnd: "2027-01-01",
            lines: [{ charge: "base", start: "2026-12-10", end: "2027-01-01", amount: -1200 }],
          },
          {
            kind: "Adjustment",
            currency: "EUR",
            periodStart: "2026-12-10",
            periodEnd: "2027-01-01",
            lines: [{ charge: "base", start: "2026-12-10", end: "2027-01-01", amount: 300 }],
          },
        ],
      },
      "USD",
    );
    expect(summary).toMatchObject({
      kind: "Downgrade",
      effectiveAt: "2027-01-01T00:00:00Z",
      currency: "EUR",
      // The credit does not lower the charge: billing gives it apart.
      dueNow: 300,
      credit: 1200,
    });
    expect(summary.lines).toHaveLength(2);
    expect(summarizePlanChange(null, "USD")).toMatchObject({
      dueNow: 0,
      credit: 0,
      lines: [],
      currency: "USD",
    });
  });
});
