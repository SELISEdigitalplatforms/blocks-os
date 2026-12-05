import { api, getRuntimeEnv } from "@/lib/http-client";
import {
  FUNCTION_APP_ENDPOINTS as E,
  FUNCTION_CALL_PREFIX,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { withTenantKey } from "@/modules/logic/function-app/utils/tenant-key";
import {
  MONITOR_LOGS_PATH,
  type ILogFilters,
  type IRunFilters,
  type IWorkspaceChangeOp,
  type IWorkspaceChangesResult,
} from "@/modules/logic/function-app/types/functions-editor.types";
import type {
  IAuditEvent,
  IBuildEntry,
  ICommitResult,
  IDeployEntry,
  IDeployRecord,
  IFunctionAppSettings,
  IMigrationReport,
  IMinutePoint,
  INpmPackageHit,
  INpmPackageVersions,
  IPage,
  IPodEvent,
  IRunDetail,
  IRunLogLine,
  IRunLogTail,
  IRunRecord,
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

  // Deploy and control
  deploy = (commitId: string): Promise<IDeployEntry> => this.http.post(E.DEPLOYS, { commitId });

  getDeploys = (page: number, size: number): Promise<IPage<IDeployEntry>> =>
    this.http.get(`${E.DEPLOYS}${query({ page, size })}`);

  getDeploy = (deployId: string): Promise<IDeployRecord | null> =>
    this.http.get(`${E.DEPLOYS}/${encodeURIComponent(deployId)}`);

  rollback = (): Promise<IDeployEntry> => this.http.post(E.ROLLBACK, {});

  pause = (): Promise<void> => this.http.post(E.PAUSE, {});

  resume = (): Promise<void> => this.http.post(E.RESUME, {});

  getStatus = (): Promise<ITenantStatus | null> => this.http.get(E.STATUS);

  getLive = (): Promise<ITenantLive | null> => this.http.get(E.LIVE);

  getRunTail = (requestId: string, after = 0): Promise<IRunLogTail | null> =>
    this.http.get(`${E.RUNS}/${encodeURIComponent(requestId)}/tail${query({ after })}`);

  /**
   * A GET Server-Sent Events stream (deploy events, live view). The shared client streams only with POST, so this is
   * a plain fetch with the console's cookie session and `x-blocks-key`, like every other call of the client.
   */
  openStream = async (path: string, signal: AbortSignal): Promise<ReadableStream<Uint8Array>> => {
    const headers: Record<string, string> = { Accept: "text/event-stream" };
    const key = getRuntimeEnv("BLOCKS_X_BLOCKS_KEY");
    if (key) headers["X-Blocks-Key"] = key;
    const response = await fetch(`${sameOrigin()}/api/logic${path}`, { headers, credentials: "include", signal });
    if (!response.ok || !response.body) throw new Error(`stream ${response.status}`);
    return response.body;
  };

  deployEventsPath = (deployId: string) => `${E.DEPLOYS}/${encodeURIComponent(deployId)}/events`;

  liveStreamPath = () => E.LIVE_STREAM;

  /** The live log stream of one function; the service ends it after a few minutes, the caller opens it again. */
  openFunctionLogs = (functionId: string, signal: AbortSignal): Promise<ReadableStream<Uint8Array>> =>
    this.openStream(`${E.FUNCTIONS}/${encodeURIComponent(functionId)}${E.FUNCTION_LOGS_STREAM_SUFFIX}`, signal);

  // Settings
  getSettings = (): Promise<IFunctionAppSettings> => this.http.get(E.SETTINGS);

  updateSettings = (payload: IUpdateSettingsPayload): Promise<IFunctionAppSettings> =>
    this.http.put(E.SETTINGS, payload);

  migrate = (dryRun: boolean, switchRuntime = false): Promise<IMigrationReport> =>
    this.http.post(E.SETTINGS_MIGRATE, { dryRun, switchRuntime });

  // Monitor
  getRuns = (functionId: string | null, page: number, size: number): Promise<IPage<IRunRecord>> =>
    this.http.get(`${E.MONITOR_RUNS}${query({ functionId, page, size })}`);

  getRun = (requestId: string): Promise<IRunDetail> =>
    this.http.get(`${E.MONITOR_RUNS}/${encodeURIComponent(requestId)}`);

  getStats = (from: string, to: string, functionId?: string | null): Promise<IMinutePoint[]> =>
    this.http.get(`${E.MONITOR_STATS}${query({ from, to, functionId })}`);

  getPodEvents = (page: number, size: number): Promise<IPage<IPodEvent>> =>
    this.http.get(`${E.MONITOR_POD_EVENTS}${query({ page, size })}`);

  getBuilds = (page: number, size: number): Promise<IPage<IBuildEntry>> =>
    this.http.get(`${E.MONITOR_BUILDS}${query({ page, size })}`);

  getBuild = (buildId: string): Promise<IBuildEntry> => this.http.get(`${E.MONITOR_BUILDS}/${encodeURIComponent(buildId)}`);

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

  // Functions editor: filtered runs, log lines, batch of workspace changes
  getRunsFiltered = (filters: IRunFilters, page: number, size: number): Promise<IPage<IRunRecord>> =>
    this.http.get(`${E.MONITOR_RUNS}${query({ ...filters, page, size })}`);

  getLogs = (filters: ILogFilters, page: number, size: number): Promise<IPage<IRunLogLine>> =>
    this.http.get(`${MONITOR_LOGS_PATH}${query({ ...filters, page, size })}`);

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

export const functionAppService = new FunctionAppService();
