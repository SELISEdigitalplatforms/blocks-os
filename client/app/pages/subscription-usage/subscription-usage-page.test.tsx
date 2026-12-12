import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";

const h = vi.hoisted(() => ({
  getPlans: vi.fn(),
  getProjectSubscription: vi.fn(),
  getProjectUsage: vi.fn(),
  getProjectInvoices: vi.fn(),
  changePlan: vi.fn(),
  showSuccessToast: vi.fn(),
  isOwner: true,
}));

vi.mock("@/pages/subscription-usage/subscription-usage.service", async (importOriginal) => ({
  ...(await importOriginal<
    typeof import("@/pages/subscription-usage/subscription-usage.service")
  >()),
  subscriptionUsageService: {
    getPlans: h.getPlans,
    getProjectSubscription: h.getProjectSubscription,
    getProjectUsage: h.getProjectUsage,
    getProjectInvoices: h.getProjectInvoices,
    changePlan: h.changePlan,
  },
}));
vi.mock("@/hooks/use-toast", () => ({ showSuccessToast: h.showSuccessToast }));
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

const renderPage = () =>
  render(
    <MemoryRouter initialEntries={["/app/project/grp-1/subscription-usage"]}>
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
                  kind: "Adjustment",
                  currency: "USD",
                  periodStart: "2026-12-10",
                  periodEnd: "2027-01-01",
                  lines: [
                    { charge: "base", start: "2026-12-10", end: "2027-01-01", amount: 2000 },
                    { charge: "base", start: "2026-12-10", end: "2027-01-01", amount: -500 },
                  ],
                },
              ]
            : [],
        }),
      ),
    );

    renderPage();
    await user.click(await screen.findByRole("button", { name: "Switch to Pro" }));

    const dialog = await screen.findByRole("dialog");
    expect(await within(dialog).findByText("Charged now: $15.00")).toBeTruthy();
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

  it("does not offer a plan change to a non-owner", async () => {
    h.isOwner = false;
    renderPage();

    expect(await screen.findByText("Only the project owner can change the plan.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Switch to Pro" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Change plan" })).toBeNull();
  });
});
