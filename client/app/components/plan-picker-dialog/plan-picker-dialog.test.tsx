import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { IBillingPlanEntry } from "@/pages/subscription-usage/subscription-usage.service";
import { planPreviewsByCode } from "@/pages/subscription-usage/subscription-usage.utils";

const h = vi.hoisted(() => ({
  previews: {} as { data?: unknown; isLoading?: boolean; isError?: boolean },
  usePlanPreviews: vi.fn(),
}));
vi.mock("@/pages/subscription-usage/use-subscription-usage", () => ({
  usePlanPreviews: h.usePlanPreviews,
}));

import { PlanPickerDialog, defaultPlanCode, upgradePlanCode } from "./plan-picker-dialog";

const entry = (code: string, type: string | number, isDefault = false): IBillingPlanEntry => ({
  isDefault,
  plan: { code, name: code.charAt(0).toUpperCase() + code.slice(1), type },
});

const PLANS = [
  entry("free", "Free", true),
  entry("starter", "Standard"),
  entry("growth", 1),
  entry("enterprise", 3),
];

/** Billing's pricing page, with its enums as the numbers the API writes (an annual cadence is 12). */
const PREVIEWS = planPreviewsByCode([
  {
    productLine: "platform",
    currency: "CHF",
    plans: [
      { code: "free", options: [{ alias: "monthly", name: "Monthly", price: null }], features: [] },
      {
        code: "growth",
        description: "For growing teams",
        options: [
          {
            alias: "monthly",
            name: "Monthly",
            price: { amount: 9900, cadence: 1 },
            unitPrices: [{ name: "Extra members", unitPrice: 12, unit: "member" }],
            usagePrices: [
              {
                meter: "api-calls",
                name: "API call",
                tiers: [
                  { upTo: 1000000, unitPrice: 0 },
                  { upTo: null, unitPrice: "0.00002" },
                ],
              },
              { meter: "storage", name: "GB", unitPrice: 0.5, unitSize: 10 },
              { meter: "ai-credits", name: "credit", unitPrice: null, tiers: [] },
            ],
          },
          { alias: "annual", name: "Annual", price: { amount: 99000, cadence: 12 } },
        ],
        features: [
          { code: "workflows", name: "Workflows", value: "true" },
          { code: "deployments", name: "Deployments", value: "1000" },
          { code: "environments", name: "Environments", value: "unlimited" },
        ],
      },
    ],
  },
]);

beforeEach(() => {
  h.previews = { data: PREVIEWS };
  h.usePlanPreviews.mockReset().mockImplementation(() => h.previews);
});

describe("upgradePlanCode", () => {
  const ladder = PLANS.map((e, ladderRank) => ({ ...e, plan: { ...e.plan, ladderRank } }));

  it("is the next plan up that can be picked, else the current one", () => {
    expect(upgradePlanCode(ladder, "free")).toBe("starter");
    expect(upgradePlanCode(ladder, "starter")).toBe("growth");
    expect(upgradePlanCode(ladder, "growth")).toBe("growth");
  });
});

describe("defaultPlanCode", () => {
  it("is the product line's default plan", () => {
    expect(defaultPlanCode(PLANS)).toBe("free");
  });

  it("falls back to free, then the first plan that can be picked, never a custom one", () => {
    expect(defaultPlanCode([entry("starter", "Standard"), entry("free", "Free")])).toBe("free");
    expect(
      defaultPlanCode([entry("enterprise", "CUSTOM", true), entry("growth", "Standard")]),
    ).toBe("growth");
    expect(defaultPlanCode([entry("enterprise", "Custom")])).toBeNull();
    expect(defaultPlanCode([])).toBeNull();
  });
});

describe("PlanPickerDialog", () => {
  it("preselects Free and confirms the picked plan", async () => {
    const onConfirm = vi.fn();
    const user = userEvent.setup();
    render(<PlanPickerDialog open plans={PLANS} onConfirm={onConfirm} onCancel={vi.fn()} />);

    expect(screen.getByTestId("plan-option-free").getAttribute("aria-checked")).toBe("true");
    // A custom plan (number 3 or "Custom") can be looked at, but not chosen.
    await user.click(screen.getByTestId("plan-option-enterprise"));
    expect(screen.getAllByText("Custom pricing").length).toBe(2);
    expect(
      (screen.getByRole("button", { name: "Create project" }) as HTMLButtonElement).disabled,
    ).toBe(true);

    await user.click(screen.getByTestId("plan-option-growth"));
    await user.click(screen.getByRole("button", { name: "Create and pay" }));

    expect(onConfirm).toHaveBeenCalledWith("growth", true);
  });

  it("shows everything the selected plan costs and includes", async () => {
    const user = userEvent.setup();
    render(<PlanPickerDialog open plans={PLANS} onConfirm={vi.fn()} onCancel={vi.fn()} />);

    await user.click(screen.getByTestId("plan-option-growth"));

    const preview = within(screen.getByTestId("plan-preview"));
    const text = screen.getByTestId("plan-preview").textContent?.replace(/\u00a0/g, " ") ?? "";
    expect(preview.getByRole("heading", { name: "Growth" })).toBeTruthy();
    expect(preview.getByText("For growing teams")).toBeTruthy();
    expect(text).toContain("CHF 99.00 per month");
    expect(text).toContain("CHF 990.00 per year");
    expect(text).toContain("CHF 12.00 per member");
    expect(text).toContain("First 1,000,000 included");
    expect(text).toContain("Above that: CHF 0.00002 each");
    expect(text).toContain("CHF 0.50 per 10 × GB");
    expect(preview.getByText("Billed by use, rate varies")).toBeTruthy();
    expect(preview.getByLabelText("Included")).toBeTruthy();
    expect(preview.getByText("1,000")).toBeTruthy();
    expect(preview.getByText("Unlimited")).toBeTruthy();
    expect(screen.getByText(/starts on monthly billing/)).toBeTruthy();
    expect(
      screen.getByText(/created on Free and moves to Growth as soon as you have paid/),
    ).toBeTruthy();
  });

  it("says our team starts a paid plan, without a checkout, when projects pay by invoice", async () => {
    const onConfirm = vi.fn();
    const user = userEvent.setup();
    render(
      <PlanPickerDialog open payByInvoice plans={PLANS} onConfirm={onConfirm} onCancel={vi.fn()} />,
    );
    expect(screen.queryByText(/paid by invoice/)).toBeNull();
    expect(screen.getByText(/To change the plan later, contact us/)).toBeTruthy();

    await user.click(screen.getByTestId("plan-option-growth"));

    expect(
      screen.getByText(/Your project starts on Free. Contact us to move it to Growth/),
    ).toBeTruthy();
    expect(screen.queryByText(/To change the plan later/)).toBeNull();
    await user.click(screen.getByRole("button", { name: "Create project" }));
    expect(onConfirm).toHaveBeenCalledWith("growth", false);
  });

  it("still lets a plan be chosen when the previews could not be loaded", async () => {
    h.previews = { isError: true };
    const onConfirm = vi.fn();
    const user = userEvent.setup();
    render(<PlanPickerDialog open plans={PLANS} onConfirm={onConfirm} onCancel={vi.fn()} />);

    await user.click(screen.getByTestId("plan-option-growth"));
    expect(screen.getByText(/could not be loaded/)).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Create and pay" }));

    expect(onConfirm).toHaveBeenCalledWith("growth", true);
  });

  it("in upgrade mode prices in the project's currency and period, and refuses the current plan", async () => {
    const onConfirm = vi.fn();
    const user = userEvent.setup();
    render(
      <PlanPickerDialog
        open
        mode="upgrade"
        plans={PLANS}
        currency="CHF"
        currentPlan="free"
        currentOption="annual"
        onConfirm={onConfirm}
        onCancel={vi.fn()}
      />,
    );
    expect(h.usePlanPreviews).toHaveBeenCalledWith("CHF", true);
    const next = () => screen.getByRole("button", { name: "Continue" }) as HTMLButtonElement;

    await user.click(screen.getByTestId("plan-option-free"));
    expect(next().disabled).toBe(true);
    expect(screen.getByText("This is the project's current plan.")).toBeTruthy();

    await user.click(screen.getByTestId("plan-option-growth"));
    expect(screen.getByTestId("plan-option-growth").textContent?.replace(/\u00a0/g, " ")).toContain(
      "CHF 990.00 per year",
    );
    await user.click(next());
    expect(onConfirm).toHaveBeenCalledWith("growth", false);
  });

  it("when the plans could not be loaded, says so and creates on the default plan", async () => {
    const onConfirm = vi.fn();
    const user = userEvent.setup();
    render(
      <PlanPickerDialog open plans={[]} isUnavailable onConfirm={onConfirm} onCancel={vi.fn()} />,
    );

    expect(screen.getByRole("status").textContent).toContain("Plans could not be loaded");
    expect(screen.queryByRole("radiogroup")).toBeNull();
    await user.click(screen.getByRole("button", { name: "Create project" }));

    expect(onConfirm).toHaveBeenCalledWith(null, false);
  });

  it("waits for the plans while they load", () => {
    render(<PlanPickerDialog open plans={[]} isLoading onConfirm={vi.fn()} onCancel={vi.fn()} />);

    expect(screen.getByTestId("plan-picker-loading")).toBeTruthy();
    expect(
      (screen.getByRole("button", { name: "Create project" }) as HTMLButtonElement).disabled,
    ).toBe(true);
  });

  it("Back closes it without creating", async () => {
    const onConfirm = vi.fn();
    const onCancel = vi.fn();
    const user = userEvent.setup();
    render(<PlanPickerDialog open plans={PLANS} onConfirm={onConfirm} onCancel={onCancel} />);

    await user.click(screen.getByRole("button", { name: "Back" }));

    expect(onCancel).toHaveBeenCalled();
    expect(onConfirm).not.toHaveBeenCalled();
  });
});
