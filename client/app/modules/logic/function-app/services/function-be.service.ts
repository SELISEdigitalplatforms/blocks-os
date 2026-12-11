import { FN_SERVICE_PATHS as P } from "@/modules/logic/function-app/constants/function-app.constant";
import { currentTenant, fnFetch, FnServiceError, fnOpenStream, fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { query } from "@/modules/logic/function-app/utils/query";
import type {
  IAuditEvent,
  IDeployEntry,
  IDeployRecord,
  IFnAuditEvent,
  IFnDeployList,
  IFnPage,
  IFnPodEvent,
  IFunctionRunDetail,
  IFunctionRunFilters,
  IFunctionRunList,
  IMinutePoint,
  IPage,
  IPodDetail,
  IPodEvent,
  IPodStats,
  IRunDailyStats,
  IRunLogTail,
  ITenantLive,
  ITenantStatus,
  IUptime,
} from "@/modules/logic/function-app/types/function-app.types";
import type { IStatsSummary } from "@/modules/logic/function-app/types/dashboard.types";

/**
 * Calls of the blocks-functions user API (`fnRequest`), made from the console (OS BE never calls it): deploy and
 * control, status and live data, runs, stats, pods and the service audit. Long operations answer 202 at once; their
 * progress comes from the deploy's event stream.
 */
export class FunctionBeService {
  // Deploy and control
  deploy = async (commitId: string): Promise<IDeployEntry> => {
    const accepted = await fnRequest<{ deployId: string }>(P.DEPLOYS, { method: "POST", body: { commitId } });
    return acceptedEntry(accepted.deployId, "deploy", commitId);
  };

  /** Newest first, as the service keeps them (`{ items, total }` mapped to the console's page). */
  getDeploys = async (page: number, size: number): Promise<IPage<IDeployEntry>> => {
    const list = await fnRequest<IFnDeployList>(`${P.DEPLOYS}${query({ page, size })}`);
    return { items: (list?.items ?? []).map(deployEntryOf), totalCount: list?.total ?? 0 };
  };

  getDeploy = (deployId: string): Promise<IDeployRecord | null> => fnRequest(P.DEPLOY(deployId));

  /** The package-lock.json of a deploy's build, as text exactly as the service stored it; null when it has none (404). */
  getDeployLockfile = async (deployId: string): Promise<string | null> => {
    try {
      const response = await fnFetch(P.DEPLOY_LOCKFILE(deployId));
      const text = await response.text();
      return text.trim() ? text : null;
    } catch (error) {
      // 404: this deploy has no lockfile. 410: it was removed (older than the last 10 deploys).
      if (error instanceof FnServiceError && (error.status === 404 || error.status === 410)) return null;
      throw error;
    }
  };

  /** Asks the service to cancel a deploy that waits for a build slot or builds (manage right); it ends within seconds. */
  cancelDeploy = async (deployId: string): Promise<void> => {
    await fnRequest(P.DEPLOY_CANCEL(deployId), { method: "POST" });
  };

  rollback = async (): Promise<IDeployEntry> => {
    const accepted = await fnRequest<{ deployId: string }>(P.ROLLBACK, { method: "POST" });
    return acceptedEntry(accepted.deployId, "rollback", null);
  };

  pause = (): Promise<void> => fnRequest(P.PAUSE, { method: "POST" });

  resume = (): Promise<void> => fnRequest(P.RESUME, { method: "POST" });

  // Status and live data
  getStatus = (): Promise<ITenantStatus | null> => fnRequest(P.STATUS);

  getLive = (): Promise<ITenantLive | null> => fnRequest(P.LIVE);

  getRunTail = (requestId: string, after = 0): Promise<IRunLogTail | null> => fnRequest(`${P.RUN_LOGS(requestId)}${query({ after })}`);

  /** A Server-Sent Events stream of the service; `lastEventId` resumes after that event. */
  openStream = (path: string, signal: AbortSignal, lastEventId?: string | null): Promise<ReadableStream<Uint8Array>> =>
    fnOpenStream(path, signal, lastEventId);

  deployEventsPath = (deployId: string) => P.DEPLOY_EVENTS(deployId);

  liveStreamPath = () => P.LIVE_STREAM;

  /** The live log stream of one function; the service ends it after a few minutes, the caller opens it again. */
  openFunctionLogs = (functionId: string, signal: AbortSignal): Promise<ReadableStream<Uint8Array>> =>
    fnOpenStream(P.FUNCTION_LOG_STREAM(functionId), signal);

  // Monitor
  /** Run history (`FunctionRuns`), newest first; `before` pages backwards. */
  getRuns = (filters: IFunctionRunFilters): Promise<IFunctionRunList> => fnRequest(`${P.RUNS}${query({ ...filters })}`);

  getRun = (requestId: string): Promise<IFunctionRunDetail> => fnRequest(P.RUN(requestId));

  /** Minute stats of the project (or one function); the range is at most 7 days. */
  getStats = async (from: string, to: string, functionId?: string | null): Promise<IMinutePoint[]> => {
    const answer = await fnRequest<{ items?: IMinutePoint[] } | null>(`${P.STATS}${query({ from, to, functionId })}`);
    return answer?.items ?? [];
  };

  /** Daily run summary (one item per function per UTC day, newest first); `from` and `to` are UTC days (`YYYY-MM-DD`). */
  getDailyStats = async (from: string, to: string, functionId?: string | null): Promise<IRunDailyStats> => {
    const answer = await fnRequest<IRunDailyStats | null>(`${P.STATS_DAILY}${query({ from, to, functionId })}`);
    return { runsRetentionDays: answer?.runsRetentionDays ?? 0, items: answer?.items ?? [] };
  };

  /** Totals of [from, to) for the project and each function that ran (at most 7 days; p50/p95 of the whole range). */
  getStatsSummary = (from: string, to: string): Promise<IStatsSummary | null> => fnRequest(`${P.STATS_SUMMARY}${query({ from, to })}`);

  /** CPU, memory and readiness per pod for the last `minutes` (1..10080), with the plan limits. */
  getPodStats = (minutes: number): Promise<IPodStats | null> => fnRequest(`${P.POD_STATS}${query({ minutes })}`);

  /** Share of time the app was up over the last `minutes`; sleeping and paused time is not counted. */
  getUptime = (minutes: number): Promise<IUptime | null> => fnRequest(`${P.UPTIME}${query({ minutes })}`);

  /** One pod: status, last exit, events and (when allowed) the crash log. */
  getPod = (name: string): Promise<IPodDetail | null> => fnRequest(P.POD(name));

  /** Pod events (restarts, OOM kills, scaling), newest first. */
  getPodEvents = async (page: number, size: number): Promise<IPage<IPodEvent>> => {
    const answer = await fnRequest<IFnPage<IFnPodEvent> | null>(`${P.POD_EVENTS}${query({ page, size })}`);
    return { items: (answer?.items ?? []).map(podEventOf), totalCount: answer?.total ?? 0 };
  };

  /**
   * The newest audit entries of both owners, newest first: OS (settings, config, plan, lockfile, live commit) and the
   * Function BE (deploys, pauses, scans). One side that cannot answer leaves its entries out; both failing is an error.
   */
  getAudit = async (page: number, size: number): Promise<IPage<IAuditEvent>> => {
    const [os, service] = await Promise.allSettled([
      functionAppService.getOsAudit(page, size),
      fnRequest<IFnPage<IFnAuditEvent> | null>(`${P.AUDIT}${query({ page, size })}`),
    ]);
    return mergeAudit(os, service, size);
  };
}

/** A pod event of the service as the console shows it. */
const podEventOf = (event: IFnPodEvent): IPodEvent => ({
  id: event.eventId,
  kind: event.kind,
  pod: event.pod ?? null,
  reason: event.reason,
  message: event.message,
  count: event.count,
  at: event.at,
  ...(event.normal ? { normal: true } : {}),
});

/** An audit entry of the service as the console shows it (detail values as text). */
const auditEventOf = (event: IFnAuditEvent): IAuditEvent => ({
  id: event.eventId,
  type: event.type,
  at: event.at,
  actor: event.actor ?? null,
  deployId: event.deployId ?? null,
  source: "service",
  details: Object.fromEntries(Object.entries(event.details ?? {}).map(([key, value]) => [key, String(value)])),
});

/** Both audit sides, newest first, at most `size`; one failed side is left out, both failed throws the OS error. */
export const mergeAudit = (
  os: PromiseSettledResult<IPage<IAuditEvent>>,
  service: PromiseSettledResult<IFnPage<IFnAuditEvent> | null>,
  size: number,
): IPage<IAuditEvent> => {
  if (os.status === "rejected" && service.status === "rejected") throw os.reason;
  const osPage = os.status === "fulfilled" ? os.value : { items: [], totalCount: 0 };
  const servicePage = service.status === "fulfilled" ? service.value : null;
  const items = [...osPage.items, ...(servicePage?.items ?? []).map(auditEventOf)].sort((a, b) => b.at.localeCompare(a.at)).slice(0, size);
  return { items, totalCount: osPage.totalCount + (servicePage?.total ?? 0) };
};

/** A deploy the service just accepted, until the list shows it. */
const acceptedEntry = (deployId: string, kind: "deploy" | "rollback", commitId: string | null): IDeployEntry => ({
  deployId,
  tenantId: currentTenant(),
  kind,
  commitId,
  buildId: null,
  requestedBy: null,
  requestedAt: new Date().toISOString(),
  status: "queued",
  stage: "queued",
  errorCode: null,
  finishedAt: null,
});

/** A deploy of the service's list as the console shows it. */
export const deployEntryOf = (item: IFnDeployList["items"][number]): IDeployEntry => ({
  deployId: item.deployId,
  tenantId: currentTenant(),
  kind: item.kind,
  commitId: item.commitId ?? null,
  buildId: item.buildId ?? null,
  requestedBy: item.requestedBy ?? null,
  requestedAt: item.createdAt,
  status: item.status,
  stage: item.stage,
  errorCode: item.errorCode ?? null,
  finishedAt: item.stage === "done" ? item.updatedAt : null,
  nodeVersion: item.nodeVersion ?? null,
  trimmed: item.trimmed ?? false,
  canRollback: item.canRollback ?? true,
  queuePosition: item.queuePosition ?? null,
});

export const functionBeService = new FunctionBeService();
