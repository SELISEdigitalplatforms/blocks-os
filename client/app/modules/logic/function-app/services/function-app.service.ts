import { api } from "@/lib/http-client";
import {
  FUNCTION_APP_ENDPOINTS as E,
  FUNCTION_CALL_PREFIX,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { withTenantKey } from "@/modules/logic/function-app/utils/tenant-key";
import { currentTenant, fnOpenStream, fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import {
  type IWorkspaceChangeOp,
  type IWorkspaceChangesResult,
} from "@/modules/logic/function-app/types/functions-editor.types";
import type {
  IAuditEvent,
  IBuildEntry,
  ICommitResult,
  IDeployEntry,
  IDeployRecord,
  IFnDeployList,
  IFunctionAppSettings,
  IMinutePoint,
  INpmPackageHit,
  INpmPackageVersions,
  IPage,
  IPodEvent,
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
  /** OS issues the tenant logins and writes the snapshot the pods start from; then the service is asked. */
  deploy = async (commitId: string): Promise<IDeployEntry> => {
    await this.http.post(E.PREPARE, {});
    const accepted = await fnRequest<{ deployId: string }>("/deploys", { method: "POST", body: { commitId } });
    return acceptedEntry(accepted.deployId, "deploy", commitId);
  };

  /** Newest first, as the service keeps them (`{ items, total }` mapped to the console's page). */
  getDeploys = async (page: number, size: number): Promise<IPage<IDeployEntry>> => {
    const list = await fnRequest<IFnDeployList>(`/deploys${query({ page, size })}`);
    return { items: (list?.items ?? []).map(deployEntryOf), totalCount: list?.total ?? 0 };
  };

  getDeploy = (deployId: string): Promise<IDeployRecord | null> => fnRequest(`/deploys/${encodeURIComponent(deployId)}`);

  rollback = async (): Promise<IDeployEntry> => {
    await this.http.post(E.PREPARE, {});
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

  getStats = (from: string, to: string, functionId?: string | null): Promise<IMinutePoint[]> =>
    this.http.get(`${E.MONITOR_STATS}${query({ from, to, functionId })}`);

  getPodEvents = (page: number, size: number): Promise<IPage<IPodEvent>> =>
    this.http.get(`${E.MONITOR_POD_EVENTS}${query({ page, size })}`);

  getBuilds = (page: number, size: number): Promise<IPage<IBuildEntry>> =>
    this.http.get(`${E.MONITOR_BUILDS}${query({ page, size })}`);

  /** One build (OS record) with its report, which OS does not store: read from the service's deploy record. */
  getBuild = async (buildId: string): Promise<IBuildEntry> => {
    const build = await this.http.get<IBuildEntry>(`${E.MONITOR_BUILDS}/${encodeURIComponent(buildId)}`);
    if (build.reportJson || !build.deployId) return build;
    try {
      const record = await this.getDeploy(build.deployId);
      return record?.report ? { ...build, reportJson: JSON.stringify(record.report) } : build;
    } catch {
      // The service keeps deploys for its own retention or cannot answer: the build is shown without its report.
      return build;
    }
  };

  getAudit = (page: number, size: number): Promise<IPage<IAuditEvent>> =>
    this.http.get(`${E.MONITOR_AUDIT}${query({ page, size })}`);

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
