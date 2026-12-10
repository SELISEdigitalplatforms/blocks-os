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
