import { create } from "zustand";
import { pollCommitScan } from "@/modules/logic/function-app/components/problems/security-scan-poll";
import { securityScanService } from "@/modules/logic/function-app/services/security-scan.service";
import type { ICodeScanFinding, ScanStatus } from "@/modules/logic/function-app/types/security-scan.types";

interface ISecurityScanState {
  /** The saved version whose check is shown (the newest one saved here), or null. */
  commitId: string | null;
  status: ScanStatus | null;
  findings: ICodeScanFinding[];
  /** Starts asking the check of a version just saved; replaces the version tracked before. */
  track: (commitId: string) => void;
  clear: () => void;
}

const sleep = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));

/** The code check of the last version saved in this editor, for the PROBLEMS panel. */
export const useSecurityScanStore = create<ISecurityScanState>((set, get) => ({
  commitId: null,
  status: null,
  findings: [],
  track: (commitId) => {
    set({ commitId, status: "pending", findings: [] });
    const isActive = () => get().commitId === commitId;
    pollCommitScan(commitId, { fetch: securityScanService.getCommitScan, sleep, now: Date.now, isActive })
      .then((view) => {
        if (!isActive()) return;
        set(view ? { status: view.status, findings: view.status === "done" ? view.findings : [] } : { status: "unavailable" });
      })
      .catch(() => undefined);
  },
  clear: () => set({ commitId: null, status: null, findings: [] }),
}));
