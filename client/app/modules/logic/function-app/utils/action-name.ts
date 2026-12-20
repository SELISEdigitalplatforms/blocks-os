import type { IFnRules } from "@/modules/logic/function-app/types/fn-rules.types";

/** Prefix of the Actions a function declares (`.blocks/actions.json`); the platform adds it. */
export const FUNCTION_ACTION_PREFIX = "fn.";

/** A Blocks catalog action (e.g. `iam.user.mfa_changed`): dotted lower-case words, 2 to 5 parts, `_` allowed after the first. */
const BLOCKS_ACTION_NAME = /^[a-z][a-z0-9]*(?:\.[a-z][a-z0-9_-]*){1,4}$/;

const matches = (pattern: string, name: string) => {
  try {
    // `pattern` is the Function BE's served rule (`GET /manage/rules`), not user input; a broken one matches nothing.
    // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
    return new RegExp(pattern).test(name);
  } catch {
    return false;
  }
};

/**
 * The one Action name rule a function may subscribe to (the OS server checks the same at save and in the trigger):
 * `fn.` + a declared name by the Function BE's served rule (`actions.namePattern`, `actions.maxNameLength` of
 * `GET /manage/rules`), or a Blocks action of at most the same length.
 */
export const isSubscribableActionName = (name: string, rules: IFnRules["actions"]): boolean => {
  if (name.startsWith(FUNCTION_ACTION_PREFIX)) {
    const declared = name.slice(FUNCTION_ACTION_PREFIX.length);
    return declared.length > 0 && declared.length <= rules.maxNameLength && matches(rules.namePattern, declared);
  }
  return name.length <= rules.maxNameLength && BLOCKS_ACTION_NAME.test(name);
};
