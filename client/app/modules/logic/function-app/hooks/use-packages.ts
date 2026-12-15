import { useQuery } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { packagesIn } from "@/modules/logic/function-app/utils/code-scan";
import { isSourceFile } from "@/modules/logic/function-app/utils/workspace";

const PACKAGES_KEY = [FUNCTION_APP_QUERY_KEY, "packages"];

/** The server takes 1 to 100 characters; one letter finds noise, so the search starts at two. */
export const MIN_SEARCH = 2;

export const usePackageSearch = (text: string) => {
  const q = text.trim();
  return useQuery({
    queryKey: [...PACKAGES_KEY, "search", q],
    queryFn: () => functionAppService.searchPackages(q, 20),
    enabled: q.length >= MIN_SEARCH && q.length <= 100,
    staleTime: 60_000,
    retry: false,
  });
};

export const usePackageVersions = (name: string | null) =>
  useQuery({
    queryKey: [...PACKAGES_KEY, "versions", name],
    queryFn: () => functionAppService.getPackageVersions(name as string),
    enabled: !!name,
    staleTime: 60_000,
    retry: false,
  });

/** License of an installed package: the search hit with exactly its name. */
export const usePackageInfo = (name: string) =>
  useQuery({
    queryKey: [...PACKAGES_KEY, "info", name],
    queryFn: async () => (await functionAppService.searchPackages(name, 5)).find((hit) => hit.name === name) ?? null,
    staleTime: 5 * 60_000,
    retry: false,
  });

/** Package name → the source files that import it. */
export const packageUsage = (snapshot: ReadonlyMap<string, string>) => {
  const usage = new Map<string, string[]>();
  snapshot.forEach((content, path) => {
    if (!isSourceFile(path)) return;
    packagesIn(content).forEach((name) => usage.set(name, [...(usage.get(name) ?? []), path]));
  });
  return usage;
};
