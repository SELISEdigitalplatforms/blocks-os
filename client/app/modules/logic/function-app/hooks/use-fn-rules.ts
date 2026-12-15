import { useEffect } from "react";
import { queryOptions, useQuery } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { FALLBACK_RULES, FALLBACK_SDK_TYPES } from "@/modules/logic/function-app/constants/fn-rules-fallback";
import { useFnRulesStore } from "@/modules/logic/function-app/hooks/fn-rules-store";
import { fnRulesService } from "@/modules/logic/function-app/services/fn-rules.service";
import { guideGaps } from "@/modules/logic/function-app/utils/guide-coverage";
import { ruleMismatches } from "@/modules/logic/function-app/utils/rule-parity";

/** Read once per session (the same for every project); after an hour a reopen asks again (a 304 when unchanged). */
const RULES_STALE_MS = 60 * 60_000;

export const fnRulesQueryOptions = () =>
  queryOptions({ queryKey: [FUNCTION_APP_QUERY_KEY, "fn-rules"], queryFn: fnRulesService.getRules, staleTime: RULES_STALE_MS, retry: 1 });

export const sdkTypesQueryOptions = () =>
  queryOptions({ queryKey: [FUNCTION_APP_QUERY_KEY, "sdk-types"], queryFn: fnRulesService.getSdkTypes, staleTime: RULES_STALE_MS, retry: 1 });

/**
 * Loads the Function BE's rules and SDK types into the store (the workbench calls it once). While they load, and when
 * the service cannot be reached, the built-in default stays in use and the status bar says so.
 */
export const useFnRulesSync = () => {
  const rules = useQuery(fnRulesQueryOptions());
  const sdk = useQuery(sdkTypesQueryOptions());
  const { setRules, setSdkTypes } = useFnRulesStore.getState();

  useEffect(() => {
    if (rules.data) setRules(rules.data, "service", ruleMismatches(rules.data));
    else if (rules.isError) setRules(FALLBACK_RULES, "built-in", []);
  }, [rules.data, rules.isError, setRules]);

  useEffect(() => {
    if (sdk.data) setSdkTypes(sdk.data, "service", guideGaps(sdk.data.files["functions.d.ts"] ?? ""));
    else if (sdk.isError) setSdkTypes(FALLBACK_SDK_TYPES, "built-in", []);
  }, [sdk.data, sdk.isError, setSdkTypes]);
};
