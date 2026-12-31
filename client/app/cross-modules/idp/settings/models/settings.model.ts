export type SettingsTabValue =
  "iam-config" | "auth-config" | "organization-config" | "signup-settings";

export interface ISettingsAuthConfig {
  itemId: string;
  allowedGrantTypes: string[];
  accessTokenValidForNumberMinutes: number;
  refreshTokenValidForNumberMinutes: number;
  absoluteRefreshTokenValidForNumberMinutes: number;
  rememberMeRefreshTokenValidForNumberMinutes: number;
  getNumberOfWrongAttemptsToLockTheAccount: number;
  accountLockDurationInMinutes: number;
  publicCertificatePath: string;
  accountActivationPath: string;
  accountVerificationPath: string;
  recoverAccountPath: string;
  isOidcEnabled: boolean;
  accountActionBaseUrl: string;
  useAccountActionBaseUrlAsDefault: boolean;
  activationUrlLifetimeInMinutes: number;
  recoverAccountUrlLifetimeInMinutes: number;
  logoutOnPasswordChange: boolean;
  passwordStrengthCheckerRegex: string;
  collectPasswordOnActivation: boolean;
  /** Project default language; empty when not set ("en-US" then applies). */
  defaultLanguage: string;
  /**
   * Whether a hosted SSO sign-in from the log in page that finds no account asks before one is created
   * ("No account for this email yet"). True when the project never saved it.
   */
  confirmSsoSignUp: boolean;
  /** "Ask for the email first on the IAM login page" (story #409). Absent or not a boolean: false. */
  emailFirstSignIn: boolean;
}

export interface ISettingsOrganizationConfig {
  itemId: string;
  allowCreationFromCloud: boolean;
  allowCreationFromConstruct: boolean;
  allowOrgCreationFromSignup: boolean;
  allowOrgCreationFromPortal: boolean;
  isMultiOrgEnabled: boolean;
  consentForMultiOrgEnable: boolean;
  defaultRolesOnOrgCreation: string[];
  defaultPermissionsOnOrgCreation: string[];
  keepOrgRolesSameAsDefaultRoles: boolean;
  keepOrgPermissionsSameAsDefaultPermissions: boolean;
  isSignupAutoJoinEnabled: boolean;
  signupAutoJoinOrganizationId: string | null;
  allowNoOrgSignInForDisabledOrganizations: boolean;
}

export interface ISettingsSaveOrganizationConfigPayload {
  allowOrgCreationFromCloud: boolean;
  allowOrgCreationFromConstruct: boolean;
  allowOrgCreationFromSignup: boolean;
  allowOrgCreationFromPortal: boolean;
  isMultiOrgEnabled: boolean;
  consentForMultiOrgEnable: boolean;
  defaultRolesOnOrgCreation: string[];
  defaultPermissionsOnOrgCreation: string[];
  keepOrgRolesSameAsDefaultRoles: boolean;
  keepOrgPermissionsSameAsDefaultPermissions: boolean;
  isSignupAutoJoinEnabled: boolean;
  signupAutoJoinOrganizationId?: string | null;
  allowNoOrgSignInForDisabledOrganizations: boolean;
}

export interface ISettingsSaveAuthConfigPayload {
  itemId: string;
  refreshTokenValidForNumberMinutes: number;
  absoluteRefreshTokenValidForNumberMinutes: number;
  accessTokenValidForNumberMinutes: number;
  rememberMeRefreshTokenValidForNumberMinutes: number;
  getNumberOfWrongAttemptsToLockTheAccount: number;
  accountLockDurationInMinutes: number;
  publicCertificatePath: string;
  accountActivationPath: string;
  accountVerificationPath: string;
  recoverAccountPath: string;
  isOidcEnabled: boolean;
  accountActionBaseUrl: string;
  useAccountActionBaseUrlAsDefault: boolean;
  activationUrlLifetimeInMinutes: number;
  recoverAccountUrlLifetimeInMinutes: number;
  logoutOnPasswordChange: boolean;
  passwordStrengthCheckerRegex: string;
  collectPasswordOnActivation: boolean;
  /** Empty keeps the stored value. */
  defaultLanguage: string;
  /** True: ask before creating an account on a hosted SSO sign-in. False: create it automatically. */
  confirmSsoSignUp: boolean;
  /** Every save sends it: the form value on the IAM tab, the loaded value elsewhere. */
  emailFirstSignIn: boolean;
  allowedGrantTypes: string[];
}

export interface ISettingsSignupConfig {
  isSignUpEnable: boolean;
  isEmailPasswordSignUpEnabled: boolean;
  isSSoSignUpEnabled: boolean;
  /** Email code (OTP) sign-up. Absent or not a boolean: false. */
  isEmailOtpSignUpEnabled: boolean;
  defaultRolesForNewUser: string[];
  defaultPermissionsForNewUser: string[];
}

export interface ISettingsSaveSignupConfigPayload {
  isSignUpEnable: boolean;
  isEmailPasswordSignUpEnabled: boolean;
  isSSoSignUpEnabled: boolean;
  /** Always sent: IAM keeps the stored value only when it is omitted. */
  isEmailOtpSignUpEnabled: boolean;
  defaultRolesForNewUserOnSignUp: string[];
  defaultPermissionsForNewUserOnSignUp: string[];
}
