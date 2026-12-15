import { FN_SERVICE_PATHS as P } from "@/modules/logic/function-app/constants/function-app.constant";
import { FALLBACK_RULES } from "@/modules/logic/function-app/constants/fn-rules-fallback";
import { fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import type { IFnRules, ISdkTypes } from "@/modules/logic/function-app/types/fn-rules.types";

const isObject = (value: unknown): value is Record<string, unknown> => typeof value === "object" && value !== null && !Array.isArray(value);

/**
 * The rules the Function BE builds with. A group an older service does not send yet keeps the built-in value; an
 * answer that is not rules at all is an error (the caller then uses the built-in rules).
 */
export const toRules = (value: unknown): IFnRules => {
  if (!isObject(value) || typeof value.version !== "string" || !isObject(value.functionId) || !Array.isArray(value.blockedModules)) {
    throw new Error("The Functions service did not answer with rules.");
  }
  return { ...FALLBACK_RULES, ...(value as Partial<IFnRules>), cases: { ...FALLBACK_RULES.cases, ...(isObject(value.cases) ? value.cases : {}) } };
};

/** The SDK declaration files; an answer without both files is an error. */
export const toSdkTypes = (value: unknown): ISdkTypes => {
  const files = isObject(value) && isObject(value.files) ? value.files : {};
  if (typeof files["functions.d.ts"] !== "string" || typeof files["globals.d.ts"] !== "string") {
    throw new Error("The Functions service did not answer with the SDK types.");
  }
  const version = isObject(value) && typeof value.version === "string" ? value.version : "";
  return { version, files: files as Record<string, string> };
};

/**
 * The rules and SDK types of the Function BE (`/api/fn/manage/rules`, `/sdk-types`). The browser keeps the answers and
 * asks again with their ETag, so a repeat read is a small 304.
 */
export const fnRulesService = {
  getRules: async () => toRules(await fnRequest<unknown>(P.RULES)),
  getSdkTypes: async () => toSdkTypes(await fnRequest<unknown>(P.SDK_TYPES)),
};
