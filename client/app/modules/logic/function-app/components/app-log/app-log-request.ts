import { create } from "zustand";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";

let counter = 0;

/** The panel's logs tab ids in the workbench. */
export const LOGS_PANEL_TAB = "logs";

interface IAppLogRequestState {
  /** A pending "show these logs" request; the panel uses it once, then clears it. `seq` makes a repeated ask a new request. */
  request: { functionId: string; seq: number } | null;
  ask: (functionId: string) => void;
  clear: () => void;
}

/** Lets other screens ask the bottom Logs panel to filter to one function (or to none). */
export const useAppLogRequest = create<IAppLogRequestState>((set) => ({
  request: null,
  ask: (functionId) => {
    counter += 1;
    set({ request: { functionId, seq: counter } });
  },
  clear: () => set({ request: null }),
}));

/** Opens (or focuses) the bottom panel's Logs tab; `functionId` filters it to that function, "" shows every function. */
export const showLogs = (functionId = "") => {
  useAppLogRequest.getState().ask(functionId);
  runCommand(WORKBENCH_COMMANDS.SHOW_PANEL_TAB, LOGS_PANEL_TAB);
};
