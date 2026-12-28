import type { IOidcUiTemplate } from "@blocks-idp/authentication/models/auth.oidc.model";

export const DEFAULT_OIDC_UI_TEMPLATE: IOidcUiTemplate = {
  branding: { logoUrlLight: null, logoUrlDark: null, brandName: "Blocks IAM" },
  theme: {
    light: {
      primary: "#0066b2",
      secondary: "#0084d4",
      background: "#f5f7fb",
      surface: "#ffffff",
      text: "#0c1024",
      mutedText: "#5b6378",
      success: "#16a34a",
      danger: "#dc2626",
      border: "#dde2ec",
      borderStrong: "rgba(0, 102, 178, 0.45)",
      accentSoft: "rgba(0, 102, 178, 0.08)",
      buttonText: "#ffffff",
    },
    dark: {
      primary: "#0066b2",
      secondary: "#00b2ff",
      background: "#050510",
      surface: "#0a0a1a",
      text: "#e8e8f0",
      mutedText: "#5e5e7a",
      success: "#17a34a",
      danger: "#f87171",
      border: "#16162a",
      borderStrong: "rgba(0, 102, 178, 0.35)",
      accentSoft: "rgba(0, 102, 178, 0.10)",
      buttonText: "#ffffff",
    },
  },
  pages: {
    login: {
      heading: "Sign in to continue to your application",
      emailLabel: "Work Email",
      passwordLabel: "Password",
      forgotPasswordLink: "Forgot?",
      submitButton: "Login",
      signupPrompt: "Not a member?",
      signupLink: "Create an account",
      ssoSeparatorText: "or",
      activationErrorTitle: "Account Not Verified",
      activationErrorMessage:
        "Your account needs to be activated. Check your email for the activation link.",
      activateAccountButton: "Activate Account",
      backToLoginButton: "Back to Login",
    },
    // Story #409 rule 12, byte for byte (the redirecting message ends in U+2026).
    emailFirst: {
      heading: "Sign in",
      emailLabel: "Email",
      continueButton: "Continue",
      providerChoiceHeading: "Choose how to sign in",
      redirectingMessage: "Taking you to {provider}…",
      signInAnotherWayLink: "Sign in another way",
      useDifferentEmailLink: "Use a different email",
      noMatchMessage: "We couldn't find a company sign-in for this email. Choose how to sign in.",
    },
    signup: {
      heading: "Create Your Blocks Account",
      firstNameLabel: "First Name",
      lastNameLabel: "Last Name",
      emailLabel: "Work Email",
      organizationNameLabel: "Organization Name",
      submitButton: "Create Account",
      creatingButton: "Creating Account...",
      termsPrefix: "I agree to the",
      termsLinkText: "Terms of Service",
      termsLinkUrl: "https://selisegroup.com/software-development-terms/",
      privacyLinkText: "Privacy Policy",
      privacyLinkUrl: "https://selisegroup.com/privacy-policy/",
      termsConjunction: "and the",
      loginPrompt: "Already a member?",
      loginLink: "Sign in",
      ssoSeparatorText: "or",
      successTitle: "Account Created",
      successSubtitle: "Check your inbox for the activation link...",
      emailSentTitle: "Email sent",
      emailSentSubtitle:
        "An email has been sent to {email}. Please follow the link in the email to continue your sign up.",
      resendPromptTitle: "Didn't receive the email?",
      resendPromptSubtitle: "Check your spam folder or resend the email.",
      resendButton: "Resend email",
      loginSentPrompt: "Already have an account?",
      loginSentLink: "Go to login",
    },
    forgotPassword: {
      heading: "Reset Password",
      introText: "Enter your email and we'll dispatch a recovery link.",
      emailLabel: "Email",
      submitButton: "Send Recovery Link",
      backToLoginButton: "Back to login",
      successTitle: "Email sent",
      successSubtitle:
        "A password reset email has been sent to {email}. Please follow the instructions in the email to reset your password.",
      resendPromptTitle: "Didn't receive the email?",
      resendPromptSubtitle: "Check your spam folder or resend the email.",
      resendButton: "Resend email",
      loginPrompt: "Remember your password?",
      loginLink: "Go to login",
    },
    resetPassword: {
      heading: "Set a new password",
      passwordLabel: "New Password",
      confirmPasswordLabel: "Confirm Password",
      logoutFromDevicesLabel: "Logout from all devices",
      submitButton: "Set Password",
      resettingButton: "Resetting...",
      missingCodeMessage: "The reset code is missing or invalid. Please request a new reset link.",
      requestNewLinkButton: "Request new reset link",
      backToLoginButton: "Back to login",
      successTitle: "Password Updated",
      successSubtitle: "Your password has been reset successfully.",
      readyTitle: "Ready to sign in?",
      readySubtitle: "Sign in with your new password.",
      loginButton: "Log in",
    },
    activation: {
      heading: "Activate Your Account",
      firstNameLabel: "First Name",
      lastNameLabel: "Last Name",
      passwordLabel: "Password",
      confirmPasswordLabel: "Confirm Password",
      submitButton: "Activate",
      activatingButton: "Activating...",
      successTitle: "Account Activated",
      successSubtitle: "Your account is ready to use.",
      invalidHeading: "Invalid Activation Link",
      invalidMessage:
        "The activation code is invalid. Please check the link or request a new activation email from your administrator.",
      expiredHeading: "Link Expired",
      expiredMessage:
        "This activation link has expired and can't be used anymore. Please request a new link to complete your account activation.",
      alreadyActiveHeading: "Already Activated",
      alreadyActiveMessage:
        "This account is already active, so there is nothing left to confirm. Sign in to continue -- use the forgot-password link if you have not set a password yet.",
      resendButton: "Resend activation link",
      resendSuccessMessage: "A new activation link has been sent to your email.",
      resendFailureMessage: "Failed to resend activation link. Please try again later.",
      autoConfirmCaptchaText: "Confirm you are not a robot to finish activating your account.",
      autoConfirmProgressText: "Confirming your activation link and setting up your account.",
      autoActivatingLabel: "Activating...",
      readyTitle: "Ready to sign in?",
      readyWithPasswordSubtitle: "Use your password to access your workspace.",
      readySubtitle: "Sign in to access your workspace.",
      loginButton: "Log in",
      backToLoginButton: "Back to login",
    },
    mfa: { heading: "Verify it's you", submitButton: "Verify", resendButton: "Resend Code" },
    accountSelector: {
      heading: "Blocks IAM",
      subheading: "Select Account",
      bodyText: "You have multiple accounts. Please select one to continue.",
    },
    shared: {
      footerText: "(c) {year} SELISE Digital Platforms. All rights reserved.",
      helpPrompt: "Need help?",
      supportLinkText: "Contact support",
      supportLinkUrl: null,
    },
  },
  layout: { showAnimationPanel: true },
};

/**
 * The optional page fields: the editor saves a cleared one as null, so a stored null
 * there is the admin's choice and survives a load. Mirrors the `optional` flags in
 * `getPageFields()`; a test keeps the two in step.
 */
export const NULLABLE_PAGE_FIELD_PATHS: ReadonlySet<string> = new Set([
  "pages.signup.termsLinkUrl",
  "pages.signup.privacyLinkUrl",
  "pages.mfa.resendButton",
  "pages.accountSelector.subheading",
]);

const isPlainObject = (value: unknown): value is Record<string, unknown> =>
  value !== null && typeof value === "object" && !Array.isArray(value);

/**
 * Fills the stored template's gaps from the defaults. A null is a gap as much as a
 * missing key: blocks-iam sends a field the stored template predates as null (it adds
 * required fields without rewriting saved templates), and its own login pages already
 * show the default for one. Leaving those nulls in place made every save - and every
 * per-page save, which sends the stored copy of the other pages - fail server-side.
 */
const mergeDefaults = (defaults: unknown, value: unknown, path: string): unknown => {
  if (value === undefined) return structuredClone(defaults);
  if (value === null) return NULLABLE_PAGE_FIELD_PATHS.has(path) ? null : structuredClone(defaults);
  if (isPlainObject(defaults) && isPlainObject(value)) {
    return Object.fromEntries(
      Object.entries(defaults).map(([key, defaultValue]) => [
        key,
        mergeDefaults(defaultValue, value[key], path ? `${path}.${key}` : key),
      ]),
    );
  }
  return value;
};

/**
 * `layout` is coerced on its own rather than through `mergeDefaults`: anything but a
 * literal `false` shows the animation panel, so a missing, `null`, or malformed value
 * can never hide it by accident.
 */
export const normalizeOidcUiTemplate = (
  template: Omit<IOidcUiTemplate, "layout"> & {
    layout?: { showAnimationPanel?: boolean | null } | null;
  },
): IOidcUiTemplate => ({
  ...(mergeDefaults(DEFAULT_OIDC_UI_TEMPLATE, template, "") as IOidcUiTemplate),
  layout: { showAnimationPanel: template.layout?.showAnimationPanel !== false },
});

/**
 * Resolves which logo to show for a given preview mode, mirroring blocks-iam's
 * server-side fallback exactly: a mode with no logo of its own borrows the other
 * mode's, so an admin who has only ever uploaded one logo sees it everywhere, in
 * both the editor's live preview and on the real IAM pages after a save.
 */
export const resolveOidcLogoUrl = (
  branding: { logoUrlLight: string | null; logoUrlDark: string | null },
  mode: "light" | "dark",
): string | null =>
  mode === "light"
    ? (branding.logoUrlLight ?? branding.logoUrlDark)
    : (branding.logoUrlDark ?? branding.logoUrlLight);
