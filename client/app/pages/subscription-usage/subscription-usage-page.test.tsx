import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";

const h = vi.hoisted(() => ({
  getPlans: vi.fn(),
  getPlanPreviews: vi.fn(),
  getProjectSubscription: vi.fn(),
  getProjectUsage: vi.fn(),
  getProjectInvoices: vi.fn(),
  changePlan: vi.fn(),
  showSuccessToast: vi.fn(),
  navigateTo: vi.fn(),
  isOwner: true,
}));

vi.mock("@/pages/subscription-usage/subscription-usage.service", async (importOriginal) => ({
  ...(await importOriginal<
    typeof import("@/pages/subscription-usage/subscription-usage.service")
  >()),
  subscriptionUsageService: {
    getPlans: h.getPlans,
    getPlanPreviews: h.getPlanPreviews,
    getProjectSubscription: h.getProjectSubscription,
    getProjectUsage: h.getProjectUsage,
    getProjectInvoices: h.getProjectInvoices,
    changePlan: h.changePlan,
  },
}));
vi.mock("@/hooks/use-toast", () => ({ showSuccessToast: h.showSuccessToast }));
vi.mock("@/pages/billing-checkout/checkout-key", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/pages/billing-checkout/checkout-key")>()),
  navigateTo: h.navigateTo,
}));
vi.mock("@/hooks/use-project-access", () => ({
  useProjectPermissions: () => ({ isOwner: h.isOwner }),
}));
vi.mock("@/components/ui-kits/dropdown-menu/dropdown-menu", () => {
  const Passthrough = ({ children }: { children?: React.ReactNode }) => <>{children}</>;
  return {
    DropdownMenu: Passthrough,
    DropdownMenuTrigger: Passthrough,
    DropdownMenuContent: ({ children }: { children?: React.ReactNode }) => (
      <div role="menu">{children}</div>
    ),
    DropdownMenuItem: ({
      children,
      onClick,
    }: {
      children?: React.ReactNode;
      onClick?: () => void;
    }) => (
      <button role="menuitem" type="button" onClick={onClick}>
        {children}
      </button>
    ),
  };
});

import { SubscriptionUsagePage } from "./subscription-usage-page";
import { contactSalesHref } from "./subscription-usage.utils";

const ok = <T,>(data: T) => ({ isSuccess: true, data });

const plans = ok({
  items: [
    {
      plan: {
        code: "pro",
        name: "Pro",
        ladderRank: 2,
        pricingPage: { tagline: "For growing teams", highlights: ["10 environments"] },
      },
      isDefault: false,
    },
    {
      plan: { code: "starter", name: "Starter", ladderRank: 1, description: "To get going" },
      isDefault: true,
    },
  ],
  next: null,
});

const liveSubscription = {
  id: "sub_1",
  plan: "starter",
  option: "monthly",
  currency: "USD",
  status: "Active",
  startAt: "2026-11-01T00:00:00Z",
  scheduledEvents: [],
};

const subscription = ok({
  subject: { id: "sbj_1", name: "Proj" },
  subscriptions: [liveSubscription],
});

const usage = ok({
  from: "2026-12-01",
  to: "2026-12-11",
  meters: [
    {
      meter: "api_calls",
      total: 1250,
      unit: "calls",
      groups: [
        { scope: "env-dev", label: "dev", quantity: 250 },
        { scope: "env-prod", label: "prod", quantity: 1000 },
      ],
    },
  ],
});

const invoices = ok({
  items: [
    {
      id: "inv_1",
      number: "INV-0001",
      status: "Finalized",
      paymentStatus: "Paid",
      currency: "USD",
      total: 4900,
      amountDue: 4900,
      amountRemaining: 0,
      issueDate: "2026-12-01",
      periodStart: "2026-11-01",
      periodEnd: "2026-12-01",
    },
  ],
  next: null,
});

const notConfigured = {
  status: 503,
  errors: { billing_not_configured: "Billing is not configured on this host." },
};

const renderPage = (state?: { startPlan: string }) =>
  render(
    <MemoryRouter initialEntries={[{ pathname: "/app/project/grp-1/subscription-usage", state }]}>
      <Routes>
        <Route
          path="/app/project/:tenantGroupId/subscription-usage"
          element={<SubscriptionUsagePage />}
        />
      </Routes>
    </MemoryRouter>,
    { wrapper: createWrapper() },
  );

describe("SubscriptionUsagePage", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.isOwner = true;
    h.getPlans.mockResolvedValue(plans);
    h.getPlanPreviews.mockResolvedValue(ok([]));
    h.getProjectSubscription.mockResolvedValue(subscription);
    h.getProjectUsage.mockResolvedValue(usage);
    h.getProjectInvoices.mockResolvedValue(invoices);
  });

  it("shows the current plan, usage per meter, invoices and the available plans", async () => {
    renderPage();

    expect((await screen.findAllByText("To get going")).length).toBe(2);
    expect(screen.getByText("Active")).toBeTruthy();
    expect(await screen.findByText("api_calls")).toBeTruthy();
    expect(screen.getByText("calls")).toBeTruthy();
    expect(await screen.findByText("INV-0001")).toBeTruthy();
    expect(screen.getByText("Paid")).toBeTruthy();
    expect(screen.getAllByText("$49.00").length).toBeGreaterThan(0);
    expect(screen.getByText("Current plan")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Switch to Pro" })).toBeTruthy();

    expect(h.getProjectSubscription).toHaveBeenCalledWith("grp-1");
    expect(h.getProjectUsage).toHaveBeenCalledWith(
      expect.objectContaining({ tenantGroupId: "grp-1", byScope: true }),
    );
    expect(h.getProjectInvoices).toHaveBeenCalledWith(
      expect.objectContaining({ tenantGroupId: "grp-1", after: null }),
    );
  });

  it("shows the newest invoice as the latest, though billing lists oldest first", async () => {
    const older = invoices.data.items[0];
    h.getProjectInvoices.mockResolvedValue(
      ok({
        items: [
          older,
          { ...older, id: "inv_2", number: "INV-0002", total: 28935, issueDate: "2026-12-14" },
          { ...older, id: "inv_3", number: "INV-0003", total: 2806, issueDate: "2026-12-10" },
        ],
        next: null,
      }),
    );
    renderPage();

    const tile = (await screen.findByText("Latest invoice")).parentElement!.parentElement!;
    await waitFor(() => expect(within(tile).getByText("$289.35")).toBeTruthy());
  });

  it("expands a meter into its per-environment breakdown", async () => {
    const user = userEvent.setup();
    renderPage();

    await user.click(await screen.findByLabelText("Expand breakdown"));
    expect(screen.getByText("Environment Breakdown")).toBeTruthy();
    expect(screen.getByText("prod")).toBeTruthy();
    expect(screen.getByText("1,000")).toBeTruthy();
  });

  it("asks for another usage range from the dropdown", async () => {
    const user = userEvent.setup();
    renderPage();
    await screen.findByText("api_calls");

    await user.click(screen.getByRole("menuitem", { name: "Last 7 days" }));

    await waitFor(() => expect(h.getProjectUsage).toHaveBeenCalledTimes(2));
    const { from, to } = h.getProjectUsage.mock.calls[1][0];
    expect((Date.parse(to) - Date.parse(from)) / 86_400_000).toBe(7);
  });

  it("says billing is not configured when the API answers 503 billing_not_configured", async () => {
    h.getPlans.mockRejectedValue(notConfigured);
    h.getProjectSubscription.mockRejectedValue(notConfigured);
    h.getProjectUsage.mockRejectedValue(notConfigured);
    h.getProjectInvoices.mockRejectedValue(notConfigured);

    renderPage();

    expect(await screen.findByText("Billing is not configured")).toBeTruthy();
    expect(screen.queryByText("Usage by meter")).toBeNull();
  });

  it("says the project has no billing account when its subject is not found", async () => {
    h.getProjectSubscription.mockRejectedValue({ status: 404, errors: { not_found: "Not found" } });

    renderPage();

    expect(await screen.findByText("No billing account yet")).toBeTruthy();
  });

  it("shows the empty states", async () => {
    h.getProjectSubscription.mockResolvedValue(
      ok({ subject: { id: "sbj_1", name: "P" }, subscriptions: [] }),
    );
    h.getProjectUsage.mockResolvedValue(ok({ from: "2026-12-01", to: "2026-12-11", meters: [] }));
    h.getProjectInvoices.mockResolvedValue(ok({ items: [], next: null }));
    h.getPlans.mockResolvedValue(ok({ items: [], next: null }));

    renderPage();

    expect(await screen.findByText("No active subscription")).toBeTruthy();
    expect(await screen.findByText("No usage recorded in this period.")).toBeTruthy();
    expect(await screen.findByText("No invoices yet.")).toBeTruthy();
    expect(await screen.findByText("No plans are available.")).toBeTruthy();
  });

  it("shows a section's error and retries it", async () => {
    const user = userEvent.setup();
    h.getProjectInvoices.mockRejectedValueOnce({ status: 400, errors: { after: "Bad cursor" } });

    renderPage();

    expect(await screen.findByText("Bad cursor")).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Retry" }));
    expect(await screen.findByText("INV-0001")).toBeTruthy();
  });

  it("previews a plan change, then makes it on confirm", async () => {
    const user = userEvent.setup();
    h.changePlan.mockImplementation(({ preview }: { preview: boolean }) =>
      Promise.resolve(
        ok({
          subscription: liveSubscription,
          classification: "Upgrade",
          scheduledEvent: null,
          intents: preview
            ? [
                {
                  kind: 4, // a credit note, as the number the API writes
                  currency: "USD",
                  periodStart: "2026-12-10",
                  periodEnd: "2027-01-01",
                  lines: [{ charge: "base", start: "2026-12-10", end: "2027-01-01", amount: -500 }],
                },
                {
                  kind: 3,
                  currency: "USD",
                  periodStart: "2026-12-10",
                  periodEnd: "2027-01-01",
                  lines: [{ charge: "base", start: "2026-12-10", end: "2027-01-01", amount: 2000 }],
                },
              ]
            : [],
        }),
      ),
    );

    renderPage();
    await user.click(await screen.findByRole("button", { name: "Switch to Pro" }));

    const dialog = await screen.findByRole("dialog");
    // The checkout charges the new plan in full; the credit is given apart.
    expect(await within(dialog).findByText("Due now: $20.00")).toBeTruthy();
    expect(within(dialog).getByText("Credit for unused time: $5.00")).toBeTruthy();
    expect(within(dialog).getByText("Upgrade")).toBeTruthy();
    expect(within(dialog).getByText("Takes effect immediately")).toBeTruthy();
    expect(h.changePlan).toHaveBeenCalledTimes(1);
    expect(h.changePlan).toHaveBeenCalledWith({
      tenantGroupId: "grp-1",
      plan: "pro",
      subscriptionId: "sub_1",
      preview: true,
    });

    await user.click(within(dialog).getByRole("button", { name: "Confirm change" }));

    await waitFor(() =>
      expect(h.changePlan).toHaveBeenLastCalledWith({
        tenantGroupId: "grp-1",
        plan: "pro",
        subscriptionId: "sub_1",
        preview: false,
      }),
    );
    await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalled());
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(h.navigateTo).not.toHaveBeenCalled();
  });

  it("takes a new project to the checkout of its paid plan once billing is set up", async () => {
    const checkoutUrl = "https://os.example.test/billing/checkout/chk_2#k=secret";
    h.getProjectSubscription
      .mockRejectedValueOnce({ status: 404, errors: {} })
      .mockResolvedValue(subscription);
    h.changePlan.mockResolvedValue(
      ok({ checkoutUrl, sessionId: "chk_2", amountDueNow: 2900, currency: "USD", expiresAt: "" }),
    );
    renderPage({ startPlan: "pro" });

    expect(await screen.findByText("Preparing the payment…")).toBeTruthy();
    expect(h.changePlan).not.toHaveBeenCalled();

    await waitFor(() => expect(h.navigateTo).toHaveBeenCalledWith(checkoutUrl), { timeout: 4000 });
    expect(h.changePlan).toHaveBeenCalledTimes(1);
    expect(h.changePlan).toHaveBeenCalledWith({
      tenantGroupId: "grp-1",
      plan: "pro",
      subscriptionId: "sub_1",
      preview: false,
    });
  });

  it("does not change the plan when the new project is on it already", async () => {
    renderPage({ startPlan: "starter" });

    expect(await screen.findByRole("button", { name: "Upgrade plan" })).toBeTruthy();
    await waitFor(() => expect(screen.queryByText("Preparing the payment…")).toBeNull());
    expect(h.changePlan).not.toHaveBeenCalled();
  });

  it("says why when the checkout of a new project cannot be opened", async () => {
    const user = userEvent.setup();
    h.changePlan.mockRejectedValue({ status: 503, errors: { checkout: "No checkout here" } });
    renderPage({ startPlan: "pro" });

    expect(await screen.findByText("No checkout here")).toBeTruthy();
    await user.click(screen.getAllByRole("button", { name: "Close" })[0]);

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(h.changePlan).toHaveBeenCalledTimes(1);
  });

  it("Upgrade plan opens the plan screen, then the priced change of the chosen plan", async () => {
    const user = userEvent.setup();
    h.changePlan.mockResolvedValue(ok({ subscription: liveSubscription, intents: [] }));
    renderPage();
    await screen.findByRole("button", { name: "Switch to Pro" });

    await user.click(screen.getByRole("button", { name: "Upgrade plan" }));

    // The next plan up is selected, priced in the subscription's currency; nothing is changed yet.
    expect(screen.getByTestId("plan-option-pro").getAttribute("aria-checked")).toBe("true");
    expect(within(screen.getByTestId("plan-option-starter")).getByText("Current plan")).toBeTruthy();
    expect(h.getPlanPreviews).toHaveBeenCalledWith("USD");
    expect(h.changePlan).not.toHaveBeenCalled();

    await user.click(screen.getByRole("button", { name: "Continue" }));

    expect(await screen.findByRole("heading", { name: "Switch to Pro" })).toBeTruthy();
    expect(screen.queryByTestId("plan-option-pro")).toBeNull();
    expect(h.changePlan).toHaveBeenCalledTimes(1);
    expect(h.changePlan).toHaveBeenCalledWith(expect.objectContaining({ plan: "pro", preview: true }));
  });

  it("sends the customer to billing's checkout when the change must be paid first", async () => {
    const user = userEvent.setup();
    const checkoutUrl = "https://os.example.test/billing/checkout/chk_1#k=secret";
    h.changePlan.mockImplementation(({ preview }: { preview: boolean }) =>
      Promise.resolve(
        preview
          ? ok({
              subscription: liveSubscription,
              classification: "Upgrade",
              scheduledEvent: null,
              intents: [
                {
                  kind: "Adjustment",
                  currency: "USD",
                  periodStart: "2026-12-10",
                  periodEnd: "2027-01-01",
                  lines: [{ charge: "base", start: "2026-12-10", end: "2027-01-01", amount: 2900 }],
                },
              ],
            })
          : ok({
              checkoutUrl,
              sessionId: "chk_1",
              amountDueNow: 2900,
              currency: "USD",
              expiresAt: "2026-12-14T10:00:00Z",
            }),
      ),
    );

    renderPage();
    await user.click(await screen.findByRole("button", { name: "Switch to Pro" }));
    const dialog = await screen.findByRole("dialog");
    expect(await within(dialog).findByText("Due now: $29.00")).toBeTruthy();

    await user.click(within(dialog).getByRole("button", { name: "Confirm change" }));

    await waitFor(() => expect(h.navigateTo).toHaveBeenCalledWith(checkoutUrl));
    expect(await within(dialog).findByText(/must be paid first/)).toBeTruthy();
    expect(h.showSuccessToast).not.toHaveBeenCalled();
    expect(screen.getByRole("dialog")).toBeTruthy();
  });

  it("keeps the dialog open with the reason when the change is refused", async () => {
    const user = userEvent.setup();
    h.changePlan.mockImplementation(({ preview }: { preview: boolean }) =>
      preview
        ? Promise.resolve(
            ok({
              subscription: liveSubscription,
              classification: "Downgrade",
              scheduledEvent: { id: "", effectiveAt: "2027-01-01T00:00:00Z" },
              intents: [],
            }),
          )
        : Promise.reject({ status: 409, errors: { subscription_invalid: "Not now" } }),
    );

    renderPage();
    await user.click(await screen.findByRole("button", { name: "Switch to Pro" }));
    const dialog = await screen.findByRole("dialog");
    expect(await within(dialog).findByText("No charge for this change")).toBeTruthy();
    expect(within(dialog).getByText(/Takes effect on/)).toBeTruthy();

    await user.click(within(dialog).getByRole("button", { name: "Confirm change" }));

    expect(await within(dialog).findByText("Not now")).toBeTruthy();
    expect(h.showSuccessToast).not.toHaveBeenCalled();
  });

  it("offers contact sales, not a switch, for a custom plan", async () => {
    h.getPlans.mockResolvedValue(
      ok({
        items: [
          ...plans.data.items,
          {
            plan: { code: "enterprise", name: "Enterprise", type: "CUSTOM", pricingPage: { contactSalesUrl: "mailto:sales@example.test" } },
            isDefault: false,
          },
          { plan: { code: "bespoke", name: "Bespoke", type: 3 }, isDefault: false },
        ],
        next: null,
      }),
    );
    renderPage();

    expect(await screen.findByRole("button", { name: "Switch to Pro" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Switch to Enterprise" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Switch to Bespoke" })).toBeNull();
    expect(screen.getByRole("link", { name: "Contact sales" }).getAttribute("href")).toBe("mailto:sales@example.test");
    expect(screen.getByText("Contact sales to move to this plan.")).toBeTruthy();
  });

  it("offers no plan change to an offline (invoiced) project, even to its owner", async () => {
    h.getProjectSubscription.mockResolvedValue({ ...subscription, data: { ...subscription.data, offline: true } });
    renderPage();

    expect(
      await screen.findByText("This project pays by invoice, so its plan is changed by our team. Contact us to change it."),
    ).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Switch to Pro" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Upgrade plan" })).toBeNull();
    expect(screen.queryByText("Only the project owner can change the plan.")).toBeNull();
  });

  it("does not offer a plan change to a non-owner", async () => {
    h.isOwner = false;
    renderPage();

    expect(await screen.findByText("Only the project owner can change the plan.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Switch to Pro" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Upgrade plan" })).toBeNull();
  });
});

describe("contactSalesHref", () => {
  it("keeps http(s) and mailto links and drops the rest", () => {
    expect(contactSalesHref("https://example.test/sales")).toBe("https://example.test/sales");
    expect(contactSalesHref(" mailto:sales@example.test ")).toBe("mailto:sales@example.test");
    expect(contactSalesHref("javascript:alert(1)")).toBeUndefined();
    expect(contactSalesHref("/relative")).toBeUndefined();
    expect(contactSalesHref(null)).toBeUndefined();
  });
});
