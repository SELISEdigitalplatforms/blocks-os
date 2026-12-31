export const API_VERIFICATION_I18N_MODULE = "os.api-verification";

/** The console feature of the page, its menu entry and the rule APIs (spec §6.9). */
export const API_VERIFICATION_FEATURE = "api-verification";

const SUBPATH = "/api/os/api-verification-rules";

export const API_VERIFICATION_ENDPOINTS = {
  LIST: `${SUBPATH}/list`,
  SAVE: `${SUBPATH}/save`,
  DELETE: `${SUBPATH}/delete`,
} as const;

/** The settings pages beside this one under Secrets & Configs, relative to it. */
export const CAPTCHA_SETTINGS_PATH = "../captcha";
export const MFA_SETTINGS_PATH = "../mfa";

/** `blocks-os-net-react` is the service name the shared check compares; the page shows it as "blocks-os". */
export const SERVICE_LABELS: Readonly<Record<string, string>> = {
  "blocks-os-net-react": "blocks-os",
};

/** The `errors.code` values of the rule APIs and the key of their text. */
export const API_VERIFICATION_ERROR_KEYS: Readonly<Record<string, string>> = {
  api_name_required: "API_VERIFICATION.ERROR_API_NAME_REQUIRED",
  check_required: "API_VERIFICATION.ERROR_CHECK_REQUIRED",
  api_not_found: "API_VERIFICATION.ERROR_API_NOT_FOUND",
  check_not_supported: "API_VERIFICATION.ERROR_CHECK_NOT_SUPPORTED",
  option_not_supported: "API_VERIFICATION.ERROR_OPTION_NOT_SUPPORTED",
  captcha_not_configured: "API_VERIFICATION.ERROR_CAPTCHA_NOT_CONFIGURED",
  mfa_not_enabled: "API_VERIFICATION.ERROR_MFA_NOT_ENABLED",
};
