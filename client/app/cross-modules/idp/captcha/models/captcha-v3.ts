import type { LinkedSecretStatus } from "@/cross-modules/secrets/models/secret.model";

/** The threshold a first set-up starts with (spec §4.4). */
export const RECAPTCHA_V3_DEFAULT_THRESHOLD = 0.5;

/**
 * The reCAPTCHA v3 settings of the environment. The server never returns the secret, only the
 * linked secret's id and status. A damaged stored row comes back as `isEnable: true` with the
 * fields it could not read as null.
 */
export interface ICaptchaV3Config {
  isEnable: boolean;
  captchaKey: string | null;
  threshold: number | null;
  secretId: string | null;
  secretStatus: LinkedSecretStatus;
  /** Site key, threshold and an active secret are there, whether v3 is on or off. */
  isUsable: boolean;
  /** API Verification rules of the environment that need a captcha. */
  captchaRuleCount: number;
}

export interface ISaveCaptchaV3Payload {
  isEnable: boolean;
  captchaKey: string;
  /** Omitted: 0.5 on the first save, otherwise the stored value. */
  threshold?: number;
  /** Omit, or leave empty, to keep the stored secret. */
  captchaSecret?: string;
}

/** The refusal codes of a v3 save (spec §6.3). */
export const CAPTCHA_V3_ERROR_CODES = {
  THRESHOLD_INVALID: "captcha_v3_threshold_invalid",
  SITE_KEY_REQUIRED: "captcha_v3_site_key_required",
  SECRET_REQUIRED: "captcha_v3_secret_required",
} as const;
