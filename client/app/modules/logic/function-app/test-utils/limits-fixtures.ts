import type { IProjectLimits } from "@/modules/logic/function-app/types/limits.types";

/** A free project with the platform defaults; pass changes per test. */
export const limitsFixture = (changes: Partial<IProjectLimits> = {}): IProjectLimits => ({
  plan: "free",
  instances: { cpuCores: 0.25, memoryMb: 384, min: 1, max: 1 },
  sleep: { enabled: true, idleMinutes: 30 },
  storage: { quotaMb: 512, usedMb: 100, checkedAt: "2026-12-11T10:00:00.000Z" },
  history: { runDays: 7, dailySummaryDays: 365, deployReportsKept: 10 },
  calls: { httpTimeoutSeconds: 120, backgroundTimeoutMinutes: 30, defaultBodyBytes: 1024 * 1024, maxBodyBytes: 10 * 1024 * 1024 },
  database: {
    queryTimeoutMs: 5000,
    maxFindLimit: 1000,
    maxIndexesPerCollection: 20,
    maxCollections: 200,
    callsPerSecond: 500,
    callsBurst: 1000,
    maxCallBytes: 1024 * 1024,
    maxAnswerBytes: 900 * 1024,
  },
  notify: { maxPayloadBytes: 256 * 1024 },
  ...changes,
});
