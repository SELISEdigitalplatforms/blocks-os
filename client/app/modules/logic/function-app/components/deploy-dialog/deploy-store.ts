import { create } from "zustand";

export interface IDeployRequest {
  /** The version picked first (default: the newest saved version). */
  commitId?: string | null;
  /** Follow a deploy that already runs (or was just started) instead of reviewing one. */
  deployId?: string | null;
  /** Start the deploy of `commitId` at once, without the review ("Deploy again"). */
  start?: boolean;
  /** A deploy that is already over, opened to look at: its result is not recorded again. */
  readOnly?: boolean;
}

interface IDeployDialogState {
  request: IDeployRequest | null;
  open: (request?: IDeployRequest) => void;
  close: () => void;
}

/** Which deploy dialog is open; any part of the workbench opens it (Deploy button, a version's menu, Save and deploy). */
export const useDeployDialog = create<IDeployDialogState>((set) => ({
  request: null,
  open: (request = {}) => set({ request }),
  close: () => set({ request: null }),
}));

interface IDeployLimitState {
  /** When the project may build again (ms), after a 429 FN_DEPLOY_RATE_LIMIT; null when not limited. */
  until: number | null;
  /** The service's text ("… Try again at 11:00 (UTC)."). */
  message: string | null;
  limit: (until: number, message: string) => void;
}

/** The builds-per-hour limit the service answered last: the Deploy button stays off with this reason until then. */
export const useDeployLimit = create<IDeployLimitState>((set) => ({
  until: null,
  message: null,
  limit: (until, message) => set({ until, message }),
}));
