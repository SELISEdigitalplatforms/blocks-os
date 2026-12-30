/**
 * `GET /api/fn/manage/limits`: the plan and limits that apply to the selected project (blocks-functions
 * `ProjectLimits`). Read-only; the service fills defaults, so every field is set.
 */
/** ctx.db storage: quota and the last measurement (`usedMb` null before the first one). */
export interface IProjectStorage {
  quotaMb: number;
  usedMb: number | null;
  checkedAt: string | null;
}

export interface IProjectLimits {
  plan: "free" | "subscribed";
  instances: { cpuCores: number; memoryMb: number; min: number; max: number };
  sleep: { enabled: boolean; idleMinutes: number };
  /** null: the service has no storage quota yet. */
  storage: IProjectStorage | null;
  /** `buildsPerHour`: builds the project may start in any 60 minutes (absent on an older service). */
  history: { runDays: number; dailySummaryDays: number; deployReportsKept: number; buildsPerHour?: number };
  calls: { httpTimeoutSeconds: number; backgroundTimeoutMinutes: number; defaultBodyBytes: number; maxBodyBytes: number };
  database: {
    queryTimeoutMs: number;
    maxFindLimit: number;
    maxIndexesPerCollection: number;
    /** Absent from a service without the collection cap and call rate. */
    maxCollections?: number;
    callsPerSecond?: number;
    callsBurst?: number;
    maxCallBytes: number;
    maxAnswerBytes: number;
  };
  notify: { maxPayloadBytes: number };
}

/** How full the ctx.db storage is: `ok` below 80 %, `warn` from 80 %, `over` at or above the quota; `unknown` before a measurement. */
export type StorageLevel = "unknown" | "ok" | "warn" | "over";
