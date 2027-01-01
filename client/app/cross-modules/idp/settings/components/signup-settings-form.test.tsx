import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
vi.mock(
  "@blocks-idp/iam/hooks/use-grant-scope",
  () => import("@/test-utils/__mocks__/grant-scope.mock"),
);
import type { ISettingsSignupConfig } from "@blocks-idp/settings/models/settings.model";

// blocks-kit's theme store reads matchMedia at import time, which jsdom does not provide.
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

const mutateAsync = vi.fn();

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
}));

vi.mock("@blocks-idp/settings/hooks/use-settings-config", () => ({
  useSaveSettingsSignUpSetting: () => ({ mutateAsync, isPending: false }),
}));

vi.mock("@blocks-idp/settings/hooks/use-settings-tenant-id", () => ({
  useSettingsTenantId: () => "tenant-1",
}));

const rolesResult = () => ({
  data: {
    data: [
      { itemId: "1", name: "Cloud Admin", slug: "cloudadmin" },
      { itemId: "2", name: "Test Deploy", slug: "test_deploy" },
    ],
    totalCount: 2,
  },
});
const permissionsResult = () => ({ data: { data: [], totalCount: 0 } });

vi.mock("@blocks-idp/iam/hooks/use-roles", () => ({
  useGetRoles: () => rolesResult(),
  useGetAssignableRoles: () => rolesResult(),
}));

vi.mock("@blocks-idp/iam/hooks/use-permission", () => ({
  useGetPermissions: () => permissionsResult(),
  useGetGrantablePermissions: () => permissionsResult(),
}));

vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

const toast = await import("@/hooks/use-toast");
const { SignupSettingsForm } = await import("@blocks-idp/settings/components/signup-settings-form");
const { SettingsTabActionsProvider, SettingsTabActionsSlot } =
  await import("@blocks-idp/settings/components/settings-tab-actions");

const config: ISettingsSignupConfig = {
  isSignUpEnable: true,
  isEmailPasswordSignUpEnabled: true,
  isSSoSignUpEnabled: true,
  isEmailOtpSignUpEnabled: false,
  defaultRolesForNewUser: ["cloudadmin"],
  defaultPermissionsForNewUser: [],
};

const SIGN_UP = "Sign Up Enabled";
const EMAIL_CODE_SIGN_UP = "Email code sign-up";
const EMAIL_CODE_NOTE =
  "To let these users sign in again with a code, also turn on Email code under Sign-in methods.";

const tree = (cfg: ISettingsSignupConfig) => (
  <SettingsTabActionsProvider>
    <SettingsTabActionsSlot activeTab="signup-settings" />
    <SignupSettingsForm config={cfg} />
  </SettingsTabActionsProvider>
);

const renderForm = (overrides: Partial<ISettingsSignupConfig> = {}) =>
  render(tree({ ...config, ...overrides }));

const saveButton = () => screen.getByRole("button", { name: "Save" }) as HTMLButtonElement;
const toggle = (name: string) => screen.getByRole("switch", { name });
const isOn = (name: string) => toggle(name).getAttribute("aria-checked") === "true";
const rolesHeading = () => screen.queryByText("Roles");

const addTestDeployRole = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(screen.getByRole("button", { name: /Manage Roles/ }));
  await screen.findByRole("dialog");
  await user.click(screen.getByRole("checkbox", { name: "Assign role Test Deploy" }));
  await user.click(screen.getByRole("button", { name: "Set" }));
};
const testDeployChip = () => screen.queryByRole("listitem", { name: /Test Deploy/ });

describe("SignupSettingsForm", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mutateAsync.mockResolvedValue({ isSuccess: true });
  });

  it("enables Save once the form is edited", async () => {
    const user = userEvent.setup();
    renderForm();

    expect(saveButton().disabled).toBe(true);

    await user.click(toggle(SIGN_UP));

    expect(saveButton().disabled).toBe(false);
  });

  // resetOptions.keepDirtyValues is merged into explicit reset() calls by react-hook-form, which
  // silently made Reset a no-op on values while still clearing isDirty.
  it("restores the saved config values on Reset", async () => {
    const user = userEvent.setup();
    renderForm();

    const signUp = toggle(SIGN_UP);
    await user.click(signUp);
    expect(signUp.getAttribute("aria-checked")).toBe("false");

    await user.click(screen.getByRole("button", { name: "Reset" }));

    expect(signUp.getAttribute("aria-checked")).toBe("true");
    expect(saveButton().disabled).toBe(true);
  });

  // H1, C1 (via the form values): directly below "Sign Up Enabled", off, and the form not dirty.
  it("shows Email code sign-up directly below Sign Up Enabled, off and not dirty", () => {
    renderForm();
    const names = screen.getAllByRole("switch").map((node) => node.getAttribute("aria-label"));
    expect(names.slice(0, 2)).toEqual([SIGN_UP, EMAIL_CODE_SIGN_UP]);
    expect(isOn(EMAIL_CODE_SIGN_UP)).toBe(false);
    expect(
      screen.getByText(
        "Let new users of your app sign up with a code sent to their email. The account is created only after the code is confirmed.",
      ),
    ).toBeTruthy();
    expect(screen.queryByText(EMAIL_CODE_NOTE)).toBeNull();
    expect(saveButton().disabled).toBe(true);
  });

  // H3: the saved state shows, with its note (H8).
  it("shows the saved Email code sign-up state and its note", () => {
    renderForm({ isEmailOtpSignUpEnabled: true });
    expect(isOn(EMAIL_CODE_SIGN_UP)).toBe(true);
    expect(screen.getByText(EMAIL_CODE_NOTE)).toBeTruthy();
  });

  // H4, H7, H8, C2, C7: only email code on; roles shown; payload carries no sign-in field.
  it("saves email code sign-up alone with the other sign-up flags off", async () => {
    const user = userEvent.setup();
    renderForm({
      isSignUpEnable: false,
      isEmailPasswordSignUpEnabled: false,
      isSSoSignUpEnabled: false,
    });
    expect(rolesHeading()).toBeNull();

    await user.click(toggle(EMAIL_CODE_SIGN_UP));
    expect(screen.getByText(EMAIL_CODE_NOTE)).toBeTruthy();
    expect(rolesHeading()).toBeTruthy();
    expect(screen.getByRole("listitem", { name: /Cloud Admin/ })).toBeTruthy();

    await user.click(saveButton());
    await waitFor(() => expect(mutateAsync).toHaveBeenCalledTimes(1));
    expect(mutateAsync).toHaveBeenCalledWith({
      isSignUpEnable: false,
      isEmailPasswordSignUpEnabled: false,
      isSSoSignUpEnabled: false,
      isEmailOtpSignUpEnabled: true,
      defaultRolesForNewUserOnSignUp: ["cloudadmin"],
      defaultPermissionsForNewUserOnSignUp: [],
    });
    expect(toast.showSuccessToast).toHaveBeenCalledWith({
      description: "Signup settings updated successfully",
    });
    expect(saveButton().disabled).toBe(true);
  });

  // C11: untouched, a save sends the loaded email code value with the existing fields.
  it("sends the loaded email code value when only Sign Up Enabled changes", async () => {
    const user = userEvent.setup();
    renderForm({ isEmailOtpSignUpEnabled: true });
    await user.click(toggle(SIGN_UP));
    await user.click(saveButton());
    await waitFor(() => expect(mutateAsync).toHaveBeenCalledTimes(1));
    expect(mutateAsync).toHaveBeenCalledWith(
      expect.objectContaining({
        isSignUpEnable: false,
        isEmailPasswordSignUpEnabled: false,
        isSSoSignUpEnabled: false,
        isEmailOtpSignUpEnabled: true,
      }),
    );
  });

  // H9: Reset restores the saved state.
  it("restores the saved Email code sign-up state on Reset", async () => {
    const user = userEvent.setup();
    renderForm();
    await user.click(toggle(EMAIL_CODE_SIGN_UP));
    expect(isOn(EMAIL_CODE_SIGN_UP)).toBe(true);
    await user.click(screen.getByRole("button", { name: "Reset" }));
    expect(isOn(EMAIL_CODE_SIGN_UP)).toBe(false);
    expect(screen.queryByText(EMAIL_CODE_NOTE)).toBeNull();
    expect(saveButton().disabled).toBe(true);
  });

  // H11: Space on the focused switch toggles it.
  it("toggles Email code sign-up with the keyboard", async () => {
    const user = userEvent.setup();
    renderForm();
    toggle(EMAIL_CODE_SIGN_UP).focus();
    await user.keyboard(" ");
    expect(isOn(EMAIL_CODE_SIGN_UP)).toBe(true);
  });

  // C5: the existing error toast, and the unsaved choice stays.
  it("keeps the unsaved choice when the save is refused", async () => {
    const errors = { grant_not_allowed: "Not allowed." };
    mutateAsync.mockResolvedValue({ isSuccess: false, errors });
    const user = userEvent.setup();
    renderForm();
    await user.click(toggle(EMAIL_CODE_SIGN_UP));
    await user.click(saveButton());
    await waitFor(() => expect(toast.showErrorToast).toHaveBeenCalledWith({ errors }));
    expect(toast.showSuccessToast).not.toHaveBeenCalled();
    expect(isOn(EMAIL_CODE_SIGN_UP)).toBe(true);
    expect(saveButton().disabled).toBe(false);
  });

  it("keeps the unsaved choice when the save throws", async () => {
    mutateAsync.mockRejectedValue(new Error("network"));
    const user = userEvent.setup();
    renderForm();
    await user.click(toggle(EMAIL_CODE_SIGN_UP));
    await user.click(saveButton());
    await waitFor(() =>
      expect(toast.showErrorToast).toHaveBeenCalledWith({ errors: "Something went wrong" }),
    );
    expect(isOn(EMAIL_CODE_SIGN_UP)).toBe(true);
  });

  // C8: role edits survive while either switch is on, and are discarded once both are off.
  it("keeps role edits while email code sign-up is on and restores them once both are off", async () => {
    const user = userEvent.setup();
    renderForm({ isEmailOtpSignUpEnabled: true });
    await addTestDeployRole(user);
    expect(testDeployChip()).toBeTruthy();

    await user.click(toggle(SIGN_UP));
    expect(rolesHeading()).toBeTruthy();
    expect(testDeployChip()).toBeTruthy();

    await user.click(toggle(EMAIL_CODE_SIGN_UP));
    expect(rolesHeading()).toBeNull();

    await user.click(saveButton());
    await waitFor(() => expect(mutateAsync).toHaveBeenCalledTimes(1));
    expect(mutateAsync).toHaveBeenCalledWith(
      expect.objectContaining({
        isEmailPasswordSignUpEnabled: false,
        isEmailOtpSignUpEnabled: false,
        defaultRolesForNewUserOnSignUp: ["cloudadmin"],
      }),
    );
  });

  it("discards role edits when email code sign-up is turned off with Sign Up Enabled already off", async () => {
    const user = userEvent.setup();
    renderForm({ isEmailPasswordSignUpEnabled: false, isEmailOtpSignUpEnabled: true });
    await addTestDeployRole(user);
    expect(testDeployChip()).toBeTruthy();
    await user.click(toggle(EMAIL_CODE_SIGN_UP));
    await user.click(saveButton());
    await waitFor(() => expect(mutateAsync).toHaveBeenCalledTimes(1));
    expect(mutateAsync).toHaveBeenCalledWith(
      expect.objectContaining({
        isEmailOtpSignUpEnabled: false,
        defaultRolesForNewUserOnSignUp: ["cloudadmin"],
      }),
    );
  });

  // C9: a background refetch (a new config object) keeps the unsaved choice.
  it("keeps the unsaved Email code sign-up choice across a background refetch", async () => {
    const user = userEvent.setup();
    const { rerender } = renderForm();
    await user.click(toggle(EMAIL_CODE_SIGN_UP));
    rerender(tree({ ...config, defaultRolesForNewUser: [...config.defaultRolesForNewUser] }));
    expect(isOn(EMAIL_CODE_SIGN_UP)).toBe(true);
    expect(saveButton().disabled).toBe(false);
  });
});
