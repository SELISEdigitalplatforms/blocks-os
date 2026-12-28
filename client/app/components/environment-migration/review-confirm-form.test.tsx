import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  navigate: vi.fn(),
  selectedTenantGroup: "group-1" as string | undefined,
  initiate: vi.fn(),
  review: {
    data: undefined as unknown,
    isLoading: false,
    isError: false,
    refetch: vi.fn(),
  },
  reviewPayloads: [] as unknown[],
  verify: vi.fn(),
  isInitiating: false,
  isVerifying: false,
  remainingTime: 0,
  reset: vi.fn(),
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

vi.mock("react-router", () => ({ useNavigate: () => h.navigate }));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => {
  const Passthrough = ({ children }: { children?: React.ReactNode }) => <>{children}</>;
  return {
    ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
    useProjectStore: () => ({ selectedTenantGroup: h.selectedTenantGroup }),
    Tooltip: Passthrough,
    TooltipTrigger: Passthrough,
    TooltipContent: Passthrough,
    TooltipProvider: Passthrough,
  };
});
vi.mock("@seliseblocks/genesis-os/hooks", () => ({
  useCountDown: () => ({ remainingTime: h.remainingTime, reset: h.reset }),
}));
vi.mock("@/hooks/use-project", () => ({
  useReviewMigration: (payload: unknown) => {
    h.reviewPayloads.push(payload);
    return h.review;
  },
  useInitiateMigration: () => ({ mutateAsync: h.initiate, isPending: h.isInitiating }),
  useVerifyMigration: () => ({ mutateAsync: h.verify, isPending: h.isVerifying }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));

import { ReviewConfirmForm } from "./review-confirm-form";
import { useDataMigrationFormState } from "./migration-form-state";

const emptyGroups = () => useDataMigrationFormState.getState().formData[0].groups;

const seedSelection = () => {
  useDataMigrationFormState.getState().setFormData(0, {
    sourceEnvironment: "tenant-dev",
    sourceEnvironmentName: "Development",
    targetEnvironment: "tenant-prod",
    targetEnvironmentName: "Production",
    groups: emptyGroups().map((g) => {
      if (g.id === "secrets-configs") {
        return { ...g, areas: ["webhooks", "notification-config"], copySecrets: true };
      }
      if (g.id === "logic")
        return { ...g, areas: ["workflow"], updateExisting: true, copySecrets: true };
      return g;
    }),
  });
};

const reviewRows = [
  {
    area: "notification-config",
    new: 2,
    update: 1,
    unchanged: 3,
    blocked: 0,
    issues: [],
    reasonCode: null,
  },
  {
    area: "webhooks",
    new: 1,
    update: 0,
    unchanged: 0,
    blocked: 2,
    issues: [
      { name: "Orders hook", code: "SECRET_REQUIRED", values: null },
      { name: "Billing hook", code: "URL_INVALID", values: null },
    ],
    reasonCode: null,
  },
  {
    area: "workflow",
    new: 0,
    update: 0,
    unchanged: 0,
    blocked: 0,
    issues: [],
    reasonCode: "INTERNAL_ERROR",
  },
];

const confirmAndStart = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(screen.getByRole("checkbox", { name: /I have checked the review/ }));
  await user.click(screen.getByRole("button", { name: "Start migration" }));
};

describe("ReviewConfirmForm", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.selectedTenantGroup = "group-1";
    h.isInitiating = false;
    h.isVerifying = false;
    h.remainingTime = 0;
    h.review = { data: reviewRows, isLoading: false, isError: false, refetch: vi.fn() };
    h.reviewPayloads = [];
    useDataMigrationFormState.getState().resetFormData();
    seedSelection();
    h.initiate.mockResolvedValue({ isSuccess: true, verificationId: "verify-1" });
    h.verify.mockResolvedValue({ isSuccess: true, isValid: true });
  });

  it("renders the summary and a review row per chosen feature", () => {
    render(<ReviewConfirmForm />);
    expect(screen.getByText("Review & confirm")).toBeTruthy();
    expect(screen.getByText("Development")).toBeTruthy();
    expect(screen.getByText("Production")).toBeTruthy();
    for (const head of ["Feature", "New", "Update", "No change", "Can't move"]) {
      expect(screen.getByRole("columnheader", { name: head })).toBeTruthy();
    }
    const notification = screen.getByRole("row", { name: /Notification/ });
    expect(notification.textContent).toBe("Notification2130");
    // A feature that could not be reviewed shows its reason instead of counts.
    expect(screen.getByRole("row", { name: /Workflow/ }).textContent).toContain(
      "Something went wrong while the job ran. Try again.",
    );
  });

  it("reviews the selections in menu order with each group's switches", () => {
    render(<ReviewConfirmForm />);
    expect(h.reviewPayloads.at(-1)).toEqual({
      projectKey: "tenant-dev",
      targetedProjectKey: "tenant-prod",
      tenantGroupId: "group-1",
      areas: [
        { area: "notification-config", updateExisting: false, copySecrets: true },
        { area: "webhooks", updateExisting: false, copySecrets: true },
        // Logic has no Copy secrets switch, so it is never sent as true.
        { area: "workflow", updateExisting: true, copySecrets: false },
      ],
    });
  });

  it("opens the issue list of a row with items that can't move", async () => {
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    expect(screen.queryByText("Orders hook")).toBeNull();
    const toggle = screen.getByRole("button", {
      name: "Show the 2 items of Webhooks that can't move",
    });
    await user.click(toggle);
    expect(toggle.getAttribute("aria-expanded")).toBe("true");
    expect(screen.getByText("Orders hook")).toBeTruthy();
    expect(screen.getByText(/Needs a secret/)).toBeTruthy();
    expect(screen.getByText(/The webhook URL is not valid\./)).toBeTruthy();
    await user.click(toggle);
    expect(screen.queryByText("Orders hook")).toBeNull();
  });

  it("shows the loading state and keeps Start disabled while reviewing", async () => {
    h.review = { data: undefined, isLoading: true, isError: false, refetch: vi.fn() };
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    expect(screen.getByText("Reviewing…")).toBeTruthy();
    await user.click(screen.getByRole("checkbox", { name: /I have checked the review/ }));
    const start = screen.getByRole("button", { name: "Start migration" }) as HTMLButtonElement;
    expect(start.disabled).toBe(true);
  });

  it("offers a retry when the review fails", async () => {
    const refetch = vi.fn();
    h.review = { data: undefined, isLoading: false, isError: true, refetch };
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    expect(screen.getByText(/The review could not be loaded\./)).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Retry" }));
    expect(refetch).toHaveBeenCalled();
  });

  it("keeps Start disabled until the confirm box is ticked", async () => {
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    const start = screen.getByRole("button", { name: "Start migration" }) as HTMLButtonElement;
    expect(start.disabled).toBe(true);
    await user.click(screen.getByRole("checkbox", { name: /I have checked the review/ }));
    expect(start.disabled).toBe(false);
  });

  it("disables the start button and skips the review when nothing is selected", () => {
    useDataMigrationFormState.getState().resetFormData();
    render(<ReviewConfirmForm />);
    const start = screen.getByRole("button", { name: "Start migration" }) as HTMLButtonElement;
    expect(start.disabled).toBe(true);
    expect(h.reviewPayloads.at(-1)).toBeUndefined();
    expect(screen.queryByRole("columnheader", { name: "Feature" })).toBeNull();
  });

  it("initiates migration with the areas and opens the verification modal", async () => {
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    await confirmAndStart(user);

    await waitFor(() => expect(h.initiate).toHaveBeenCalledTimes(1));
    const payload = h.initiate.mock.calls[0][0];
    expect(payload).toEqual(h.reviewPayloads.at(-1));
    expect(payload.services).toBeUndefined();
    expect(await screen.findByText("Verify your migration")).toBeTruthy();
  });

  it("reports an error when initiating fails without a verification id", async () => {
    h.initiate.mockResolvedValue({ isSuccess: false });
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    await confirmAndStart(user);
    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors: { general: "Failed to initiate migration" },
      }),
    );
  });

  it("reports an error when initiating throws", async () => {
    h.initiate.mockRejectedValue(new Error("boom"));
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    await confirmAndStart(user);
    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors: { general: "An error occurred while initiating migration" },
      }),
    );
  });

  it("does not review or start without a selected tenant group", async () => {
    h.selectedTenantGroup = undefined;
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    await user.click(screen.getByRole("checkbox", { name: /I have checked the review/ }));
    const start = screen.getByRole("button", { name: "Start migration" }) as HTMLButtonElement;
    expect(start.disabled).toBe(true);
    expect(h.reviewPayloads.at(-1)).toBeUndefined();
    expect(h.initiate).not.toHaveBeenCalled();
  });

  it("verifies the code and navigates on success", async () => {
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    await confirmAndStart(user);
    await screen.findByText("Verify your migration");

    const otp = document.querySelector("input[data-input-otp]") as HTMLInputElement;
    await user.type(otp, "12345");
    await user.click(screen.getByRole("button", { name: "Verify & Begin" }));

    await waitFor(() =>
      expect(h.verify).toHaveBeenCalledWith({
        verificationId: "verify-1",
        verificationCode: "12345",
        // Scopes the second step to the same project as the first, so it is guarded by the
        // same grant rather than by the verification id alone.
        tenantGroupId: "group-1",
      }),
    );
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "Migration has been started, you will be notified once it's complete!",
    });
    expect(h.navigate).toHaveBeenCalledWith("/app/project/group-1/environments");
  });

  it("shows an error toast when the verification code is invalid", async () => {
    h.verify.mockResolvedValue({ isSuccess: true, isValid: false });
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    await confirmAndStart(user);
    await screen.findByText("Verify your migration");
    const otp = document.querySelector("input[data-input-otp]") as HTMLInputElement;
    await user.type(otp, "99999");
    await user.click(screen.getByRole("button", { name: "Verify & Begin" }));
    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors: { general: "Invalid verification code" },
      }),
    );
  });

  it("resends the verification code from the modal", async () => {
    const user = userEvent.setup();
    render(<ReviewConfirmForm />);
    await confirmAndStart(user);
    await screen.findByText("Verify your migration");

    h.initiate.mockClear();
    await user.click(screen.getByRole("button", { name: "Resend" }));
    await waitFor(() => expect(h.initiate).toHaveBeenCalledTimes(1));
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "Verification code sent successfully!",
    });
  });
});
