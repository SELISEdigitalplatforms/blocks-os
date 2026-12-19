import { GRANT_TYPES } from "@blocks-idp/authentication/constants/authentication.constant";
import { SSO_PROVIDERS } from "@blocks-idp/authentication/constants/sso-providers.constant";

export interface IAuthConfiguration {
  accessTokenValidForNumberMinutes: number;
  accountLockDurationInMinutes: number;
  allowedGrantTypes: string[];
  getNumberOfWrongAttemptsToLockTheAccount: number;
  itemId: string;
  refreshTokenValidForNumberMinutes: number;
  rememberMeRefreshTokenValidForNumberMinutes: number;
  publicCertificatePath: string;
  isSelfSignUpAllowed: boolean;
  absoluteRefreshTokenValidForNumberMinutes?: number;
  accountActivationPath?: string;
  accountVerificationPath?: string;
  recoverAccountPath?: string;
  isOidcEnabled?: boolean;
  accountActionBaseUrl?: string;
  useAccountActionBaseUrlAsDefault?: boolean;
  activationUrlLifetimeInMinutes?: number;
  recoverAccountUrlLifetimeInMinutes?: number;
  logoutOnPasswordChange?: boolean;
  passwordStrengthCheckerRegex?: string;
  /** Absent on servers predating the setting, where a password is always collected. */
  collectPasswordOnActivation?: boolean;
  /** Project default language (e.g. "de-CH"); absent or null when not set, "en-US" then applies. */
  defaultLanguage?: string | null;
  /** "Ask for the email first on the IAM login page" (story #409); absent on older IAM versions. */
  emailFirstSignIn?: boolean;
}

export interface IAuthConfigPayload {
  projectKey: string;
}

export interface IGetAuthConfigResponse extends IAuthConfiguration {
  errors?: unknown | null;
  isSuccess?: boolean;
}

export interface ISaveAuthConfigPayload {
  itemId: string;
  refreshTokenValidForNumberMinutes: number;
  getNumberOfWrongAttemptsToLockTheAccount: number;
  accountLockDurationInMinutes: number;
  accessTokenValidForNumberMinutes: number;
  rememberMeRefreshTokenValidForNumberMinutes: number;
  allowedGrantTypes: string[];
  projectKey: string;
  isSelfSignUpAllowed: boolean;
}

export interface ISaveAuthConfigResponse {
  errors: unknown | null;
  isSuccess: boolean;
}

type SsoInfo = {
  provider: SSO_PROVIDERS;
  audience: string;
};

export type LoginOption = {
  allowedGrantTypes: GRANT_TYPES[];
  ssoInfo: SsoInfo[];
};
export type IGetProjectLoginOptionResponse = LoginOption;
