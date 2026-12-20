import { create } from "zustand";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import type { IEventFilter } from "@/modules/logic/function-app/types/events.types";
import type { InboxView } from "@/modules/logic/function-app/types/inbox.types";

export const EVENTS_PANEL_TAB = "events";

/** The filter, the list (waiting, retrying, parked, failed, dead sends) and the event the EVENTS panel shows (set by a click in the list, a Runs row, or the dashboard). */
interface IEventsUiState {
  filter: IEventFilter;
  view: InboxView;
  selectedEventId: string | null;
  setView: (view: InboxView) => void;
  setFilter: (patch: Partial<IEventFilter>) => void;
  select: (eventId: string | null) => void;
}

export const useEventsUi = create<IEventsUiState>((set) => ({
  filter: { status: "", functionId: "" },
  view: "failed",
  selectedEventId: null,
  setView: (view) => set({ view }),
  setFilter: (patch) => set((state) => ({ filter: { ...state.filter, ...patch } })),
  select: (selectedEventId) => set({ selectedEventId }),
}));

/** Shows the EVENTS panel: with an event id that event, else the list with the given filter. */
export const openEvents = (target: { eventId?: string; filter?: Partial<IEventFilter>; view?: InboxView } = {}) => {
  const ui = useEventsUi.getState();
  if (target.filter) ui.setFilter(target.filter);
  if (target.eventId) ui.select(target.eventId);
  if (target.view || target.filter || target.eventId) ui.setView(target.view ?? "failed");
  runCommand(WORKBENCH_COMMANDS.SHOW_PANEL_TAB, EVENTS_PANEL_TAB);
};
