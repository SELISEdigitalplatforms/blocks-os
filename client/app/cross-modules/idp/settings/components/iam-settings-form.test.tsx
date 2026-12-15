import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { ISettingsAuthConfig } from "@blocks-idp/settings/models/settings.model";

const h = vi.hoisted(() => ({
  mutateAsync: vi.fn(),
  isPending: false,
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
  languages: [] as { languageCode: string; languageName: string }[],
}));

vi.mock("@blocks-localization/hooks/use-language-manager", () => ({
  useGetLanguages: () => ({ data: h.languages, isLoading: false }),
}));

vi.mock("@blocks-idp/settings/hooks/use-settings-config", () => ({
  useSaveSettingsAuthConfig: () => ({ mutateAsync: h.mutateAsync, isPending: h.isPending }),
}));

vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));

const { IamSettingsForm } = await import("@blocks-idp/settings/components/iam-settings-form");
const { SettingsTabActionsProvider, SettingsTabActionsSlot } =
  await import("@blocks-idp/settings/components/settings-tab-actions");

const baseConfig: ISettingsAuthConfig = {
  itemId: "cfg-1",
  accessTokenValidForNumberMinutes: 5,
  refreshTokenValidForNumberMinutes: 60,
  absoluteRefreshTokenValidForNumberMinutes: 120,
  rememberMeRefreshTokenValidForNumberMinutes: 240,
  getNumberOfWrongAttemptsToLockTheAccount: 3,
  accountLockDurationInMinutes: 15,
  publicCertificatePath: "/certs/pub.pem",
  accountActivationPath: "/auth/activate-account",
  accountVerificationPath: "/auth/verify-identity",
  recoverAccountPath: "/auth/recovery",
  accountActionBaseUrl: "https://app.example.com",
  useAccountActionBaseUrlAsDefault: false,
  activationUrlLifetimeInMinutes: 30,
  recoverAccountUrlLifetimeInMinutes: 45,
  logoutOnPasswordChange: false,
  isOidcEnabled: false,
  passwordStrengthCheckerRegex: "",
  collectPasswordOnActivation: true,
  allowedGrantTypes: ["authorization_code"],
} as unknown as ISettingsAuthConfig;

const renderForm = (config: ISettingsAuthConfig = baseConfig) =>
  render(
    <SettingsTabActionsProvider>
      <SettingsTabActionsSlot activeTab="iam-config" />
      <IamSettingsForm config={config} />
    </SettingsTabActionsProvider>,
  );

const saveButton = () => screen.getByRole("button", { name: "Save" }) as HTMLButtonElement;
const resetButton = () => screen.getByRole("button", { name: "Reset" }) as HTMLButtonElement;

describe("IamSettingsForm", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.isPending = false;
    h.mutateAsync.mockResolvedValue({ isSuccess: true });
    h.languages = [
      { languageCode: "en-US", languageName: "English" },
      { languageCode: "de-CH", languageName: "German (Switzerland)" },
      { languageCode: "de-CH", languageName: "German (Switzerland) duplicate" },
    ];
  });

  it("shows the not-set placeholder when no default language is stored", () => {
    renderForm();
    expect(screen.getByText("Not set (en-US is used)")).toBeTruthy();
  });

  it("shows the stored default language, even when it is no longer a project language", () => {
    renderForm({ ...baseConfig, defaultLanguage: "fr-CH" });
    expect(screen.getByRole("combobox", { name: "Default Language" }).textContent).toContain(
      "fr-CH",
    );
  });

  it("saves the chosen default language", async () => {
    const user = userEvent.setup();
    renderForm();

    await user.click(screen.getByRole("combobox", { name: "Default Language" }));
    const options = screen.getAllByRole("option");
    expect(options.map((o) => o.textContent)).toEqual(["English", "German (Switzerland)"]);
    await user.click(screen.getByRole("option", { name: "German (Switzerland)" }));

    expect(saveButton().disabled).toBe(false);
    await user.click(saveButton());

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    expect(h.mutateAsync.mock.calls[0][0].defaultLanguage).toBe("de-CH");
  });

  it("shows the activation and recovery path fields while OIDC is off", () => {
    renderForm();
    expect(screen.getByDisplayValue("/auth/activate-account")).toBeTruthy();
    expect(screen.getByDisplayValue("/auth/verify-identity")).toBeTruthy();
    expect(screen.getByDisplayValue("/auth/recovery")).toBeTruthy();
    expect(saveButton().disabled).toBe(true);
  });

  it("saves the edited configuration and reports success", async () => {
    const user = userEvent.setup();
    renderForm();

    const activation = screen.getByPlaceholderText("/auth/activate-account");
    await user.clear(activation);
    await user.type(activation, "/auth/start");

    expect(saveButton().disabled).toBe(false);
    await user.click(saveButton());

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    const payload = h.mutateAsync.mock.calls[0][0];
    expect(payload.accountActivationPath).toBe("/auth/start");
    expect(payload.itemId).toBe("cfg-1");
    expect(payload.allowedGrantTypes).toEqual(["authorization_code"]);
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "IAM configuration updated successfully",
    });
  });

  it("shows a mapped backend error when the save is rejected", async () => {
    const user = userEvent.setup();
    h.mutateAsync.mockResolvedValue({ isSuccess: false, errors: { general: "bad" } });
    renderForm();

    await user.type(screen.getByPlaceholderText("/auth/activate-account"), "x");
    await user.click(saveButton());

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { general: "bad" } }),
    );
    expect(h.showSuccessToast).not.toHaveBeenCalled();
  });

  it("shows a generic error when the save throws without structured errors", async () => {
    const user = userEvent.setup();
    h.mutateAsync.mockRejectedValue(new Error("boom"));
    renderForm();

    await user.type(screen.getByPlaceholderText("/auth/activate-account"), "x");
    await user.click(saveButton());

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "Something went wrong" }),
    );
  });

  it("restores the saved values on Reset", async () => {
    const user = userEvent.setup();
    renderForm();

    const activation = screen.getByPlaceholderText("/auth/activate-account");
    await user.clear(activation);
    await user.type(activation, "/changed");
    expect((activation as HTMLInputElement).value).toBe("/changed");

    await user.click(resetButton());

    expect((screen.getByPlaceholderText("/auth/activate-account") as HTMLInputElement).value).toBe(
      "/auth/activate-account",
    );
    expect(saveButton().disabled).toBe(true);
  });

  it("hides the path fields and makes the base URL read-only once OIDC is enabled", async () => {
    const user = userEvent.setup();
    renderForm();

    expect(screen.queryByPlaceholderText("/auth/verify-identity")).toBeTruthy();

    await user.click(screen.getByRole("switch", { name: "OpenID Connect (OIDC)" }));

    await waitFor(() => expect(screen.queryByPlaceholderText("/auth/verify-identity")).toBeNull());
    const baseUrlInput = screen.getByPlaceholderText("console.enterprise.cloud");
    expect(baseUrlInput.hasAttribute("readonly")).toBe(true);
  });

  it("persists the OIDC override values in the save payload", async () => {
    const user = userEvent.setup();
    renderForm();

    await user.click(screen.getByRole("switch", { name: "OpenID Connect (OIDC)" }));
    await waitFor(() => expect(saveButton().disabled).toBe(false));
    await user.click(saveButton());

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    const payload = h.mutateAsync.mock.calls[0][0];
    expect(payload.isOidcEnabled).toBe(true);
    expect(payload.useAccountActionBaseUrlAsDefault).toBe(false);
  });

  it("edits the minutes and security fields", async () => {
    const user = userEvent.setup();
    renderForm();

    const security = screen.getByText("Security").closest("div");
    expect(security).toBeTruthy();
    await user.click(screen.getByRole("switch", { name: "Logout on Password Change" }));

    const regex = screen.getByPlaceholderText(/\^\(\?=/);
    await user.type(regex, "^.+$");
    expect((regex as HTMLInputElement).value).toBe("^.+$");

    await user.click(saveButton());
    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    const payload = h.mutateAsync.mock.calls[0][0];
    expect(payload.logoutOnPasswordChange).toBe(true);
    expect(payload.passwordStrengthCheckerRegex).toBe("^.+$");
  });

  it("applies a visually generated password policy regex without locking the raw editor", async () => {
    const user = userEvent.setup();
    renderForm();

    const header = screen.getByTestId("password-strength-regex-header");
    expect(header.className).toContain("justify-between");
    await user.click(screen.getByRole("button", { name: "Build password policy" }));
    await user.click(screen.getByRole("button", { name: "Use recommended policy" }));

    const regex = screen.getByLabelText("Password Strength Regex") as HTMLTextAreaElement;
    expect(regex.value).toBe("^(?=.*[a-z])(?=.*[A-Z])(?=.*\\d)(?=.*[\\W_])[A-Za-z\\d\\W_]{8,30}$");

    await user.clear(regex);
    await user.type(regex, "^custom.+$");
    expect(regex.value).toBe("^custom.+$");
  });

  it("offers the activation password toggle only while OIDC is on", async () => {
    const user = userEvent.setup();
    renderForm();

    expect(screen.queryByRole("switch", { name: "Set Password During Activation" })).toBeNull();

    await user.click(screen.getByRole("switch", { name: "OpenID Connect (OIDC)" }));

    await waitFor(() =>
      expect(screen.getByRole("switch", { name: "Set Password During Activation" })).toBeTruthy(),
    );
  });

  it("sends the activation password step turned off", async () => {
    const user = userEvent.setup();
    renderForm({ ...baseConfig, isOidcEnabled: true });

    const toggle = screen.getByRole("switch", { name: "Set Password During Activation" });
    expect(toggle.getAttribute("aria-checked")).toBe("true");

    await user.click(toggle);
    await waitFor(() => expect(saveButton().disabled).toBe(false));
    await user.click(saveButton());

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    expect(h.mutateAsync.mock.calls[0][0].collectPasswordOnActivation).toBe(false);
  });

  it("asks first when the project never chose, and explains where the choice applies", () => {
    renderForm();

    const askFirst = screen.getByRole("radio", { name: /Ask first/ });
    const automatic = screen.getByRole("radio", { name: /Create the account automatically/ });
    expect(askFirst.getAttribute("aria-checked")).toBe("true");
    expect(automatic.getAttribute("aria-checked")).toBe("false");
    expect(screen.getByText("SSO sign-in when no account exists")).toBeTruthy();
    expect(screen.getByText("Recommended")).toBeTruthy();
    expect(
      screen.getByText("Only applies while SSO sign-up is on (Signup Configuration tab)."),
    ).toBeTruthy();
    expect(
      screen.getByText("People who start from the Sign up page are never asked."),
    ).toBeTruthy();
    expect(
      screen.getByText(
        "Apps with their own login form keep creating accounts automatically for now.",
      ),
    ).toBeTruthy();
  });

  it("shows a stored 'create automatically' choice", () => {
    renderForm({ ...baseConfig, confirmSsoSignUp: false });

    expect(
      screen
        .getByRole("radio", { name: /Create the account automatically/ })
        .getAttribute("aria-checked"),
    ).toBe("true");
  });

  it("saves the chosen SSO sign-up behaviour", async () => {
    const user = userEvent.setup();
    renderForm({ ...baseConfig, confirmSsoSignUp: true });

    await user.click(screen.getByRole("radio", { name: /Create the account automatically/ }));
    await waitFor(() => expect(saveButton().disabled).toBe(false));
    await user.click(saveButton());

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    expect(h.mutateAsync.mock.calls[0][0].confirmSsoSignUp).toBe(false);
  });

  it("disables the action buttons while a save is pending", () => {
    h.isPending = true;
    renderForm();
    expect(saveButton().disabled).toBe(true);
    expect(resetButton().disabled).toBe(true);
  });

  // #414 §6.2 (story #409 rule 9): "Ask for the email first on the IAM login page".
  describe("email-domain SSO routing", () => {
    const LABEL = "Ask for the email first on the IAM login page";
    const emailFirstSwitch = () => screen.getByRole("switch", { name: LABEL });
    const oidcSwitch = () => screen.getByRole("switch", { name: "OpenID Connect (OIDC)" });

    it("H7: with OIDC on shows the section, its help text and the switch, off when never saved", () => {
      renderForm({ ...baseConfig, isOidcEnabled: true });
      expect(screen.getByText("Email-domain SSO routing")).toBeTruthy();
      expect(
        screen.getByText(
          "People enter their email first and go straight to the identity provider whose domains include it. Apps with their own login form are not affected.",
        ),
      ).toBeTruthy();
      expect(emailFirstSwitch().getAttribute("aria-checked")).toBe("false");
    });

    it("H7: sits after the SSO sign-in section and before Security", () => {
      renderForm({ ...baseConfig, isOidcEnabled: true });
      const sso = screen.getByText("SSO sign-in when no account exists");
      const section = screen.getByText("Email-domain SSO routing");
      const security = screen.getByText("Security");
      expect(sso.compareDocumentPosition(section) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
      expect(
        section.compareDocumentPosition(security) & Node.DOCUMENT_POSITION_FOLLOWING,
      ).toBeTruthy();
    });

    it("H7: shows a stored true", () => {
      renderForm({ ...baseConfig, isOidcEnabled: true, emailFirstSignIn: true });
      expect(emailFirstSwitch().getAttribute("aria-checked")).toBe("true");
    });

    it("H8: a change marks the tab dirty and Save posts the switch with the rest as before", async () => {
      const user = userEvent.setup();
      renderForm({ ...baseConfig, isOidcEnabled: true, emailFirstSignIn: false });
      expect(saveButton().disabled).toBe(true);
      await user.click(emailFirstSwitch());
      await waitFor(() => expect(saveButton().disabled).toBe(false));
      expect(resetButton().disabled).toBe(false);
      await user.click(saveButton());

      await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
      const payload = h.mutateAsync.mock.calls[0][0];
      expect(payload.emailFirstSignIn).toBe(true);
      expect(payload.isOidcEnabled).toBe(true);
      expect(payload.confirmSsoSignUp).toBe(true);
      expect(payload.collectPasswordOnActivation).toBe(true);
    });

    it("H8: Reset puts back the loaded value", async () => {
      const user = userEvent.setup();
      renderForm({ ...baseConfig, isOidcEnabled: true, emailFirstSignIn: true });
      await user.click(emailFirstSwitch());
      await waitFor(() => expect(emailFirstSwitch().getAttribute("aria-checked")).toBe("false"));
      await user.click(resetButton());
      await waitFor(() => expect(emailFirstSwitch().getAttribute("aria-checked")).toBe("true"));
      expect(saveButton().disabled).toBe(true);
    });

    it("keyboard: Space toggles the switch", async () => {
      const user = userEvent.setup();
      renderForm({ ...baseConfig, isOidcEnabled: true });
      emailFirstSwitch().focus();
      await user.keyboard(" ");
      await waitFor(() => expect(emailFirstSwitch().getAttribute("aria-checked")).toBe("true"));
    });

    it("C9: with OIDC off the section is not rendered and a save sends the stored true", async () => {
      const user = userEvent.setup();
      renderForm({ ...baseConfig, isOidcEnabled: false, emailFirstSignIn: true });
      expect(screen.queryByText("Email-domain SSO routing")).toBeNull();
      expect(screen.queryByRole("switch", { name: LABEL })).toBeNull();

      await user.click(screen.getByRole("switch", { name: "Logout on Password Change" }));
      await user.click(saveButton());
      await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
      expect(h.mutateAsync.mock.calls[0][0].emailFirstSignIn).toBe(true);
      expect(h.mutateAsync.mock.calls[0][0].isOidcEnabled).toBe(false);
    });

    it("C9 / Ex 6: switch on, then OIDC off: the save sends the loaded false", async () => {
      const user = userEvent.setup();
      renderForm({ ...baseConfig, isOidcEnabled: true, emailFirstSignIn: false });
      await user.click(emailFirstSwitch());
      await waitFor(() => expect(emailFirstSwitch().getAttribute("aria-checked")).toBe("true"));
      await user.click(oidcSwitch());
      await waitFor(() => expect(screen.queryByText("Email-domain SSO routing")).toBeNull());
      await user.type(screen.getByPlaceholderText("console.enterprise.cloud"), "x");
      await waitFor(() => expect(saveButton().disabled).toBe(false));
      await user.click(saveButton());

      await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
      const payload = h.mutateAsync.mock.calls[0][0];
      expect(payload.isOidcEnabled).toBe(false);
      expect(payload.emailFirstSignIn).toBe(false);
    });

    it("C10: a config without the field shows the switch off and sends false", async () => {
      const user = userEvent.setup();
      renderForm({ ...baseConfig, isOidcEnabled: true });
      await user.click(screen.getByRole("switch", { name: "Logout on Password Change" }));
      await user.click(saveButton());
      await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
      expect(h.mutateAsync.mock.calls[0][0].emailFirstSignIn).toBe(false);
    });
  });
});
