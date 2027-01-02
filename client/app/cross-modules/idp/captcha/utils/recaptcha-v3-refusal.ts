import { tStatic } from "@seliseblocks/genesis-os";
import { isErrorWithErrors } from "@/lib/error";
import { captchaApiRulesCount } from "./api-rules-refusal";
import { CAPTCHA_V3_ERROR_CODES } from "../models/captcha-v3";

const I18N_MODULE = "os.idp.captcha";

/**
 * Why a reCAPTCHA v3 save or delete was refused, in the texts of spec §4.5, or null when the
 * error is none of the known refusals (the caller then shows the server's errors as they are).
 */
export const recaptchaV3RefusalMessage = (error: unknown): string | null => {
  const rules = captchaApiRulesCount(error);
  if (rules !== null) return tStatic(I18N_MODULE, "RECAPTCHA_V3_TOGGLE.REFUSED", { count: rules });
  if (!isErrorWithErrors(error)) return null;
  switch (error.errors.code) {
    case CAPTCHA_V3_ERROR_CODES.THRESHOLD_INVALID:
      return tStatic(I18N_MODULE, "RECAPTCHA_V3_MODAL.THRESHOLD_ERROR");
    case CAPTCHA_V3_ERROR_CODES.SITE_KEY_REQUIRED:
      return tStatic(I18N_MODULE, "CONFIGURE_CAPTCHA_FORM.SITE_KEY_REQUIRED");
    case CAPTCHA_V3_ERROR_CODES.SECRET_REQUIRED:
      return tStatic(I18N_MODULE, "RECAPTCHA_V3_MODAL.SECRET_NOT_ACTIVE");
    default:
      return null;
  }
};
