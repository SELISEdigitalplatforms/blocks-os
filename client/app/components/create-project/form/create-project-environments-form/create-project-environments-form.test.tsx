import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

vi.stubGlobal("matchMedia", (query: string) => ({
  matches: false,
  media: query,
  onchange: null,
  addListener: vi.fn(),
  removeListener: vi.fn(),
  addEventListener: vi.fn(),
  removeEventListener: vi.fn(),
  dispatchEvent: vi.fn(),
}));

vi.stubGlobal(
  "ResizeObserver",
  class {
    observe() {}
    unobserve() {}
    disconnect() {}
  },
);

const h = vi.hoisted(() => ({
  saveProject: vi.fn(),
  plans: {
    data: undefined as unknown,
    isLoading: false,
    isError: true,
    isSuccess: false,
  },
}));

vi.mock("@/hooks/use-project", () => ({
  useProjectForm: () => ({ isPending: false, saveProject: h.saveProject }),
}));

vi.mock("@/pages/subscription-usage/use-subscription-usage", () => ({
  useBillingPlans: () => h.plans,
  usePlanPreviews: () => ({ data: {} }),
}));

const PLANS = [
  { isDefault: true, plan: { code: "free", name: "Free", type: "Free", ladderRank: 0 } },
  {
    isDefault: false,
    plan: {
      code: "starter",
      name: "Starter",
      type: "Standard",
      ladderRank: 1,
      pricingPage: { tagline: "For small teams", highlights: ["5 environments"] },
    },
  },
  {
    isDefault: false,
    plan: { code: "enterprise", name: "Enterprise", type: "Custom", ladderRank: 4 },
  },
];

const plansLoaded = () => {
  h.plans = { data: PLANS, isLoading: false, isError: false, isSuccess: true };
};

import { CreateProjectEnvironmentsForm } from "./create-project-environments-form";
import { useCreateProjectFormState } from "../../utils";

describe("CreateProjectEnvironmentsForm", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.saveProject.mockResolvedValue(undefined);
    // Billing not configured (503): no plan step.
    h.plans = { data: undefined, isLoading: false, isError: true, isSuccess: false };
    useCreateProjectFormState.getState().resetFormData();
  });

  it("renders the heading and the environment options with Submit disabled", () => {
    render(<CreateProjectEnvironmentsForm />);
    expect(screen.getByText("Select environments")).toBeTruthy();
    expect(screen.getByText("Development")).toBeTruthy();
    expect(screen.getByText("Production")).toBeTruthy();
    // 8 environment options -> 8 checkboxes
    expect(screen.getAllByRole("checkbox")).toHaveLength(8);
    expect((screen.getByRole("button", { name: "Submit" }) as HTMLButtonElement).disabled).toBe(
      true,
    );
  });

  it("enables Submit after selecting an environment and saves the project", async () => {
    const user = userEvent.setup();
    render(<CreateProjectEnvironmentsForm />);

    // First checkbox corresponds to the "Development" (dev) option.
    await user.click(screen.getAllByRole("checkbox")[0]);

    const submit = screen.getByRole("button", { name: "Submit" }) as HTMLButtonElement;
    expect(submit.disabled).toBe(false);

    await user.click(submit);
    expect(h.saveProject).toHaveBeenCalledTimes(1);
    expect(useCreateProjectFormState.getState().formData[2].environments).toEqual([
      { value: "dev" },
    ]);
  });

  it("without plans (billing not configured) creates the project on the default plan", async () => {
    const user = userEvent.setup();
    render(<CreateProjectEnvironmentsForm />);

    await user.click(screen.getAllByRole("checkbox")[0]);
    await user.click(screen.getByRole("button", { name: "Submit" }));

    expect(screen.queryByText("Choose a plan")).toBeNull();
    expect(h.saveProject).toHaveBeenCalledTimes(1);
    expect(h.saveProject).toHaveBeenCalledWith();
  });

  it("with plans opens the plan picker with Free preselected and lists the custom plan", async () => {
    plansLoaded();
    const user = userEvent.setup();
    render(<CreateProjectEnvironmentsForm />);

    await user.click(screen.getAllByRole("checkbox")[0]);
    await user.click(screen.getByRole("button", { name: "Submit" }));

    expect(await screen.findByText("Choose a plan")).toBeTruthy();
    expect(h.saveProject).not.toHaveBeenCalled();
    expect(screen.getByRole("radio", { name: /Free/ }).getAttribute("aria-checked")).toBe("true");
    expect(screen.getByRole("radio", { name: /Starter/ }).getAttribute("aria-checked")).toBe(
      "false",
    );

    await user.click(screen.getByRole("button", { name: "Create project" }));
    expect(h.saveProject).toHaveBeenCalledWith("free", false);
  });

  it("sends the plan the creator picks", async () => {
    plansLoaded();
    const user = userEvent.setup();
    render(<CreateProjectEnvironmentsForm />);

    await user.click(screen.getAllByRole("checkbox")[0]);
    await user.click(screen.getByRole("button", { name: "Submit" }));
    await user.click(await screen.findByRole("radio", { name: /Starter/ }));
    // A custom plan can be looked at, not chosen.
    await user.click(screen.getByRole("radio", { name: /Enterprise/ }));
    expect(
      (screen.getByRole("button", { name: "Create project" }) as HTMLButtonElement).disabled,
    ).toBe(true);
    await user.click(screen.getByRole("radio", { name: /Starter/ }));

    expect(screen.getByRole("radio", { name: /Starter/ }).getAttribute("aria-checked")).toBe(
      "true",
    );
    await user.click(screen.getByRole("button", { name: "Create project" }));
    expect(h.saveProject).toHaveBeenCalledTimes(1);
    expect(h.saveProject).toHaveBeenCalledWith("starter", false);
  });
});
