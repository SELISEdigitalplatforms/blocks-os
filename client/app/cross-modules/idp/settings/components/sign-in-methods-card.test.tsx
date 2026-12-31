import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  query: {} as Record<string, unknown>,
  save: vi.fn(),
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
  canManage: true,
}));

vi.mock("@blocks-idp/authentication/hooks/use-login-policy", () => ({
  useGetTenantLoginPolicy: () => h.query,
  useSaveTenantLoginPolicy: () => ({ mutateAsync: h.save, isPending: false }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));
vi.mock("@/lib/feature-access/feature-access-context", () => ({
  useCan: () => (feature: string, operation: string) =>
    h.canManage || !(feature === "iam-settings" && operation === "manage"),
}));

import { SignInMethodsCard } from "./sign-in-methods-card";

const EMBEDDED = "Embedded login";
const SERVER_ERRORS = { login_policy_locks_everyone: "Nobody could sign in." };
const LOCKED =
  "At least one place (Embedded or OIDC) and one method (Password or Social) must stay on.";
const EMAIL_CODE = "Email code";
const EMAIL_CODE_HINT = "A code sent to the user's email. Works only in your app's own login form.";
const NEEDS_EMBEDDED = "Email code works only while Embedded login is on.";

const loaded = (overrides: Record<string, boolean> = {}) => ({
  isPending: false,
  isError: false,
  data: {
    isSuccess: true,
    loginPolicy: {
      allowEmbedded: true,
      allowOidc: true,
      allowPassword: true,
      allowSocial: true,
      allowEmailOtp: false,
      ...overrides,
    },
  },
});

const toggle = (name: string) => screen.getByRole("switch", { name });
const isOn = (name: string) => toggle(name).getAttribute("aria-checked") === "true";
const saveButton = () => screen.getByRole("button", { name: "Save" }) as HTMLButtonElement;

describe("SignInMethodsCard", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.query = loaded();
    h.canManage = true;
    h.save.mockResolvedValue({ isSuccess: true });
  });

  it("loads the saved values into the switches", () => {
    h.query = loaded({ allowEmbedded: false, allowSocial: false });
    render(<SignInMethodsCard />);
    expect(isOn(EMBEDDED)).toBe(false);
    expect(isOn("OIDC login")).toBe(true);
    expect(isOn("Password")).toBe(true);
    expect(isOn("Social")).toBe(false);
    expect(screen.getByText("Choose how users of this project can sign in.")).toBeTruthy();
    expect(screen.queryByText(LOCKED)).toBeNull();
    expect(saveButton().disabled).toBe(false);
  });

  it("blocks Save and warns when no place is on", async () => {
    const user = userEvent.setup();
    render(<SignInMethodsCard />);
    await user.click(toggle(EMBEDDED));
    await user.click(toggle("OIDC login"));
    expect(screen.getByText(LOCKED)).toBeTruthy();
    expect(saveButton().disabled).toBe(true);
    await user.click(saveButton());
    expect(h.save).not.toHaveBeenCalled();
  });

  it("blocks Save and warns when no method is on, and frees it again", async () => {
    const user = userEvent.setup();
    render(<SignInMethodsCard />);
    await user.click(toggle("Password"));
    await user.click(toggle("Social"));
    expect(screen.getByText(LOCKED)).toBeTruthy();
    expect(saveButton().disabled).toBe(true);
    await user.click(toggle("Social"));
    expect(screen.queryByText(LOCKED)).toBeNull();
    expect(saveButton().disabled).toBe(false);
  });

  it("saves the four values, with email code sign-in left off, and shows a success toast", async () => {
    const user = userEvent.setup();
    render(<SignInMethodsCard />);
    await user.click(toggle(EMBEDDED));
    await user.click(toggle("Social"));
    await user.click(saveButton());
    await waitFor(() => expect(h.save).toHaveBeenCalledTimes(1));
    expect(h.save).toHaveBeenCalledWith({
      allowEmbedded: false,
      allowOidc: true,
      allowPassword: true,
      allowSocial: false,
      allowEmailOtp: false,
    });
    expect(h.showSuccessToast).toHaveBeenCalled();
  });

  // H2: the new row sits after Social, with its hint.
  it("shows Email code after Social, off by default", () => {
    render(<SignInMethodsCard />);
    const names = screen.getAllByRole("switch").map((node) => node.getAttribute("aria-label"));
    expect(names).toEqual([EMBEDDED, "OIDC login", "Password", "Social", EMAIL_CODE]);
    expect(isOn(EMAIL_CODE)).toBe(false);
    expect(screen.getByText(EMAIL_CODE_HINT)).toBeTruthy();
    expect(screen.queryByText(NEEDS_EMBEDDED)).toBeNull();
  });

  // H3: the saved state shows.
  it("shows Email code on when it is saved on", () => {
    h.query = loaded({ allowEmailOtp: true });
    render(<SignInMethodsCard />);
    expect(isOn(EMAIL_CODE)).toBe(true);
  });

  // H5, C11: turning it on sends allowEmailOtp true and keeps the four other values.
  it("sends allowEmailOtp true with the other values unchanged", async () => {
    h.query = loaded({ allowOidc: false });
    const user = userEvent.setup();
    render(<SignInMethodsCard />);
    await user.click(toggle(EMAIL_CODE));
    expect(isOn(EMAIL_CODE)).toBe(true);
    await user.click(saveButton());
    await waitFor(() => expect(h.save).toHaveBeenCalledTimes(1));
    expect(h.save).toHaveBeenCalledWith({
      allowEmbedded: true,
      allowOidc: false,
      allowPassword: true,
      allowSocial: true,
      allowEmailOtp: true,
    });
    expect(h.showSuccessToast).toHaveBeenCalled();
  });

  // H11: Space on the focused switch toggles it.
  it("toggles Email code with the keyboard", async () => {
    const user = userEvent.setup();
    render(<SignInMethodsCard />);
    toggle(EMAIL_CODE).focus();
    await user.keyboard(" ");
    expect(isOn(EMAIL_CODE)).toBe(true);
  });

  // C3: Email code does not count as a remaining method.
  it("keeps Save disabled and warns when Password and Social are off, even with Email code on", async () => {
    h.query = loaded({ allowEmailOtp: true });
    const user = userEvent.setup();
    render(<SignInMethodsCard />);
    await user.click(toggle("Password"));
    await user.click(toggle("Social"));
    expect(screen.getByText(LOCKED)).toBeTruthy();
    expect(saveButton().disabled).toBe(true);
  });

  // C4: a warning only; Save stays enabled.
  it("warns when Email code is on and Embedded login is off, and still saves", async () => {
    const user = userEvent.setup();
    render(<SignInMethodsCard />);
    await user.click(toggle(EMAIL_CODE));
    expect(screen.queryByText(NEEDS_EMBEDDED)).toBeNull();
    await user.click(toggle(EMBEDDED));
    const warning = screen.getByText(NEEDS_EMBEDDED);
    expect(warning.getAttribute("role")).toBe("alert");
    expect(screen.queryByText(LOCKED)).toBeNull();
    expect(saveButton().disabled).toBe(false);
    await user.click(saveButton());
    await waitFor(() => expect(h.save).toHaveBeenCalledTimes(1));
    expect(h.save).toHaveBeenCalledWith(
      expect.objectContaining({ allowEmbedded: false, allowEmailOtp: true }),
    );
  });

  // C5: the existing error toast, and the unsaved choice stays on screen.
  it("keeps the unsaved Email code choice when the save fails", async () => {
    const errors = { grant_not_allowed: "Not allowed." };
    h.save.mockResolvedValue({ isSuccess: false, errors });
    const user = userEvent.setup();
    render(<SignInMethodsCard />);
    await user.click(toggle(EMAIL_CODE));
    await user.click(saveButton());
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors }));
    expect(h.showSuccessToast).not.toHaveBeenCalled();
    expect(isOn(EMAIL_CODE)).toBe(true);
  });

  // C6: without iam-settings manage access there is no Save.
  it("shows no Save without iam-settings manage access", () => {
    h.canManage = false;
    render(<SignInMethodsCard />);
    expect(toggle(EMAIL_CODE)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Save" })).toBeNull();
  });

  it("shows the server errors when the save is refused", async () => {
    h.save.mockResolvedValue({
      isSuccess: false,
      errors: SERVER_ERRORS,
    });
    const user = userEvent.setup();
    render(<SignInMethodsCard />);
    await user.click(saveButton());
    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors: SERVER_ERRORS,
      }),
    );
    expect(h.showSuccessToast).not.toHaveBeenCalled();
  });

  it("shows the errors of a rejected request (HTTP 400)", async () => {
    h.save.mockRejectedValue({ errors: SERVER_ERRORS });
    const user = userEvent.setup();
    render(<SignInMethodsCard />);
    await user.click(saveButton());
    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors: SERVER_ERRORS,
      }),
    );
  });

  it("shows a load error and no switches when the policy cannot be read", () => {
    h.query = { isPending: false, isError: true, data: undefined };
    render(<SignInMethodsCard />);
    expect(screen.getByRole("alert")).toBeTruthy();
    expect(screen.queryByRole("switch")).toBeNull();
  });
});
