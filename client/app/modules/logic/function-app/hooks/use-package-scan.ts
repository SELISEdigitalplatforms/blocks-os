import { useQuery } from "@tanstack/react-query";
import { tStatic } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { securityScanService } from "@/modules/logic/function-app/services/security-scan.service";
import type { IPackageRef } from "@/modules/logic/function-app/types/security-scan.types";
import {
  isBlocked,
  packageKey,
  packageWarning,
  resultsByKey,
  uniquePackages,
  warningText,
  type IPackageWarning,
} from "@/modules/logic/function-app/utils/package-risk";

const SCAN_KEY = [FUNCTION_APP_QUERY_KEY, "package-scan"];

/** Verdicts change rarely; the server keeps them 6 hours too. */
const SCAN_STALE_MS = 30 * 60_000;

/**
 * The package check of a list of candidates (search hits, versions, installed packages). Warn only: a check that
 * fails or is unavailable shows no warning and never blocks an add.
 */
export const usePackageScan = (packages: readonly IPackageRef[], options?: { enabled?: boolean }) => {
  const list = uniquePackages(packages);
  const query = useQuery({
    queryKey: [...SCAN_KEY, list.map((item) => packageKey(item.name, item.version))],
    queryFn: () => securityScanService.scanPackages(list),
    enabled: (options?.enabled ?? true) && list.length > 0,
    staleTime: SCAN_STALE_MS,
    retry: false,
  });
  const results = resultsByKey(query.data?.results);
  const warningOf = (name: string, version: string): IPackageWarning | null => packageWarning(results.get(packageKey(name, version)));
  return { warningOf, isChecking: query.isFetching };
};

/** The check of one version right before an add (quick fix, "Add"); null when the check could not answer. */
export const checkPackage = async (name: string, version: string): Promise<IPackageWarning | null> => {
  try {
    const answer = await securityScanService.scanPackages([{ name, version }]);
    return packageWarning(resultsByKey(answer.results).get(packageKey(name, version)));
  } catch {
    return null;
  }
};

const translate = (key: string, values?: Record<string, string>) => tStatic(FUNCTION_APP_MODULE, key, values);

/**
 * The check right before an add that has no list to show it in (quick fix, "Add" of a missing import). A blocked
 * version is not added (false, with the reason); any other warning is shown and the add goes on.
 */
export const checkBeforeAdd = async (name: string, version: string): Promise<boolean> => {
  const warning = await checkPackage(name, version);
  if (!warning) return true;
  const text = warningText(warning, translate);
  if (isBlocked(warning)) {
    showErrorToast({ errors: translate("SECURITY.ADD_REFUSED", { name, reason: text }) });
    return false;
  }
  showInfoToast({ description: translate("SECURITY.CHECK_WARNING", { name, version, warning: text }) });
  return true;
};
