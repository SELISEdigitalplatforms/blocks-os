/**
 * Shapes of the Tenant Function App API (`/api/logic/functionapp/...`, see docs/function-app.md). Deploy, status and
 * live answers are relayed from the blocks-functions service unchanged (its `service-api.ts` contract).
 */

export type WorkspaceFileStatus = "unchanged" | "added" | "modified" | "deleted";

export interface IWorkspaceFile {
  path: string;
  hash: string;
  size: number;
  status: WorkspaceFileStatus;
}

/** The user's working copy. `behind`: someone committed after the base; the next commit merges. */
export interface IWorkingCopy {
  baseCommitId: string | null;
  headCommitId: string | null;
  version: number;
  behind: boolean;
  files: IWorkspaceFile[];
  conflicts: string[];
}

export interface IWorkspaceFileContent {
  path: string;
  hash: string;
  content: string;
}

/** A finding of the on-save check (shown, never blocks the save; the build blocks). */
export interface ICheckFinding {
  code: string;
  where: string;
  message: string;
  fix: string;
}

export interface IWorkspaceSaveResult {
  version: number;
  hash: string;
  findings: ICheckFinding[];
}

export interface IWorkspaceDiffEntry {
  path: string;
  status: WorkspaceFileStatus;
  oldContent: string | null;
  newContent: string | null;
}

export interface IWorkspaceCommit {
  id: string;
  parentId: string | null;
  mergeBaseId: string | null;
  authorId: string;
  authorEmail: string | null;
  message: string;
  createdAt: string;
  fileCount: number;
}

export interface IPage<T> {
  items: T[];
  totalCount: number;
}

export interface IFunctionAppSettings {
  tenantId: string;
  version: number;
  /** ctx.config of the project (names and values; secrets are never here). */
  config: Record<string, string>;
  secretNames: string[];
  pausedFunctions: string[];
  /** WebSocket connections of the functions are allowed (off: refused, open ones closed). */
  webSocketsEnabled: boolean;
  /** Workflow function steps may call the functions (off: the step fails without a call). */
  workflowStepEnabled: boolean;
  deployedCommitId: string | null;
  previousCommitId: string | null;
  /** The last deploy whose result the console recorded (`POST functionapp/live`); null before the first. */
  liveDeployId?: string | null;
}

export interface IUpdateSettingsPayload {
  config?: Record<string, string>;
  secretNames?: string[];
  pausedFunctions?: string[];
  /** Left out = unchanged. */
  webSocketsEnabled?: boolean;
  workflowStepEnabled?: boolean;
  /** The settings version the change was based on: a newer stored version answers 409 FN_CONFLICT (nothing written). */
  expectedVersion?: number;
}

/** A deploy or rollback OS asked the service for (OS record). */
export interface IDeployEntry {
  deployId: string;
  tenantId: string;
  kind: "deploy" | "rollback";
  commitId: string | null;
  buildId: string | null;
  requestedBy: string | null;
  requestedAt: string;
  status: string;
  stage: string;
  errorCode: string | null;
  finishedAt: string | null;
  /** Node.js version of the build, e.g. "26.1.0"; none for older deploys. A rollback holds the version it returned to. */
  nodeVersion?: string | null;
  /** The service removed the report (older than the last 10 deploys): only this summary is left. */
  trimmed?: boolean;
  /** The service says this version can be rolled back to (absent on an older service). */
  canRollback?: boolean;
  /** While it waits for a build slot: its place in line, 1 = next. */
  queuePosition?: number | null;
}

/** `GET .../deploys` of the Function BE. */
export interface IFnDeployList {
  total: number;
  items: {
    deployId: string;
    kind: "deploy" | "rollback";
    buildId?: string;
    commitId?: string;
    requestedBy?: string;
    nodeVersion?: string;
    status: string;
    stage: string;
    createdAt: string;
    updatedAt: string;
    errorCode?: string;
    trimmed?: boolean;
    canRollback?: boolean;
    queuePosition?: number;
  }[];
}

export type BuildStage = "validate" | "hash" | "sast" | "packages" | "typecheck" | "lint" | "bundle" | "sca" | "start" | "image";

export interface IBuildFinding {
  code: string;
  where: string;
  message: string;
  fix: string;
}

export interface IBuildReport {
  buildId: string;
  status: "succeeded" | "failed" | "skipped";
  stage: BuildStage;
  hash: string;
  durationsMs: Partial<Record<BuildStage, number>>;
  errors: IBuildFinding[];
  warnings: IBuildFinding[];
}

/** `cancelled`: a user stopped it while it waited or built. `superseded` only on old records. */
export type DeployStatusValue = "queued" | "running" | "succeeded" | "failed" | "superseded" | "cancelled";
export type DeployStageValue = "queued" | "building" | "rolling-out" | "pruning" | "done";

export interface IDeployProblem {
  code: string;
  message: string;
  fix: string;
}

/** The service's deploy record: `GET deploys/{id}` and each `stage` SSE event. */
export interface IDeployRecord {
  deployId: string;
  tenantId: string;
  kind: "deploy" | "rollback";
  buildId?: string;
  commitId?: string;
  status: DeployStatusValue;
  stage: DeployStageValue;
  createdAt: string;
  updatedAt: string;
  report?: IBuildReport;
  rollout?: { result: "succeeded" | "rolled-back" | "failed"; reason?: string };
  error?: IDeployProblem;
  warnings: IDeployProblem[];
  /** Who asked (user id); absent on older deploys. */
  requestedBy?: string;
  /** While it waits for a build slot (all of the platform busy): its place in line, 1 = next. */
  queuePosition?: number;
  /** Who cancelled it (user id). */
  cancelledBy?: string;
  /** Only the summary is kept (older than the last 10 deploys): no report, rollout or warnings. */
  trimmed?: boolean;
}

/** The deploy or rollback that runs for the project, sent with a 409 FN_DEPLOY_IN_PROGRESS. */
export interface IActiveDeploy {
  deployId: string;
  kind: "deploy" | "rollback";
  commitId?: string;
  status: DeployStatusValue;
  stage: DeployStageValue;
  queuePosition?: number;
  createdAt: string;
  requestedBy?: string;
}

export type TenantState = "running" | "sleeping" | "starting" | "paused" | "failed" | "none";

export interface ITenantPlan {
  plan: "free" | "subscribed";
  maxPods: number;
  size: { cpuRequest: string; cpuLimit: string; memoryRequest: string; memoryLimit: string };
}

export type PauseReason = "ipc_violation" | "fetch_blocked_repeat" | "monitor_forged";

/** Who paused the app and when; sent only while it is paused (older pauses have none). */
export interface ITenantPause {
  at?: string;
  by: "owner" | "platform";
  reason?: PauseReason;
}

export interface ITenantStatus {
  tenantId: string;
  state: TenantState;
  pods: { desired: number; ready: number };
  currentBuildId?: string;
  pause?: ITenantPause;
  plan: ITenantPlan;
  lastDeploy?: { deployId: string; status: DeployStatusValue };
  /** Whether the platform has a Blocks API for ctx.blocks (absent from an older service). */
  blocksApi?: boolean;
}

export interface ILivePod {
  /** Neutral instance id from the service (never the platform name); shown as "Instance N". */
  name: string;
  phase: string;
  ready: boolean;
  restarts: number;
  cpuMillis: number | null;
  memoryMi: number | null;
  startedAt?: string;
  /** Node.js version the pod runs, e.g. "26.14.0". */
  nodeVersion?: string;
}

export interface ILiveTraffic {
  requestsPerSecond: number;
  p50Ms: number;
  p95Ms: number;
  errorPercent: number;
  coldStarts: number;
  windowSeconds: number;
}

export interface ITenantLive {
  tenantId: string;
  at: string;
  state: TenantState;
  pods: ILivePod[];
  traffic: ILiveTraffic | null;
  backlog: number | null;
  lastDeploy?: { deployId: string; status: DeployStatusValue };
  currentBuildId?: string;
  pause?: ITenantPause;
}

export interface IRunRecord {
  id?: string;
  requestId: string;
  functionId: string;
  trigger: string;
  outcome: "ok" | "error" | string;
  httpStatus?: number | null;
  errorCode?: string | null;
  durationMs: number;
  coldStart: boolean;
  bytesIn: number;
  bytesOut: number;
  endedAt: string;
  podName: string;
}

/** One line of the live log stream of a function (`log` event); `id` is set by the client. */
export interface ILiveLogLine {
  id: number;
  requestId: string;
  functionId: string;
  level: "info" | "warn" | "error";
  message: string;
  data?: unknown;
  at: string;
  podName: string;
}

export interface IRunLogLine {
  requestId: string;
  functionId: string;
  level: "info" | "warn" | "error" | string;
  message: string;
  dataJson?: string | null;
  data?: unknown;
  at: string;
  seq: number;
  podName: string;
}

/** One error of a run: thrown, an unhandled rejection, or a failed platform call (`op`). */
export interface IFunctionRunError {
  code: string;
  message: string;
  stack?: string;
  op?: string;
}

/** One stored log line of a failed run. */
export interface IFunctionRunLog {
  at: string;
  level: "info" | "warn" | "error";
  message: string;
  data?: unknown;
}

/** One row of the run history (`FunctionRuns` of the Function BE). `kind: "error"` rows are errors that came after the run row. */
export interface IFunctionRun {
  kind: "run" | "error";
  at: string;
  functionId: string;
  requestId: string;
  trigger: string;
  status: "ok" | "error";
  httpStatus?: number;
  errorCode?: string;
  durationMs: number;
  coldStart: boolean;
  podName: string;
  caller?: string;
  traceId?: string;
  failedCalls?: number;
  hasErrorLog?: boolean;
  errors?: IFunctionRunError[];
  /** Stored only when the run had an error of any kind. */
  logs?: IFunctionRunLog[];
  /** Log lines that did not fit the per-run buffer. */
  logsDropped?: number;
  /** Background runs: the event the try belongs to (opens it in Events) and its try number (0 = first). */
  eventId?: string;
  attempt?: number;
}

/** Answer of the run list: newest first, no log lines. */
export interface IFunctionRunList {
  runs: Omit<IFunctionRun, "logs">[];
  /** Days the project keeps single runs (absent from an older service). */
  retentionDays?: number;
}

/** One function on one UTC day of the daily run summary (kept 365 days). */
export interface IRunDailyPoint {
  /** UTC day, `YYYY-MM-DD`. */
  day: string;
  functionId: string;
  calls: number;
  errors: number;
  avgMs: number;
  p95Ms: number;
  topErrors: { code: string; count: number }[];
  triggers: Record<string, number>;
}

/** Answer of the daily run summary: newest day first. */
export interface IRunDailyStats {
  /** Days the project keeps single runs; older days exist only in this summary. */
  runsRetentionDays: number;
  items: IRunDailyPoint[];
}

/** Answer of one run: its rows, oldest first. */
export interface IFunctionRunDetail {
  requestId: string;
  rows: IFunctionRun[];
}

/** Filters of the run list; `before` (ISO time) pages backwards. */
export interface IFunctionRunFilters {
  functionId?: string | null;
  status?: "ok" | "error";
  before?: string;
  limit?: number;
}

export interface IRunLogTail {
  requestId: string;
  run: IRunRecord | null;
  lines: IRunLogLine[];
  next: number;
}

export interface IMinutePoint {
  minute: string;
  count: number;
  errors: number;
  coldStarts: number;
  avgMs: number;
  maxMs: number;
  p50Ms: number;
  p95Ms: number;
  bytesIn: number;
  bytesOut: number;
  logsDropped: number;
}

/** One pod at one minute (or step) of the pod history. null = no metric for that minute. */
export interface IPodStatPoint {
  minute: string;
  pod: string;
  cpuMillis: number | null;
  memoryMi: number | null;
  /** 0..1: the share of the step the pod was ready. */
  ready: number;
  restarts: number;
}

export interface IPodStats {
  stepMinutes: number;
  points: IPodStatPoint[];
  limits: { cpuMillis: number | null; memoryMi: number | null };
}

export interface IUptimeBucket {
  minute: string;
  /** null = sleeping or paused: not counted. */
  upPercent: number | null;
  state: string;
}

export interface IUptime {
  stepMinutes: number;
  uptimePercent: number | null;
  upMinutes: number;
  countedMinutes: number;
  buckets: IUptimeBucket[];
}

export interface IPodDetail {
  name: string;
  phase: string;
  ready: boolean;
  restarts: number;
  startedAt?: string;
  nodeVersion?: string;
  lastTermination?: { exitCode: number; reason: string; finishedAt: string };
  events: { reason: string; message: string; type: string; at: string; normal?: boolean }[];
  crashLog?: string[];
  crashLogError?: "FORBIDDEN" | "UNAVAILABLE";
}

export interface IPodEvent {
  id: string;
  kind: string;
  pod: string | null;
  reason: string;
  message: string;
  count: number;
  at: string;
  /** Expected during start or sleep (a health check failing): shown muted, not as a warning. */
  normal?: boolean;
}

export interface IAuditEvent {
  id: string;
  type: string;
  at: string;
  actor: string | null;
  deployId: string | null;
  /** `os` (settings, config, plan, lockfile, live commit) or `service` (the Function BE: deploys, pauses, scans). */
  source: string;
  details: Record<string, string>;
}

/** What the console sends OS when a deploy or rollback succeeded (`POST functionapp/live`). */
export interface IRecordLivePayload {
  deployId: string;
  kind: "deploy" | "rollback";
  /** The commit now live (a rollback: the commit of the build it returned to). */
  commitId: string;
  /** Deploy only: the build's package-lock.json text exactly as the Function BE returned it; null when it has none. */
  lockfile: string | null;
}

/** A page of the Function BE (`{ items, total }`). */
export interface IFnPage<T> {
  items: T[];
  total: number;
}

/** `GET .../pod-events` of the Function BE (os-monitor.yaml PodEventRecord without tenantId). */
export interface IFnPodEvent {
  eventId: string;
  kind: string;
  pod?: string;
  reason: string;
  message: string;
  count: number;
  at: string;
  normal?: boolean;
}

/** `GET .../audit` of the Function BE (os-monitor.yaml AuditEventRecord without tenantId). */
export interface IFnAuditEvent {
  eventId: string;
  type: string;
  at: string;
  actor?: string;
  deployId?: string;
  details: Record<string, string | number | boolean>;
}

export interface INpmPackageHit {
  name: string;
  version: string;
  description: string | null;
  license: string | null;
  weeklyDownloads: number | null;
  monthlyDownloads: number | null;
}

export interface INpmPackageVersions {
  name: string;
  latest: string | null;
  versions: string[];
}

/** The `{ code, message }` body of a refused Function App call. */
export interface IFunctionAppError {
  code?: string;
  message?: string;
}

/** Why a secret is or is not readable by functions: no vault secret, not on the tenant allow list, or two with one name. */
export type SecretReason = "ok" | "missing" | "notAllowed" | "duplicate";

/** `GET config-status`: name → whether it has a value (never the value; secrets also say why not). */
export interface IConfigStatus {
  config: Record<string, { set: boolean }>;
  secrets: Record<string, { set: boolean; reason?: SecretReason | null }>;
}
