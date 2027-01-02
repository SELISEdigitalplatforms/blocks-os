import { z } from "zod";
import { tStatic } from "@seliseblocks/genesis-os";
import { linkedSecretRepairRequiredMessage } from "@/cross-modules/secrets/components/linked-secret-status/linked-secret-status";
import { RECAPTCHA_V3_DEFAULT_THRESHOLD, type ICaptchaV3Config } from "../../models/captcha-v3";

const I18N_MODULE = "os.idp.captcha";

/** A number from 0.0 to 1.0, both included (spec §6.3). */
export const isValidThreshold = (value: string): boolean => {
  if (value.trim() === "") return false;
  const number = Number(value);
  return Number.isFinite(number) && number >= 0 && number <= 1;
};

/**
 * The set-up and edit form. The secret is required on the first set-up and when the linked
 * secret is archived or missing; on an ordinary edit, empty keeps the stored secret.
 */
export const buildRecaptchaV3FormSchema = (secretRequired: boolean, needsNewSecret: boolean) => {
  const secretMessage = needsNewSecret
    ? linkedSecretRepairRequiredMessage()
    : tStatic(I18N_MODULE, "CONFIGURE_CAPTCHA_FORM.SECRET_REQUIRED");
  return z.object({
    captchaKey: z
      .string()
      .trim()
      .min(1, tStatic(I18N_MODULE, "CONFIGURE_CAPTCHA_FORM.SITE_KEY_REQUIRED")),
    captchaSecret: secretRequired || needsNewSecret ? z.string().min(1, secretMessage) : z.string(),
    threshold: z
      .string()
      .refine(isValidThreshold, tStatic(I18N_MODULE, "RECAPTCHA_V3_MODAL.THRESHOLD_ERROR")),
  });
};

export type RecaptchaV3FormValues = {
  captchaKey: string;
  captchaSecret: string;
  threshold: string;
};

/** The form's starting values: the saved settings, or an empty set-up with 0.5. Never a secret. */
export const recaptchaV3FormDefaults = (
  settings: ICaptchaV3Config | null | undefined,
): RecaptchaV3FormValues => ({
  captchaKey: settings?.captchaKey ?? "",
  captchaSecret: "",
  threshold: String(settings?.threshold ?? RECAPTCHA_V3_DEFAULT_THRESHOLD),
});
