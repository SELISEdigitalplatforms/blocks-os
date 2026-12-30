import type { ComponentType } from "react";
import { render, screen, within } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import type { IOidcUiTemplate } from "@blocks-idp/authentication/models/auth.oidc.model";
import { OidcAccountSelectorPreview } from "./oidc-account-selector-preview";
import { OidcActivationPreview } from "./oidc-activation-preview";
import { OidcEmailFirstPreview } from "./oidc-email-first-preview";
import { OidcForgotPasswordPreview } from "./oidc-forgot-password-preview";
import { OidcMfaPreview } from "./oidc-mfa-preview";
import type { OidcPagePreviewProps } from "./oidc-preview-shared";
import { OidcResetPasswordPreview } from "./oidc-reset-password-preview";
import { OidcSignupPreview } from "./oidc-signup-preview";
import { DEFAULT_OIDC_UI_TEMPLATE } from "./oidc-template-defaults";

const cases: Array<{
  label: string;
  Component: ComponentType<OidcPagePreviewProps>;
  copy: () => string[];
  update: (template: IOidcUiTemplate) => void;
}> = [
  {
    label: "Signup",
    Component: OidcSignupPreview,
    copy: () => {
      const page = DEFAULT_OIDC_UI_TEMPLATE.pages.signup;
      return [
        page.heading,
        page.firstNameLabel,
        page.lastNameLabel,
        page.emailLabel,
        page.organizationNameLabel,
        page.termsPrefix,
        page.termsLinkText,
        page.termsConjunction,
        page.privacyLinkText,
        page.submitButton,
        page.ssoSeparatorText,
        page.loginPrompt,
        page.loginLink,
        page.successTitle,
        page.successSubtitle,
        page.emailSentTitle,
        page.emailSentSubtitle,
      ];
    },
    update: (template) => {
      template.pages.signup.heading = "Join Acme";
    },
  },
  {
    label: "Forgot Password",
    Component: OidcForgotPasswordPreview,
    copy: () => {
      const page = DEFAULT_OIDC_UI_TEMPLATE.pages.forgotPassword;
      return [
        page.heading,
        page.introText,
        page.emailLabel,
        page.submitButton,
        page.backToLoginButton,
        page.successTitle,
        page.successSubtitle,
      ];
    },
    update: (template) => {
      template.pages.forgotPassword.heading = "Recover Acme access";
    },
  },
  {
    label: "Reset Password",
    Component: OidcResetPasswordPreview,
    copy: () => {
      const page = DEFAULT_OIDC_UI_TEMPLATE.pages.resetPassword;
      return [
        page.heading,
        page.passwordLabel,
        page.confirmPasswordLabel,
        page.logoutFromDevicesLabel,
        page.submitButton,
        page.backToLoginButton,
        page.missingCodeMessage,
        page.requestNewLinkButton,
        page.successTitle,
        page.successSubtitle,
      ];
    },
    update: (template) => {
      template.pages.resetPassword.heading = "Choose an Acme password";
    },
  },
  {
    label: "Activation",
    Component: OidcActivationPreview,
    copy: () => {
      const page = DEFAULT_OIDC_UI_TEMPLATE.pages.activation;
      return [
        page.heading,
        page.firstNameLabel,
        page.lastNameLabel,
        page.passwordLabel,
        page.confirmPasswordLabel,
        page.submitButton,
        page.successTitle,
        page.successSubtitle,
      ];
    },
    update: (template) => {
      template.pages.activation.heading = "Activate Acme";
    },
  },
  {
    label: "MFA",
    Component: OidcMfaPreview,
    copy: () => Object.values(DEFAULT_OIDC_UI_TEMPLATE.pages.mfa).filter(Boolean) as string[],
    update: (template) => {
      template.pages.mfa.submitButton = "Confirm Acme code";
    },
  },
  {
    label: "Account Selector",
    Component: OidcAccountSelectorPreview,
    copy: () =>
      Object.values(DEFAULT_OIDC_UI_TEMPLATE.pages.accountSelector).filter(Boolean) as string[],
    update: (template) => {
      template.pages.accountSelector.heading = "Choose an Acme account";
    },
  },
  {
    // #414 H12: the email step's four states; "{provider}" shows as the first sample entry.
    label: "Email first",
    Component: OidcEmailFirstPreview,
    copy: () => {
      const page = DEFAULT_OIDC_UI_TEMPLATE.pages.emailFirst;
      return [
        page.heading,
        page.emailLabel,
        page.continueButton,
        page.providerChoiceHeading,
        "Taking you to Contoso\u2026",
        page.signInAnotherWayLink,
        page.useDifferentEmailLink,
        page.noMatchMessage,
      ];
    },
    update: (template) => {
      template.pages.emailFirst.heading = "Sign in to Acme";
    },
  },
];

const props = (mode: "light" | "dark"): OidcPagePreviewProps => ({
  template: structuredClone(DEFAULT_OIDC_UI_TEMPLATE),
  palette: DEFAULT_OIDC_UI_TEMPLATE.theme[mode],
  resolvedTheme: mode,
  previewMode: mode,
  onPreviewModeChange: vi.fn(),
  showAuto: true,
});

describe("Activation preview password step", () => {
  const activationProps = () => props("light");

  it("shows the password fields when the tenant collects a password", () => {
    render(<OidcActivationPreview {...activationProps()} collectPasswordOnActivation />);
    const previewText = screen.getByLabelText("Activation page preview").textContent;
    expect(previewText).toContain(DEFAULT_OIDC_UI_TEMPLATE.pages.activation.passwordLabel);
    expect(previewText).toContain(DEFAULT_OIDC_UI_TEMPLATE.pages.activation.confirmPasswordLabel);
  });

  it("drops the password fields when the tenant turns that step off", () => {
    render(<OidcActivationPreview {...activationProps()} collectPasswordOnActivation={false} />);
    const previewText = screen.getByLabelText("Activation page preview").textContent;
    expect(screen.getByText("First Name")).toBeTruthy();
    expect(previewText).not.toContain(DEFAULT_OIDC_UI_TEMPLATE.pages.activation.passwordLabel);
    expect(previewText).not.toContain(
      DEFAULT_OIDC_UI_TEMPLATE.pages.activation.confirmPasswordLabel,
    );
  });
});

describe.each(cases)("$label preview", ({ label, Component, copy, update }) => {
  it("renders its default copy and shared footer", () => {
    render(<Component {...props("light")} />);
    const previewText = screen.getByLabelText(`${label} page preview`).textContent;
    for (const value of copy()) expect(previewText).toContain(value);
    expect(screen.getByText(/SELISE Digital Platforms/)).toBeTruthy();
    if (label === "Activation") expect(screen.getByText("First Name")).toBeTruthy();
  });

  it("reflects in-progress copy updates", () => {
    const initial = props("light");
    const { rerender } = render(<Component {...initial} />);
    const updated = structuredClone(initial.template);
    update(updated);
    rerender(<Component {...initial} template={updated} />);
    expect(screen.getByText(/Acme/)).toBeTruthy();
  });

  it.each(["light", "dark"] as const)("maps every required %s color", (mode) => {
    const input = props(mode);
    render(<Component {...input} />);
    const root = screen.getByLabelText(`${label} page preview`);
    const expected = {
      "--bg": input.palette.background,
      "--surface": input.palette.surface,
      "--accent": input.palette.primary,
      "--accent2": input.palette.secondary,
      "--fg": input.palette.text,
      "--muted": input.palette.mutedText,
      "--success": input.palette.success,
      "--danger": input.palette.danger,
      "--border": input.palette.border,
      "--border-strong": input.palette.borderStrong,
      "--accent-soft": input.palette.accentSoft,
    };
    for (const [property, value] of Object.entries(expected)) {
      expect(root.style.getPropertyValue(property)).toBe(value);
    }
  });
});

describe("help line", () => {
  const withConfirmation = ["Signup", "Forgot Password", "Reset Password", "Activation"];

  it.each(cases)(
    "$label preview shows it only if the page has a confirmation",
    ({ label, Component }) => {
      const input = props("light");
      input.template.pages.shared.helpPrompt = "Stuck?";
      input.template.pages.shared.supportLinkText = "Ask our team";
      render(<Component {...input} />);
      const expected = withConfirmation.includes(label) ? 1 : 0;
      expect(screen.queryAllByText("Stuck?")).toHaveLength(expected);
      expect(screen.queryAllByText("Ask our team")).toHaveLength(expected);
    },
  );
});

describe("optional page preview copy", () => {
  it("places signup consent immediately above Create Account", () => {
    render(<OidcSignupPreview {...props("light")} />);
    const createAccount = screen.getByRole("button", { name: "Create Account" });

    expect(createAccount.previousElementSibling?.textContent).toContain("I agree to the");
  });

  it("places logout-from-devices immediately above Set Password", () => {
    render(<OidcResetPasswordPreview {...props("light")} />);
    const setPassword = screen.getByRole("button", { name: "Set Password" });

    expect(setPassword.previousElementSibling?.textContent).toContain("Logout from all devices");
  });

  it("omits a cleared MFA resend action", () => {
    const input = props("light");
    input.template.pages.mfa.resendButton = null;
    render(<OidcMfaPreview {...input} />);
    expect(screen.queryByText("Resend Code")).toBeNull();
  });

  it("omits a cleared account-selector subheading", () => {
    const input = props("light");
    input.template.pages.accountSelector.subheading = null;
    render(<OidcAccountSelectorPreview {...input} />);
    expect(screen.queryByText("Select Account")).toBeNull();
  });
});

// #414 §4.3, H12, C13: the Email first preview's four captioned blocks.
describe("Email first preview (#414)", () => {
  const renderEmailFirst = (edit?: (template: OidcPagePreviewProps["template"]) => void) => {
    const input = props("light");
    edit?.(input.template);
    return render(<OidcEmailFirstPreview {...input} />);
  };

  it("H12: shows the four captioned blocks in order", () => {
    renderEmailFirst();
    const blocks = screen.getAllByRole("region").map((block) => block.getAttribute("aria-label"));
    expect(blocks).toEqual([
      "Email step",
      "Several matches",
      "One match",
      "No match, password off",
    ]);
  });

  it("H12: the email step has the email field, the continue button and the Login page's sign-up prompt", () => {
    renderEmailFirst();
    const step = screen.getByRole("region", { name: "Email step" });
    expect(within(step).getByText("Sign in")).toBeTruthy();
    expect(within(step).getByText("Email")).toBeTruthy();
    expect(within(step).getByRole("button", { name: "Continue" })).toBeTruthy();
    expect(step.textContent).toContain(DEFAULT_OIDC_UI_TEMPLATE.pages.login.signupPrompt);
    expect(step.textContent).toContain(DEFAULT_OIDC_UI_TEMPLATE.pages.login.signupLink);
  });

  it("H12: several matches lists Contoso and Fabrikam with decorative Microsoft icons", () => {
    renderEmailFirst();
    const step = screen.getByRole("region", { name: "Several matches" });
    expect(within(step).getByText("Contoso")).toBeTruthy();
    expect(within(step).getByText("Fabrikam")).toBeTruthy();
    const icons = step.querySelectorAll("img");
    expect(icons).toHaveLength(2);
    for (const icon of icons) {
      expect(icon.getAttribute("alt")).toBe("");
      expect(icon.getAttribute("aria-hidden")).toBe("true");
    }
    expect(step.textContent).toContain("Sign in another way·Use a different email");
  });

  it("Ex 8: replaces every {provider} with the sample entry", () => {
    renderEmailFirst((template) => {
      template.pages.emailFirst.redirectingMessage = "Off to {provider} ({provider})";
    });
    expect(
      within(screen.getByRole("region", { name: "One match" })).getByText(
        "Off to Contoso (Contoso)",
      ),
    ).toBeTruthy();
  });

  it("C13: shows markup-like texts as plain text", () => {
    const { container } = renderEmailFirst((template) => {
      template.pages.emailFirst.heading = "<b>Hi</b>";
      template.pages.emailFirst.noMatchMessage = "<script>alert(1)</script>";
      template.pages.emailFirst.redirectingMessage = "<i>{provider}</i>";
    });
    expect(screen.getByText("<b>Hi</b>")).toBeTruthy();
    expect(screen.getByText("<script>alert(1)</script>")).toBeTruthy();
    expect(screen.getByText("<i>Contoso</i>")).toBeTruthy();
    expect(container.querySelector("b, i, script")).toBeNull();
  });

  it("H12: renders in dark mode with the dark palette", () => {
    render(<OidcEmailFirstPreview {...props("dark")} />);
    expect(screen.getByLabelText("Email first page preview").getAttribute("data-theme")).toBe(
      "dark",
    );
  });
});
