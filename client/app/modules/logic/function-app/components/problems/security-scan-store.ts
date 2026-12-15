import { create } from "zustand";
import { securityScanService } from "@/modules/logic/function-app/services/security-scan.service";
import type { ICodeScanFinding, ScanStatus } from "@/modules/logic/function-app/types/security-scan.types";

interface ISecurityScanState {
  /** The saved version whose check is shown (the newest one saved here), or null. */
  commitId: string | null;
  status: ScanStatus | null;
  findings: ICodeScanFinding[];
  /** Starts the check of a version just saved (its changed code against its parent); replaces the version tracked before. */
  track: (commit: { id: string; parentId: string | null }) => void;
  clear: () => void;
}

/** The code check of the last version saved in this editor, for the PROBLEMS panel (run by the console against the Function BE). */
export const useSecurityScanStore = create<ISecurityScanState>((set, get) => ({
  commitId: null,
  status: null,
  findings: [],
  track: (commit) => {
    set({ commitId: commit.id, status: "pending", findings: [] });
    const isActive = () => get().commitId === commit.id;
    const sleep = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));
    securityScanService
      .scanCommit(commit, { sleep, now: Date.now, isActive })
      .then((view) => {
        if (isActive()) set({ status: view.status, findings: view.findings });
      })
      .catch(() => {
        if (isActive()) set({ status: "unavailable", findings: [] });
      });
  },
  clear: () => set({ commitId: null, status: null, findings: [] }),
}));
