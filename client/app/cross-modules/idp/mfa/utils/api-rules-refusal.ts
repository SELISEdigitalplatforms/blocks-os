import { isErrorWithErrors } from "@/lib/error";

/** blocks-iam keeps MFA while API Verification rules need it: `409 { error, count }` (spec §6.6). */
export const MFA_REQUIRED_BY_API_RULES = "mfa_required_by_api_rules";

/** The number of rules that need MFA when `error` is that refusal, else null. */
export const mfaApiRulesCount = (error: unknown): number | null => {
  if (!isErrorWithErrors(error) || error.errors.error !== MFA_REQUIRED_BY_API_RULES) return null;
  const count = Number(error.errors.count);
  return Number.isFinite(count) ? count : 0;
};
