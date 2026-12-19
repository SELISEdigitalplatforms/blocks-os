import { getRuntimeEnv } from "@/lib/runtime-env";
import { tStatic } from "@seliseblocks/genesis-os";
import { z } from "zod";

const I18N_MODULE = "os.idp.settings";

const trimTrailingSlash = (value: string) => value.replace(/\/$/, "");

export const getBlocksIamBaseUrl = () => trimTrailingSlash(getRuntimeEnv("BLOCKS_IAM_BASE_URL"));

// Number.isInteger, not .int(): zod 4's .int() also rejects unsafe integers and skips the checks
// after it and iamConfigFormSchema's superRefine; zod 3's did neither.
const positiveInt = z.coerce
  .number<number>()
  .refine(Number.isInteger, {
    error: () => tStatic(I18N_MODULE, "AUTH_CONFIG_FORM.WHOLE_NUMBER"),
  })
  .min(1, { error: () => tStatic(I18N_MODULE, "AUTH_CONFIG_FORM.GREATER_THAN_ZERO") })
  .max(2147483647, {
    error: () => tStatic(I18N_MODULE, "AUTH_CONFIG_FORM.EXCEEDS_LIMIT"),
  });

export const authSettingsFormSchema = z.object({
  accessTokenValidForNumberMinutes: positiveInt,
  refreshTokenValidForNumberMinutes: positiveInt,
  absoluteRefreshTokenValidForNumberMinutes: positiveInt,
  rememberMeRefreshTokenValidForNumberMinutes: positiveInt,
  getNumberOfWrongAttemptsToLockTheAccount: positiveInt,
  accountLockDurationInMinutes: positiveInt,
  publicCertificatePath: z.string(),
});

export const grantTypesFormSchema = z.object({
  allowedGrantTypes: z
    .array(z.string())
    .min(1, { error: () => tStatic(I18N_MODULE, "AUTH_CONFIG_FORM.SELECT_GRANT_TYPE") }),
});

export type GrantTypesFormValues = z.infer<typeof grantTypesFormSchema>;

export type AuthSettingsFormValues = z.infer<typeof authSettingsFormSchema>;

export const iamConfigFormSchema = z
  .object({
    accountActivationPath: z.string(),
    accountVerificationPath: z.string(),
    recoverAccountPath: z.string(),
    accountActionBaseUrl: z.string(),
    useAccountActionBaseUrlAsDefault: z.boolean(),
    activationUrlLifetimeInMinutes: positiveInt,
    recoverAccountUrlLifetimeInMinutes: positiveInt,
    logoutOnPasswordChange: z.boolean(),
    isOidcEnabled: z.boolean(),
    passwordStrengthCheckerRegex: z.string(),
    collectPasswordOnActivation: z.boolean(),
    defaultLanguage: z.string(),
    confirmSsoSignUp: z.boolean(),
    emailFirstSignIn: z.boolean(),
  })
  .superRefine((values, ctx) => {
    if (values.isOidcEnabled || values.accountActionBaseUrl.trim()) return;

    ctx.addIssue({
      code: "custom",
      path: ["accountActionBaseUrl"],
      message: tStatic(I18N_MODULE, "AUTH_CONFIG_FORM.BASE_URL_REQUIRED"),
    });
  });

export type IamConfigFormValues = z.infer<typeof iamConfigFormSchema>;

/** Matches server default in SaveIamConfigurationRequest */
export const DEFAULT_PASSWORD_STRENGTH_REGEX_PLACEHOLDER =
  "^(?=.*[a-z])(?=.*[A-Z])(?=.*\\d)(?=.*[\\W_])[A-Za-z\\d\\W_]{8,30}$";

export const toAuthSettingsFormValues = (config: {
  accessTokenValidForNumberMinutes: number;
  refreshTokenValidForNumberMinutes: number;
  absoluteRefreshTokenValidForNumberMinutes: number;
  rememberMeRefreshTokenValidForNumberMinutes: number;
  getNumberOfWrongAttemptsToLockTheAccount: number;
  accountLockDurationInMinutes: number;
  publicCertificatePath: string;
}): AuthSettingsFormValues => ({
  accessTokenValidForNumberMinutes: config.accessTokenValidForNumberMinutes,
  refreshTokenValidForNumberMinutes: config.refreshTokenValidForNumberMinutes,
  absoluteRefreshTokenValidForNumberMinutes: config.absoluteRefreshTokenValidForNumberMinutes,
  rememberMeRefreshTokenValidForNumberMinutes: config.rememberMeRefreshTokenValidForNumberMinutes,
  getNumberOfWrongAttemptsToLockTheAccount: config.getNumberOfWrongAttemptsToLockTheAccount,
  accountLockDurationInMinutes: config.accountLockDurationInMinutes,
  publicCertificatePath: config.publicCertificatePath,
});

export const toIamConfigFormValues = (config: {
  accountActivationPath: string;
  accountVerificationPath: string;
  recoverAccountPath: string;
  accountActionBaseUrl: string;
  useAccountActionBaseUrlAsDefault: boolean;
  activationUrlLifetimeInMinutes: number;
  recoverAccountUrlLifetimeInMinutes: number;
  logoutOnPasswordChange: boolean;
  isOidcEnabled: boolean;
  passwordStrengthCheckerRegex: string;
  collectPasswordOnActivation: boolean;
  defaultLanguage?: string;
  confirmSsoSignUp?: boolean;
  emailFirstSignIn?: boolean;
}): IamConfigFormValues => ({
  accountActivationPath: config.accountActivationPath,
  accountVerificationPath: config.accountVerificationPath,
  recoverAccountPath: config.recoverAccountPath,
  accountActionBaseUrl: config.isOidcEnabled ? getBlocksIamBaseUrl() : config.accountActionBaseUrl,
  useAccountActionBaseUrlAsDefault: config.isOidcEnabled
    ? true
    : config.useAccountActionBaseUrlAsDefault,
  activationUrlLifetimeInMinutes: config.activationUrlLifetimeInMinutes,
  recoverAccountUrlLifetimeInMinutes: config.recoverAccountUrlLifetimeInMinutes,
  logoutOnPasswordChange: config.logoutOnPasswordChange,
  isOidcEnabled: config.isOidcEnabled,
  passwordStrengthCheckerRegex: config.passwordStrengthCheckerRegex,
  collectPasswordOnActivation: config.collectPasswordOnActivation,
  // Absent on servers predating the setting.
  defaultLanguage: config.defaultLanguage ?? "",
  // Absent on servers predating the setting; never saved means ask first.
  confirmSsoSignUp: config.confirmSsoSignUp ?? true,
  // Absent on IAM versions before story #409; off until an admin turns it on.
  emailFirstSignIn: config.emailFirstSignIn ?? false,
});

/** Under OIDC the server builds action links from its own host, so the stored base URL is the
 * IAM host rather than whatever an app domain seeded at project creation. */
export const applyOidcIamConfigOverrides = (values: IamConfigFormValues): IamConfigFormValues =>
  values.isOidcEnabled
    ? {
        ...values,
        accountActionBaseUrl: getBlocksIamBaseUrl(),
        useAccountActionBaseUrlAsDefault: false,
      }
    : values;

export const buildSavePayload = (
  config: {
    itemId?: string;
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
    defaultLanguage: string;
    confirmSsoSignUp?: boolean;
    emailFirstSignIn?: boolean;
    allowedGrantTypes: string[];
  },
  overrides: Partial<{
    itemId?: string;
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
    defaultLanguage: string;
    confirmSsoSignUp: boolean;
    emailFirstSignIn: boolean;
    allowedGrantTypes: string[];
  }>,
) => ({
  itemId: overrides.itemId ?? config.itemId ?? "",
  refreshTokenValidForNumberMinutes:
    overrides.refreshTokenValidForNumberMinutes ?? config.refreshTokenValidForNumberMinutes,
  absoluteRefreshTokenValidForNumberMinutes:
    overrides.absoluteRefreshTokenValidForNumberMinutes ??
    config.absoluteRefreshTokenValidForNumberMinutes,
  accessTokenValidForNumberMinutes:
    overrides.accessTokenValidForNumberMinutes ?? config.accessTokenValidForNumberMinutes,
  rememberMeRefreshTokenValidForNumberMinutes:
    overrides.rememberMeRefreshTokenValidForNumberMinutes ??
    config.rememberMeRefreshTokenValidForNumberMinutes,
  getNumberOfWrongAttemptsToLockTheAccount:
    overrides.getNumberOfWrongAttemptsToLockTheAccount ??
    config.getNumberOfWrongAttemptsToLockTheAccount,
  accountLockDurationInMinutes:
    overrides.accountLockDurationInMinutes ?? config.accountLockDurationInMinutes,
  publicCertificatePath: overrides.publicCertificatePath ?? config.publicCertificatePath,
  accountActivationPath: overrides.accountActivationPath ?? config.accountActivationPath,
  accountVerificationPath: overrides.accountVerificationPath ?? config.accountVerificationPath,
  recoverAccountPath: overrides.recoverAccountPath ?? config.recoverAccountPath,
  isOidcEnabled: overrides.isOidcEnabled ?? config.isOidcEnabled,
  accountActionBaseUrl: overrides.accountActionBaseUrl ?? config.accountActionBaseUrl,
  useAccountActionBaseUrlAsDefault:
    overrides.useAccountActionBaseUrlAsDefault ?? config.useAccountActionBaseUrlAsDefault,
  activationUrlLifetimeInMinutes:
    overrides.activationUrlLifetimeInMinutes ?? config.activationUrlLifetimeInMinutes,
  recoverAccountUrlLifetimeInMinutes:
    overrides.recoverAccountUrlLifetimeInMinutes ?? config.recoverAccountUrlLifetimeInMinutes,
  logoutOnPasswordChange: overrides.logoutOnPasswordChange ?? config.logoutOnPasswordChange,
  passwordStrengthCheckerRegex:
    overrides.passwordStrengthCheckerRegex ?? config.passwordStrengthCheckerRegex,
  collectPasswordOnActivation:
    overrides.collectPasswordOnActivation ?? config.collectPasswordOnActivation,
  defaultLanguage: overrides.defaultLanguage ?? config.defaultLanguage,
  confirmSsoSignUp: overrides.confirmSsoSignUp ?? config.confirmSsoSignUp ?? true,
  // Sent by every caller, so no screen drops it (IAM keeps the stored value when it is omitted).
  emailFirstSignIn: overrides.emailFirstSignIn ?? config.emailFirstSignIn ?? false,
  allowedGrantTypes: overrides.allowedGrantTypes ?? config.allowedGrantTypes,
});
