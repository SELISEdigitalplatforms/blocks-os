import { queryOptions, useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";

export const WORKSPACE_QUERY_KEY = [FUNCTION_APP_QUERY_KEY, "workspace"];
const FILE_QUERY_KEY = [FUNCTION_APP_QUERY_KEY, "file"];
const DIFF_QUERY_KEY = [FUNCTION_APP_QUERY_KEY, "diff"];
const HISTORY_QUERY_KEY = [FUNCTION_APP_QUERY_KEY, "history"];

/** Shared by the hook and by the route's early fetch, so both fill the same cache entry. */
export const workspaceQueryOptions = () =>
  queryOptions({
    queryKey: WORKSPACE_QUERY_KEY,
    queryFn: () => functionAppService.getWorkspace(),
    staleTime: 5_000,
  });

/** The working copy, its files and the version every change must send back. */
export const useWorkspace = () => useQuery(workspaceQueryOptions());

/**
 * One file of the working copy (or of a commit). The hash is part of the key, so a file someone changed is fetched
 * again while an unchanged one comes from the cache.
 */
export const useWorkspaceFile = (
  path: string | null | undefined,
  options?: { hash?: string | null; commitId?: string | null; enabled?: boolean },
) =>
  useQuery({
    queryKey: [...FILE_QUERY_KEY, path, options?.commitId ?? "wc", options?.hash ?? ""],
    queryFn: () => functionAppService.getFile(path as string, options?.commitId),
    enabled: !!path && (options?.enabled ?? true),
    // The hash is the SHA-256 of the content: a file under a known hash (or in a commit) never changes.
    staleTime: options?.commitId || options?.hash ? Infinity : 0,
  });

/** No ids: base commit vs working copy. With ids: `from` → `to` (both commits; immutable, so cached). */
export const useWorkspaceDiff = (from?: string | null, to?: string | null, options?: { enabled?: boolean }) =>
  useQuery({
    queryKey: [...DIFF_QUERY_KEY, from ?? "", to ?? ""],
    queryFn: () => functionAppService.getDiff(from, to),
    enabled: options?.enabled ?? true,
    staleTime: to ? Infinity : 0,
  });

export const useHistory = (page: number, size: number, path?: string | null, options?: { enabled?: boolean }) =>
  useQuery({
    queryKey: [...HISTORY_QUERY_KEY, page, size, path ?? ""],
    queryFn: () => functionAppService.getHistory(page, size, path),
    enabled: options?.enabled ?? true,
  });

export const useCommit = (commitId: string | null | undefined) =>
  useQuery({
    queryKey: [FUNCTION_APP_QUERY_KEY, "commit", commitId],
    queryFn: () => functionAppService.getCommit(commitId as string),
    enabled: !!commitId,
    staleTime: Infinity,
  });

/** After any change: the working copy, the uncommitted diff and the cached working-copy files are stale. */
export const refreshWorkspace = (queryClient: QueryClient) =>
  Promise.all([
    queryClient.invalidateQueries({ queryKey: WORKSPACE_QUERY_KEY }),
    queryClient.invalidateQueries({ queryKey: [...DIFF_QUERY_KEY, "", ""] }),
    // Only files read without a hash: one with a hash in its key is fetched again when the workspace names a new hash.
    queryClient.invalidateQueries({ queryKey: FILE_QUERY_KEY, predicate: (q) => q.queryKey[3] === "wc" && !q.queryKey[4] }),
  ]);

/** Keeps the cached working copy's version in step after a change answered with the new one. */
const setVersion = (queryClient: QueryClient, version: number) =>
  queryClient.setQueryData<IWorkingCopy>(WORKSPACE_QUERY_KEY, (copy) => (copy ? { ...copy, version } : copy));

export const useSaveFile = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ path, content, expectedVersion }: { path: string; content: string; expectedVersion: number }) =>
      functionAppService.saveFile(path, content, expectedVersion),
    onSuccess: async (result, { path, content }) => {
      setVersion(queryClient, result.version);
      // The saved text under its new hash: the editor never sees the file as loading and it is not fetched again.
      queryClient.setQueryData([...FILE_QUERY_KEY, path, "wc", result.hash], { path, hash: result.hash, content });
      await refreshWorkspace(queryClient);
    },
  });
};

/** Saves several files one after another, each with the version the previous save answered. */
export const useSaveFiles = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async ({ files, expectedVersion }: { files: { path: string; content: string }[]; expectedVersion: number }) => {
      let version = expectedVersion;
      for (const file of files) {
        version = (await functionAppService.saveFile(file.path, file.content, version)).version;
      }
      return version;
    },
    onSettled: () => refreshWorkspace(queryClient),
  });
};

export const useDeleteFiles = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async ({ paths, expectedVersion }: { paths: string[]; expectedVersion: number }) => {
      let version = expectedVersion;
      for (const path of paths) {
        version = (await functionAppService.deleteFile(path, version)).version;
      }
      return version;
    },
    onSettled: () => refreshWorkspace(queryClient),
  });
};

export const useDiscard = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => functionAppService.discard(),
    onSettled: () => refreshWorkspace(queryClient),
  });
};

export const useCommitChanges = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ message, expectedVersion }: { message: string; expectedVersion: number }) =>
      functionAppService.commit(message, expectedVersion),
    // A 409 with conflicts also changed the working copy (it holds the merge result now).
    onSettled: () =>
      Promise.all([refreshWorkspace(queryClient), queryClient.invalidateQueries({ queryKey: HISTORY_QUERY_KEY })]),
  });
};

/**
 * Puts some files back to the base commit: an added file is deleted, a changed or deleted one is restored from the
 * base. Each step sends the version the previous one answered.
 */
export const useDiscardFiles = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async ({ copy, paths }: { copy: IWorkingCopy; paths: string[] }) => {
      let version = copy.version;
      for (const path of paths) {
        const file = copy.files.find((item) => item.path === path);
        if (!file || (file.status === "unchanged" && !copy.conflicts.includes(path))) continue;
        version =
          file.status === "added" || !copy.baseCommitId
            ? (await functionAppService.deleteFile(path, version)).version
            : (await functionAppService.restore(copy.baseCommitId, path, version)).version;
      }
      return version;
    },
    onSettled: () => refreshWorkspace(queryClient),
  });
};

export const useRestore = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ commitId, path, expectedVersion }: { commitId: string; path: string | null; expectedVersion: number }) =>
      functionAppService.restore(commitId, path, expectedVersion),
    onSettled: () => refreshWorkspace(queryClient),
  });
};
