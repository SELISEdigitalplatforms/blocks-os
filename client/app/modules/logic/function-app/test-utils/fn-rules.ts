import { FALLBACK_RULES } from "@/modules/logic/function-app/constants/fn-rules-fallback";
import { useFnRulesStore } from "@/modules/logic/function-app/hooks/fn-rules-store";
import type { IFnRules } from "@/modules/logic/function-app/types/fn-rules.types";

/** Puts rules in the store as if the service had sent them; returns what puts the previous rules back. */
export const serveRules = (change: (rules: IFnRules) => IFnRules = (rules) => rules): (() => void) => {
  const before = useFnRulesStore.getState();
  useFnRulesStore.getState().setRules(change({ ...FALLBACK_RULES, version: "served" }), "service", []);
  return () => useFnRulesStore.getState().setRules(before.rules, before.rulesSource, before.mismatches);
};
