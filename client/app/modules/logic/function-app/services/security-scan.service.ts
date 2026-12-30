import { fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import { scmService } from "@/modules/logic/function-app/components/scm/scm.service";
import { WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { fnRules } from "@/modules/logic/function-app/hooks/fn-rules-store";
import type {
  ICodeScanFinding,
  ICodeScanView,
  IPackageRef,
  IPackageScanAnswer,
  IPackageScanResult,
  ScanStatus,
} from "@/modules/logic/function-app/types/security-scan.types";
import type { IWorkspaceDiffEntry } from "@/modules/logic/function-app/types/function-app.types";

/** How many packages, files and bytes of code the service takes per check (its `earlyScan` rules). */
const scanLimits = () => fnRules().earlyScan;

/** A scan runs in the background: asked this long at most, quick at first, then slower. */
export const SCAN_POLL_LIMIT_MS = 2 * 60_000;
const SCAN_DELAYS_MS = [500, 1000, 2000, 3000, 5000];
const SCAN_MAX_DELAY_MS = 8000;
export const scanDelay = (attempt: number) => SCAN_DELAYS_MS[attempt] ?? SCAN_MAX_DELAY_MS;

/** `GET .../scans/{scanId}` of the Function BE. */
export interface IScanJob<T> {
  scanId: string;
  kind: "code" | "packages";
  status: "running" | "done" | "failed";
  result?: T;
  error?: { code?: string; message?: string };
}

export interface IScanDeps {
  sleep: (ms: number) => Promise<void>;
  now: () => number;
  /** False once the caller no longer wants the answer (a newer version was saved, the editor closed). */
  isActive: () => boolean;
}

const defaultDeps: IScanDeps = {
  sleep: (ms) => new Promise<void>((resolve) => setTimeout(resolve, ms)),
  now: Date.now,
  isActive: () => true,
};

/** Statuses that mean "try later" rather than "broken": not set up, busy, rate limited, down. */
const UNAVAILABLE_STATUSES = new Set([0, 404, 429, 501, 503]);

const statusOfError = (error: unknown): ScanStatus => {
  const status = (error as { status?: unknown })?.status;
  return typeof status === "number" && UNAVAILABLE_STATUSES.has(status) ? "unavailable" : "failed";
};

/** One read of a running scan: the final answer, or null while it still runs (or the read failed and may work next time). */
const readScan = async <T>(scanId: string): Promise<{ status: ScanStatus; result: T | null } | null> => {
  try {
    const job = await fnRequest<IScanJob<T>>(`/scans/${encodeURIComponent(scanId)}`);
    if (job?.status === "done") return { status: "done", result: job.result ?? null };
    if (job?.status === "failed") return { status: job.error?.code === "FN_SCAN_UNAVAILABLE" ? "unavailable" : "failed", result: null };
    return null;
  } catch (error) {
    // 404: the scan expired or another replica lost it; anything else is tried again.
    return (error as { status?: unknown })?.status === 404 ? { status: "unavailable", result: null } : null;
  }
};

/**
 * Starts a scan (202 `{ scanId }`) and asks for it until it is done or failed, the time limit is over, or the caller
 * is no longer active. A failed read counts as "still running" (the network may be back next time).
 */
export const runScan = async <T>(kind: "code" | "packages", body: unknown, deps: IScanDeps = defaultDeps): Promise<{ status: ScanStatus; result: T | null }> => {
  let scanId: string;
  try {
    scanId = (await fnRequest<{ scanId: string }>(`/scans/${kind}`, { method: "POST", body })).scanId;
  } catch (error) {
    return { status: statusOfError(error), result: null };
  }
  const started = deps.now();
  let attempt = 0;
  while (deps.isActive() && deps.now() - started < SCAN_POLL_LIMIT_MS) {
    await deps.sleep(scanDelay(attempt));
    attempt += 1;
    if (!deps.isActive()) break;
    const answer = await readScan<T>(scanId);
    if (answer) return answer;
  }
  return { status: "unavailable", result: null };
};

/** The code files a version added or changed: `.ts` sources (not `.d.ts`, not settings), by path, within the limits. */
export const changedCodeFiles = (entries: readonly IWorkspaceDiffEntry[]): { path: string; content: string }[] => {
  const encoder = new TextEncoder();
  const { maxFiles, maxCodeBytes } = scanLimits();
  const picked: { path: string; content: string }[] = [];
  let bytes = 0;
  const candidates = entries
    .filter((entry) => entry.status !== "deleted" && entry.newContent !== null)
    .filter((entry) => entry.path.endsWith(".ts") && !entry.path.endsWith(".d.ts") && !entry.path.startsWith(WORKSPACE_PATHS.SETTINGS))
    .sort((a, b) => (a.path < b.path ? -1 : 1));
  for (const entry of candidates) {
    const content = entry.newContent ?? "";
    const size = encoder.encode(content).length;
    if (picked.length === maxFiles || bytes + size > maxCodeBytes) break;
    picked.push({ path: entry.path, content });
    bytes += size;
  }
  return picked;
};

/** Early security checks against the Function BE (warn only; the deploy scan stays the gate). */
export class SecurityScanService {
  scanPackages = async (packages: readonly IPackageRef[]): Promise<IPackageScanAnswer> => {
    const answer = await runScan<{ results?: IPackageScanResult[] }>("packages", { packages: packages.slice(0, scanLimits().maxPackages) });
    return { status: answer.status, results: answer.result?.results ?? [] };
  };

  /** The code check of a saved version: its changed `.ts` files against its parent. No changed code = done, no call. */
  scanCommit = async (commit: { id: string; parentId: string | null }, deps: IScanDeps = defaultDeps): Promise<ICodeScanView> => {
    const started = deps.now();
    const files = changedCodeFiles(await scmService.getDiff({ from: commit.parentId, to: commit.id }));
    if (files.length === 0) return { commitId: commit.id, status: "done", findings: [], durationMs: 0 };
    const answer = await runScan<{ findings?: ICodeScanFinding[]; durationMs?: number }>("code", { files }, deps);
    return {
      commitId: commit.id,
      status: answer.status,
      findings: answer.status === "done" ? (answer.result?.findings ?? []) : [],
      durationMs: answer.result?.durationMs ?? deps.now() - started,
    };
  };
}

export const securityScanService = new SecurityScanService();
