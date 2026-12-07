import { useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { refreshWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { DEPLOYS_QUERY_KEY } from "@/modules/logic/function-app/hooks/use-deploys";
import { scmService } from "@/modules/logic/function-app/components/scm/scm.service";
import {
  discardChanges,
  getLatest,
  saveDraftFile,
  saveVersion,
  saveVersionAndDeploy,
} from "@/modules/logic/function-app/components/scm/scm-actions";
import { DRAFT, type IDiffQuery, type ISaveVersionResult } from "@/modules/logic/function-app/components/scm/scm.types";
import { useSecurityScanStore } from "@/modules/logic/function-app/components/problems/security-scan-store";

const SCM_KEY = [FUNCTION_APP_QUERY_KEY, "scm"];
const HISTORY_KEY = [FUNCTION_APP_QUERY_KEY, "history"];

/** Versions shown per page in the Versions list and the file timeline. */
export const VERSIONS_PAGE = 30;

/** A compare that ends in a saved version never changes; one that ends in the draft does. */
const staleTimeOf = (diff: IDiffQuery) => (diff.to && diff.to !== DRAFT ? Infinity : 0);

/** Saved versions, newest first (all, or the ones that changed `path`). */
export const useVersions = (size: number, path?: string | null, options?: { enabled?: boolean }) =>
  useQuery({
    queryKey: [...HISTORY_KEY, 0, size, path ?? ""],
    queryFn: () => functionAppService.getHistory(0, size, path),
    enabled: options?.enabled ?? true,
    staleTime: 5_000,
  });

/** Changed files of a compare, without contents. */
export const useDiffSummary = (diff: IDiffQuery, options?: { enabled?: boolean }) =>
  useQuery({
    queryKey: [...SCM_KEY, "summary", diff.from ?? "", diff.to ?? "", diff.path ?? ""],
    queryFn: () => scmService.getDiffSummary(diff),
    enabled: options?.enabled ?? true,
    staleTime: staleTimeOf(diff),
  });

/** One file's two sides of a compare. */
export const useFileDiff = (diff: IDiffQuery, options?: { enabled?: boolean }) =>
  useQuery({
    queryKey: [...SCM_KEY, "diff", diff.from ?? "", diff.to ?? "", diff.path ?? ""],
    queryFn: async () => (await scmService.getDiff(diff))[0] ?? null,
    enabled: options?.enabled ?? true,
    staleTime: staleTimeOf(diff),
  });

/** Every file of a saved version with its content (immutable, cached for good). */
export const useVersionFiles = (commitId: string | null | undefined) =>
  useQuery({
    queryKey: [...SCM_KEY, "files", commitId],
    queryFn: () => scmService.getDiff({ to: commitId }),
    enabled: !!commitId,
    staleTime: Infinity,
  });

export const useConflict = (path: string | null) =>
  useQuery({
    queryKey: [...SCM_KEY, "conflict", path],
    queryFn: () => scmService.getConflict(path as string),
    enabled: !!path,
    retry: false,
  });

export const useConfigStatus = (names: readonly string[], secrets: readonly string[], options?: { enabled?: boolean }) =>
  useQuery({
    queryKey: [...SCM_KEY, "config-status", [...names].sort((a, b) => a.localeCompare(b)), [...secrets].sort((a, b) => a.localeCompare(b))],
    queryFn: () => scmService.getConfigStatus(names, secrets),
    enabled: (options?.enabled ?? true) && names.length + secrets.length > 0,
    retry: false,
  });

/** After any change of the draft or the versions. */
export const refreshScm = (queryClient: QueryClient) =>
  Promise.all([
    refreshWorkspace(queryClient),
    queryClient.invalidateQueries({ queryKey: HISTORY_KEY }),
    queryClient.invalidateQueries({ queryKey: SCM_KEY }),
  ]);

const useRefreshing = <TArgs, TResult>(run: (args: TArgs) => Promise<TResult>, alsoDeploys = false) => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: run,
    onSettled: () =>
      Promise.all([refreshScm(queryClient), alsoDeploys ? queryClient.invalidateQueries({ queryKey: DEPLOYS_QUERY_KEY }) : null]),
  });
};

/** A new saved version gets its security check shown in PROBLEMS (the console asks the Function BE after the save). */
const trackCheck = (saved: ISaveVersionResult) => {
  if (saved.committed && saved.commit) useSecurityScanStore.getState().track(saved.commit);
  return saved;
};

export const useSaveVersion = () =>
  useRefreshing(async ({ message, version }: { message: string; version: number }) => trackCheck(await saveVersion(message, version)));

export const useSaveVersionAndDeploy = () =>
  useRefreshing(async ({ message, version }: { message: string; version: number }) => {
    const result = await saveVersionAndDeploy(message, version);
    trackCheck(result.saved);
    return result;
  }, true);

export const useDiscardChanges = () =>
  useRefreshing(({ version, path }: { version: number; path: string | null }) => discardChanges(version, path));

export const useRestoreVersion = () =>
  useRefreshing(async ({ commitId }: { commitId: string }) => trackCheck(await scmService.restoreVersion(commitId)));

export const useGetLatest = () => useRefreshing(({ version }: { version: number }) => getLatest(version));

export const useSaveDraftFile = () =>
  useRefreshing(({ path, content, version }: { path: string; content: string; version: number }) => saveDraftFile(path, content, version));
