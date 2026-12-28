import type { IOidcClientLoginPolicy } from "@blocks-idp/authentication/models/login-policy.model";

export interface IGetOidcPayload {
  projectKey: string;
  clientId?: string;
}

export interface IOidcConfig {
  itemId: string;
  createdDate: string;
  lastUpdatedDate: string;
  createdBy: string;
  language: string;
  lastUpdatedBy: string;
  organizationIds: string[];
  tags: string[];
  /** Never returned by the list or detail API. Shown once on create and on rotate only. */
  clientSecret?: string | null;
  redirectUris?: string[];
  redirectUri?: string;
  scope: string;
  audience: string;
  isAutoRedirect: boolean;
  isActive: boolean;
  requirePkce: boolean;
  registerAsIdentityProvider?: boolean;
  isDeviceFlowClient?: boolean;
  allowedResponseTypes: string[];
  allowedServiceAccessResources?: string[];
  tenantId: string;
  clientDisplayName: string;
  clientType?: string | null;
  useTokensCookie?: boolean;
}
/**
 * Optional token lifetimes of one OIDC client, in minutes. `null` means the project setting is used.
 */
export interface IOidcClientTokenLifetimes {
  accessTokenValidForNumberMinutes: number | null;
  refreshTokenValidForNumberMinutes: number | null;
  absoluteRefreshTokenValidForNumberMinutes: number | null;
}

export interface IGetOidcCredentialResponse {
  oIDCClientCredential: IOidcConfig;
  /** Absent on servers without per-client lifetimes; `null` when the client uses the project settings. */
  tokenLifetimes?: IOidcClientTokenLifetimes | null;
  /** Absent on older servers; `null` means Default (follow the project setting). */
  loginPolicy?: IOidcClientLoginPolicy | null;
  errors: Record<string, string> | null;
  isSuccess: boolean;
}

export interface IGetOidcCredentialsResponse {
  oIDCClientCredentials: IOidcConfig[];
  /** Keyed by client item id; only clients that have a sign-in policy are listed. */
  loginPolicies?: Record<string, IOidcClientLoginPolicy>;
  errors: Record<string, string> | null;
  isSuccess: boolean;
}

export interface ISaveOidcCredentialPayload {
  isAutoRedirect: boolean;
  isActive: boolean;
  itemId: string;
  redirectUris: string[];
  scope: string;
  requirePkce: boolean;
  registerAsIdentityProvider: boolean;
  isDeviceFlowClient: boolean;
  externalDiscoveryEndpoint?: string;
  allowedResponseTypes: string[];
  allowedServiceAccessResources?: string[];
  clientDisplayName: string;
  clientType?: string | null;
  useTokensCookie?: boolean;
  /**
   * Sent only when a lifetime field was changed. Absent keeps the client's stored values; a `null`
   * field means "use the project setting".
   */
  tokenLifetimes?: IOidcClientTokenLifetimes;
  /**
   * Sent by the edit/create form. Absent (or null) keeps the stored policy, so the status toggle
   * and device-flow clients leave it out.
   */
  loginPolicy?: IOidcClientLoginPolicy;
}

export interface ISaveOidcCredentialResponse {
  audience: string;
  isAutoRedirect: boolean;
  isActive: boolean;
  itemId: string;
  projectKey: string;
  redirectUris: string[];
  scope: string;
  requirePkce: boolean;
  isDeviceFlowClient: boolean;
  allowedResponseTypes: string[];
  allowedServiceAccessResources?: string[];
  clientDisplayName: string;
}

/** Top-level fields of the save response body (it is not wrapped in `data`). */
export interface ISaveOidcCredentialResult {
  itemId?: string | null;
  /** Set on create only (not for device-flow clients): the one time the new secret is returned. */
  clientSecret?: string | null;
}

export interface IOidcUiThemePalette {
  primary: string;
  secondary: string;
  background: string;
  surface: string;
  text: string;
  mutedText: string;
  success: string;
  danger: string;
  border: string;
  borderStrong: string;
  accentSoft: string;
  buttonText: string;
}

export interface IOidcUiTemplate {
  branding: {
    logoUrlLight: string | null;
    logoUrlDark: string | null;
    brandName: string;
  };
  theme: {
    light: IOidcUiThemePalette;
    dark: IOidcUiThemePalette;
  };
  pages: {
    login: {
      heading: string;
      emailLabel: string;
      passwordLabel: string;
      forgotPasswordLink: string;
      submitButton: string;
      signupPrompt: string;
      signupLink: string;
      ssoSeparatorText: string | null;
      activationErrorTitle: string;
      activationErrorMessage: string;
      activateAccountButton: string;
      backToLoginButton: string;
    };
    /**
     * The IAM login page's email step (story #409 rule 12). IAM treats a missing page or field as
     * its default; the console always fills and saves all eight.
     */
    emailFirst: {
      heading: string;
      emailLabel: string;
      continueButton: string;
      providerChoiceHeading: string;
      /** "{provider}" is replaced with the matching entry's display name. */
      redirectingMessage: string;
      signInAnotherWayLink: string;
      useDifferentEmailLink: string;
      noMatchMessage: string;
    };
    signup: {
      heading: string;
      firstNameLabel: string;
      lastNameLabel: string;
      emailLabel: string;
      organizationNameLabel: string;
      submitButton: string;
      creatingButton: string;
      termsPrefix: string;
      termsLinkText: string;
      /** Where the consent line's Terms link points. Null falls back to the Blocks default. */
      termsLinkUrl: string | null;
      privacyLinkText: string;
      /** Where the consent line's Privacy link points. Null falls back to the Blocks default. */
      privacyLinkUrl: string | null;
      termsConjunction: string;
      loginPrompt: string;
      loginLink: string;
      ssoSeparatorText: string | null;
      successTitle: string;
      successSubtitle: string;
      emailSentTitle: string;
      emailSentSubtitle: string;
      resendPromptTitle: string;
      resendPromptSubtitle: string;
      resendButton: string;
      loginSentPrompt: string;
      loginSentLink: string;
    };
    forgotPassword: {
      heading: string;
      introText: string;
      emailLabel: string;
      submitButton: string;
      backToLoginButton: string;
      successTitle: string;
      successSubtitle: string;
      resendPromptTitle: string;
      resendPromptSubtitle: string;
      resendButton: string;
      loginPrompt: string;
      loginLink: string;
    };
    resetPassword: {
      heading: string;
      passwordLabel: string;
      confirmPasswordLabel: string;
      logoutFromDevicesLabel: string;
      submitButton: string;
      resettingButton: string;
      missingCodeMessage: string;
      requestNewLinkButton: string;
      backToLoginButton: string;
      successTitle: string;
      successSubtitle: string;
      readyTitle: string;
      readySubtitle: string;
      loginButton: string;
    };
    activation: {
      heading: string;
      firstNameLabel: string;
      lastNameLabel: string;
      passwordLabel: string;
      confirmPasswordLabel: string;
      submitButton: string;
      activatingButton: string;
      successTitle: string;
      successSubtitle: string;
      invalidHeading: string;
      invalidMessage: string;
      expiredHeading: string;
      expiredMessage: string;
      alreadyActiveHeading: string;
      alreadyActiveMessage: string;
      resendButton: string;
      resendSuccessMessage: string;
      resendFailureMessage: string;
      autoConfirmCaptchaText: string;
      autoConfirmProgressText: string;
      autoActivatingLabel: string;
      readyTitle: string;
      readyWithPasswordSubtitle: string;
      readySubtitle: string;
      loginButton: string;
      backToLoginButton: string;
    };
    mfa: {
      heading: string;
      submitButton: string;
      resendButton: string | null;
    };
    accountSelector: {
      heading: string;
      subheading: string | null;
      bodyText: string;
    };
    shared: {
      footerText: string;
      helpPrompt: string;
      supportLinkText: string;
      /** Where the support link points: a web address, or `mailto:` and an email address. Null falls back to the Blocks default. */
      supportLinkUrl: string | null;
    };
  };
  layout: {
    /** Whether IAM's sign-in pages show the right-column animation panel beside the form. */
    showAnimationPanel: boolean;
  };
}

export interface IGetOidcUiTemplateResponse {
  template: IOidcUiTemplate | null;
}

export interface ISaveOidcUiTemplateResponse {
  isSuccess: boolean;
  itemId?: string | null;
  errors?: Record<string, string>;
}

export interface IGetClientsPayload {
  projectKey: string;
}

export interface IClientCredentialsConfig {
  itemId: string;
  name: string;
  /** Never returned by the list API. Shown once on create and on rotate only. */
  clientSecret?: string | null;
  accessTokenValidForNumberMinutes: number;
  roles: string[];
  permissions: string[];
  isActive: boolean;
  createdDate: string;
  lastUpdatedDate: string;
  createdBy: string;
  language: string;
  lastUpdatedBy: string;
  organizationId: string;
  tags: string[];
}

export interface ISaveClientCredentialPayload {
  itemId?: string | null;
  name: string;
  isActive: boolean;
  accessTokenValidForNumberMinutes: number;
  roles: string[];
  permissions: string[];
  projectKey: string;
  /**
   * The organization the credential is issued for. Sent on create only, and only when
   * multi-org is enabled — the server ignores it on update, because re-scoping a live
   * credential would change the reach of tokens running services already hold.
   */
  organizationId?: string;
}

export interface ISaveClientCredentialResponse {
  itemId: string;
  name: string;
  isActive: boolean;
  accessTokenValidForNumberMinutes: number;
  roles: string[];
  permissions: string[];
  isSuccess: boolean;
  /** Set on create only: the one time the new secret is returned. */
  clientSecret?: string | null;
  errors?: Record<string, string>;
}

export interface TabValue {
  tabValue: string;
}
export interface IDeleteOidcClientPayload {
  itemId: string | null;
  projectKey: string;
}
export interface IDeleteOidcClientResponse {
  errors: {
    additionalProp1: string;
    additionalProp2: string;
    additionalProp3: string;
  };
  isSuccess: boolean;
}

export interface IRotateClientCredentialSecretResponse {
  isSuccess: boolean;
  clientSecret?: string | null;
  errors?: Record<string, string>;
}

export interface IRotateOidcClientSecretPayload {
  itemId: string;
  projectKey: string;
}

export interface IRotateOidcClientSecretResponse {
  isSuccess: boolean;
  itemId: string;
  clientId: string;
  clientSecret: string;
  rotatedAt: string;
  rotatedBy: string;
  errors?: Record<string, string>;
}
