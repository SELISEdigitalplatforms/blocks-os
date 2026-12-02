import type { ICodeScanView, ScanStatus } from "@/modules/logic/function-app/types/security-scan.types";

/** The check of a saved version is asked this long at most; after that the editor stops asking. */
export const POLL_LIMIT_MS = 2 * 60_000;

/** Waits between asks: quick at first, then slower. */
const DELAYS_MS = [1000, 2000, 3000, 5000, 8000];
const MAX_DELAY_MS = 10_000;

export const pollDelay = (attempt: number) => DELAYS_MS[attempt] ?? MAX_DELAY_MS;

/** A status that will not change any more. */
export const isFinalStatus = (status: ScanStatus) => status !== "pending";

export interface IPollDeps {
  fetch: (commitId: string) => Promise<ICodeScanView>;
  sleep: (ms: number) => Promise<void>;
  now: () => number;
  /** False once the poll was replaced (a newer version was saved) or the editor closed. */
  isActive: () => boolean;
}

/**
 * Asks the check of `commitId` until it is final, the 2 minutes are over, or the poll is no longer active. A failed
 * ask counts as "still pending" (the network may be back next time). Answers the last view, or null when nothing final
 * came back.
 */
export const pollCommitScan = async (commitId: string, deps: IPollDeps): Promise<ICodeScanView | null> => {
  const started = deps.now();
  let attempt = 0;
  while (deps.isActive()) {
    await deps.sleep(pollDelay(attempt));
    attempt += 1;
    if (!deps.isActive()) return null;
    try {
      const view = await deps.fetch(commitId);
      if (isFinalStatus(view.status)) return view;
    } catch {
      // Try again on the next turn.
    }
    if (deps.now() - started >= POLL_LIMIT_MS) return null;
  }
  return null;
};
