import { isErrorWithErrors } from "@/lib/error";

/** The server keeps the last usable captcha configuration while API Verification rules need it (spec §6.5). */
export const CAPTCHA_REQUIRED_BY_API_RULES = "captcha_required_by_api_rules";

/** The number of rules that need captcha when `error` is that refusal, else null. */
export const captchaApiRulesCount = (error: unknown): number | null => {
  if (!isErrorWithErrors(error) || error.errors.code !== CAPTCHA_REQUIRED_BY_API_RULES) return null;
  const count = Number(error.errors.count);
  return Number.isFinite(count) ? count : 0;
};
