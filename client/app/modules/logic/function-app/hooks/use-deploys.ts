import { queryOptions, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { SETTINGS_QUERY_KEY } from "@/modules/logic/function-app/hooks/use-function-app-settings";

export const DEPLOYS_QUERY_KEY = [FUNCTION_APP_QUERY_KEY, "deploys"];
const STATUS_QUERY_KEY = [FUNCTION_APP_QUERY_KEY, "status"];

export const deploysQueryOptions = (size = 10) =>
  queryOptions({
    queryKey: [...DEPLOYS_QUERY_KEY, size],
    queryFn: () => functionAppService.getDeploys(0, size),
    staleTime: 10_000,
    // While a deploy runs, the list is read again so "Deploying…" ends when it does.
    refetchInterval: (query) =>
      query.state.data?.items.some((item) => item.status === "queued" || item.status === "running") ? 5_000 : false,
  });

/** The newest deploys and rollbacks (OS records). */
export const useDeploys = (size = 10) => useQuery(deploysQueryOptions(size));

/** The last deploy that made something live, for "deployed 2 h ago". */
export const useLastLiveDeploy = () => {
  const { data } = useDeploys();
  return data?.items.find((item) => item.status === "succeeded") ?? null;
};

/** A page of deploys (OS records). */
export const useDeployPage = (page: number, size: number) =>
  useQuery({
    queryKey: [...DEPLOYS_QUERY_KEY, "page", page, size],
    queryFn: () => functionAppService.getDeploys(page, size),
    refetchInterval: (query) =>
      query.state.data?.items.some((item) => item.status === "queued" || item.status === "running") ? 5_000 : false,
  });

/** Builds (without log and SBOM), to show the failed step of each deploy. */
export const useBuilds = (size = 50) =>
  useQuery({
    queryKey: [...DEPLOYS_QUERY_KEY, "builds", size],
    queryFn: () => functionAppService.getBuilds(0, size),
    staleTime: 10_000,
  });

/** One build with its log and SBOM; a build older than 14 days is gone (404). */
export const useBuild = (buildId: string | null | undefined) =>
  useQuery({
    queryKey: [...DEPLOYS_QUERY_KEY, "build", buildId],
    queryFn: () => functionAppService.getBuild(buildId as string),
    enabled: !!buildId,
    retry: false,
  });

export const useDeployRecord = (deployId: string | null | undefined) =>
  useQuery({
    queryKey: [...DEPLOYS_QUERY_KEY, "record", deployId],
    queryFn: () => functionAppService.getDeploy(deployId as string),
    enabled: !!deployId,
    retry: false,
  });

/** The tenant app's state on the cluster (running, sleeping, paused …). */
export const useTenantStatus = (options?: { refetchInterval?: number | false }) =>
  useQuery({
    queryKey: STATUS_QUERY_KEY,
    queryFn: () => functionAppService.getStatus(),
    refetchInterval: options?.refetchInterval ?? false,
    retry: false,
  });

const invalidateAll = (queryClient: ReturnType<typeof useQueryClient>) =>
  Promise.all([
    queryClient.invalidateQueries({ queryKey: DEPLOYS_QUERY_KEY }),
    queryClient.invalidateQueries({ queryKey: SETTINGS_QUERY_KEY }),
    queryClient.invalidateQueries({ queryKey: STATUS_QUERY_KEY }),
  ]);

export const useStartDeploy = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (commitId: string) => functionAppService.deploy(commitId),
    onSettled: () => queryClient.invalidateQueries({ queryKey: DEPLOYS_QUERY_KEY }),
  });
};

export const useRollback = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => functionAppService.rollback(),
    onSettled: () => invalidateAll(queryClient),
  });
};

export const usePauseResume = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (pause: boolean) => (pause ? functionAppService.pause() : functionAppService.resume()),
    onSettled: () => invalidateAll(queryClient),
  });
};

/** After a deploy finished: live commit, deploy list and status changed. */
export const useRefreshAfterDeploy = () => {
  const queryClient = useQueryClient();
  return () => invalidateAll(queryClient);
};
