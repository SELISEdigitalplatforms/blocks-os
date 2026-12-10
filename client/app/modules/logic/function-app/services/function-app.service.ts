import { api } from "@/lib/http-client";
import {
  FUNCTION_APP_ENDPOINTS as E,
  FUNCTION_CALL_PREFIX,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { withTenantKey } from "@/modules/logic/function-app/utils/tenant-key";
import { currentTenant, fnFetch, FnServiceError, fnOpenStream, fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import {
  type IWorkspaceChangeOp,
  type IWorkspaceChangesResult,
} from "@/modules/logic/function-app/types/functions-editor.types";
import type {
  IAuditEvent,
  ICommitResult,
  IDeployEntry,
  IDeployRecord,
  IFnAuditEvent,
  IFnDeployList,
  IFnPage,
  IFnPodEvent,
  IFunctionAppSettings,
  IMinutePoint,
  IPodDetail,
  IPodStats,
  IUptime,
  INpmPackageHit,
  INpmPackageVersions,
  IPage,
  IPodEvent,
  IRecordLivePayload,
  IFunctionRunDetail,
  IFunctionRunFilters,
  IFunctionRunList,
  IRunLogTail,
  ITenantLive,
  ITenantStatus,
  IUpdateSettingsPayload,
  IWorkingCopy,
  IWorkspaceCommit,
  IWorkspaceDiffEntry,
  IWorkspaceFileContent,
  IWorkspaceSaveResult,
} from "@/modules/logic/function-app/types/function-app.types";

const query = (params: Record<string, string | number | null | undefined>) => {
  const search = new URLSearchParams();
  Object.entries(params).forEach(([key, value]) => {
    if (value !== null && value !== undefined && value !== "") search.set(key, String(value));
  });
  const text = search.toString();
  return text ? `?${text}` : "";
};

const sameOrigin = () => {
  const origin = globalThis.location?.origin;
  return origin && origin !== "null" ? origin : "";
};

/** One call of a deployed function, as the Playground and the Test panel show it. */
export interface IFunctionCallRequest {
  method: string;
  /** Path after `/api/fn`, with its query string. */
  path: string;
  tenantKey: string;
  body?: string;
  headers?: Record<string, string>;
  signal?: AbortSignal;
}

export interface IFunctionCallResult {
  status: number;
  statusText: string;
  durationMs: number;
  bytes: number;
  body: string;
  headers: Record<string, string>;
  requestId: string | null;
}

export class FunctionAppService {
  private readonly http = api.logic;

  // Workspace
  getWorkspace = (): Promise<IWorkingCopy> => this.http.get(E.WORKSPACE);

  getFile = (path: string, commitId?: string | null): Promise<IWorkspaceFileContent> =>
    this.http.get(`${E.WORKSPACE_FILE}${query({ path, commitId })}`);

  saveFile = (path: string, content: string, expectedVersion: number): Promise<IWorkspaceSaveResult> =>
    this.http.put(E.WORKSPACE_FILE, { path, content, expectedVersion });

  deleteFile = (path: string, expectedVersion: number): Promise<{ version: number }> =>
    this.http.delete(`${E.WORKSPACE_FILE}${query({ path, expectedVersion })}`);

  discard = (): Promise<void> => this.http.post(E.WORKSPACE_DISCARD, {});

  /** No ids: base commit vs the working copy. Ids: one commit against another (`from` empty = nothing). */
  getDiff = (from?: string | null, to?: string | null): Promise<IWorkspaceDiffEntry[]> =>
    this.http.get(`${E.WORKSPACE_DIFF}${query({ from, to })}`);

  /** 409 carries the conflicts (`ICommitResult` in `errors`) or a stale version (`{ code, message }`). */
  commit = (message: string, expectedVersion: number): Promise<ICommitResult> =>
    this.http.post(E.WORKSPACE_COMMIT, { message, expectedVersion });

  getHistory = (page: number, size: number, path?: string | null): Promise<IPage<IWorkspaceCommit>> =>
    this.http.get(`${E.WORKSPACE_HISTORY}${query({ page, size, path })}`);

  getCommit = (commitId: string): Promise<IWorkspaceCommit> =>
    this.http.get(`${E.WORKSPACE_COMMITS}/${encodeURIComponent(commitId)}`);

  restore = (commitId: string, path: string | null, expectedVersion: number): Promise<{ version: number }> =>
    this.http.post(E.WORKSPACE_RESTORE, { commitId, path, expectedVersion });

  // Deploy and control: the blocks-functions user API, called from here (OS BE never calls it). Long operations answer
  // 202 at once; their progress comes from the deploy's event stream.
  deploy = async (commitId: string): Promise<IDeployEntry> => {
    const accepted = await fnRequest<{ deployId: string }>("/deploys", { method: "POST", body: { commitId } });
    return acceptedEntry(accepted.deployId, "deploy", commitId);
  };

  /** Newest first, as the service keeps them (`{ items, total }` mapped to the console's page). */
  getDeploys = async (page: number, size: number): Promise<IPage<IDeployEntry>> => {
    const list = await fnRequest<IFnDeployList>(`/deploys${query({ page, size })}`);
    return { items: (list?.items ?? []).map(deployEntryOf), totalCount: list?.total ?? 0 };
  };

  getDeploy = (deployId: string): Promise<IDeployRecord | null> => fnRequest(`/deploys/${encodeURIComponent(deployId)}`);

  /** The package-lock.json of a deploy's build, as text exactly as the service stored it; null when it has none (404). */
  getDeployLockfile = async (deployId: string): Promise<string | null> => {
    try {
      const response = await fnFetch(`/deploys/${encodeURIComponent(deployId)}/lockfile`);
      const text = await response.text();
      return text.trim() ? text : null;
    } catch (error) {
      if (error instanceof FnServiceError && error.status === 404) return null;
      throw error;
    }
  };

  /** OS records what a deploy or rollback that succeeded made live (OS BE never asks the service). */
  recordLive = (payload: IRecordLivePayload): Promise<IFunctionAppSettings> => this.http.post(E.LIVE, payload);

  rollback = async (): Promise<IDeployEntry> => {
    const accepted = await fnRequest<{ deployId: string }>("/rollback", { method: "POST" });
    return acceptedEntry(accepted.deployId, "rollback", null);
  };

  pause = (): Promise<void> => fnRequest("/pause", { method: "POST" });

  resume = (): Promise<void> => fnRequest("/resume", { method: "POST" });

  getStatus = (): Promise<ITenantStatus | null> => fnRequest("/status");

  getLive = (): Promise<ITenantLive | null> => fnRequest("/live");

  getRunTail = (requestId: string, after = 0): Promise<IRunLogTail | null> =>
    fnRequest(`/runs/${encodeURIComponent(requestId)}/logs${query({ after })}`);

  /** A Server-Sent Events stream of the service; `lastEventId` resumes after that event. */
  openStream = (path: string, signal: AbortSignal, lastEventId?: string | null): Promise<ReadableStream<Uint8Array>> =>
    fnOpenStream(path, signal, lastEventId);

  deployEventsPath = (deployId: string) => `/deploys/${encodeURIComponent(deployId)}/events`;

  liveStreamPath = () => "/live/stream";

  /** The live log stream of one function; the service ends it after a few minutes, the caller opens it again. */
  openFunctionLogs = (functionId: string, signal: AbortSignal): Promise<ReadableStream<Uint8Array>> =>
    fnOpenStream(`/functions/${encodeURIComponent(functionId)}/logs/stream`, signal);

  // Settings
  getSettings = (): Promise<IFunctionAppSettings> => this.http.get(E.SETTINGS);

  updateSettings = (payload: IUpdateSettingsPayload): Promise<IFunctionAppSettings> =>
    this.http.put(E.SETTINGS, payload);

  // Monitor
  /** Run history from the Function BE (`FunctionRuns`), newest first; `before` pages backwards. */
  getRuns = (filters: IFunctionRunFilters): Promise<IFunctionRunList> => fnRequest(`/runs${query({ ...filters })}`);

  getRun = (requestId: string): Promise<IFunctionRunDetail> => fnRequest(`/runs/${encodeURIComponent(requestId)}`);

  /** Minute stats of the project (or one function) from the Function BE; the range is at most 7 days. */
  getStats = async (from: string, to: string, functionId?: string | null): Promise<IMinutePoint[]> => {
    const answer = await fnRequest<{ items?: IMinutePoint[] } | null>(`/stats${query({ from, to, functionId })}`);
    return answer?.items ?? [];
  };

  /** CPU, memory and readiness per pod for the last `minutes` (1..10080), with the plan limits. */
  getPodStats = (minutes: number): Promise<IPodStats | null> => fnRequest(`/pod-stats${query({ minutes })}`);

  /** Share of time the app was up over the last `minutes`; sleeping and paused time is not counted. */
  getUptime = (minutes: number): Promise<IUptime | null> => fnRequest(`/uptime${query({ minutes })}`);

  /** One pod: status, last exit, events and (when allowed) the crash log. */
  getPod = (name: string): Promise<IPodDetail | null> => fnRequest(`/pods/${encodeURIComponent(name)}`);

  /** Pod events (restarts, OOM kills, scaling) from the Function BE, newest first. */
  getPodEvents = async (page: number, size: number): Promise<IPage<IPodEvent>> => {
    const answer = await fnRequest<IFnPage<IFnPodEvent> | null>(`/pod-events${query({ page, size })}`);
    return { items: (answer?.items ?? []).map(podEventOf), totalCount: answer?.total ?? 0 };
  };

  /**
   * The newest audit entries of both owners, newest first: OS (settings, config, plan, lockfile, live commit) and the
   * Function BE (deploys, pauses, scans). One side that cannot answer leaves its entries out; both failing is an error.
   */
  getAudit = async (page: number, size: number): Promise<IPage<IAuditEvent>> => {
    const [os, service] = await Promise.allSettled([
      this.http.get<IPage<IAuditEvent>>(`${E.MONITOR_AUDIT}${query({ page, size })}`),
      fnRequest<IFnPage<IFnAuditEvent> | null>(`/audit${query({ page, size })}`),
    ]);
    return mergeAudit(os, service, size);
  };

  // Packages
  searchPackages = (q: string, size = 20): Promise<INpmPackageHit[]> =>
    this.http.get(`${E.PACKAGES_SEARCH}${query({ q, size })}`);

  getPackageVersions = (name: string): Promise<INpmPackageVersions> =>
    this.http.get(`${E.PACKAGES_VERSIONS}${query({ name })}`);

  /**
   * Calls a deployed function through the cluster Gateway on the console's own host (`/api/fn` + `x-blocks-key` =
   * the tenant). Every answer is a result, errors included: the screen shows the status the caller would get.
   */
  callFunction = async (request: IFunctionCallRequest): Promise<IFunctionCallResult> => {
    const headers = withTenantKey(request.headers ?? {}, request.tenantKey);
    const hasBody = request.body !== undefined && request.body !== "" && !["GET", "HEAD"].includes(request.method);
    if (hasBody && !Object.keys(headers).some((name) => name.toLowerCase() === "content-type")) {
      headers["Content-Type"] = "application/json";
    }
    const started = performance.now();
    const response = await fetch(`${sameOrigin()}${FUNCTION_CALL_PREFIX}${request.path}`, {
      method: request.method,
      headers,
      body: hasBody ? request.body : undefined,
      signal: request.signal,
    });
    const body = await response.text();
    const answerHeaders: Record<string, string> = {};
    response.headers.forEach((value, name) => {
      answerHeaders[name] = value;
    });
    return {
      status: response.status,
      statusText: response.statusText,
      durationMs: Math.round(performance.now() - started),
      bytes: new TextEncoder().encode(body).length,
      body,
      headers: answerHeaders,
      requestId: response.headers.get("x-request-id"),
    };
  };

  // Functions editor: batch of workspace changes
  /** All changes in one step (one version, one answer); a stale `expectedVersion` answers 409. */
  applyChanges = (ops: IWorkspaceChangeOp[], expectedVersion: number): Promise<IWorkspaceChangesResult> =>
    this.http.post(`${E.WORKSPACE}/changes`, { expectedVersion, ops });

  // Settings editor: set / not set of config names and secrets (never values), one config value
  getConfigStatus = (names: readonly string[], secrets: readonly string[]): Promise<IConfigStatus> =>
    this.http.get(`/functionapp/config-status${query({ names: names.join(","), secrets: secrets.join(",") })}`);

  setConfigValue = (key: string, value: string): Promise<IFunctionAppSettings> =>
    this.http.put(`${E.SETTINGS}/config/${encodeURIComponent(key)}`, { value });
}

/** Why a secret is or is not readable by functions: no vault secret, not on the tenant allow list, or two with one name. */
export type SecretReason = "ok" | "missing" | "notAllowed" | "duplicate";

/** `config-status` answer: name → whether it has a value (secrets also say why not). */
export interface IConfigStatus {
  config: Record<string, { set: boolean }>;
  secrets: Record<string, { set: boolean; reason?: SecretReason | null }>;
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
});

export const functionAppService = new FunctionAppService();
