import { create } from "zustand";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import type { IEventFilter } from "@/modules/logic/function-app/types/events.types";

export const EVENTS_PANEL_TAB = "events";

/** The filter and the event the EVENTS panel shows (set by a click in the list, a Runs row, or the dashboard). */
interface IEventsUiState {
  filter: IEventFilter;
  selectedEventId: string | null;
  setFilter: (patch: Partial<IEventFilter>) => void;
  select: (eventId: string | null) => void;
}

export const useEventsUi = create<IEventsUiState>((set) => ({
  filter: { status: "", functionId: "" },
  selectedEventId: null,
  setFilter: (patch) => set((state) => ({ filter: { ...state.filter, ...patch } })),
  select: (selectedEventId) => set({ selectedEventId }),
}));

/** Shows the EVENTS panel: with an event id that event, else the list with the given filter. */
export const openEvents = (target: { eventId?: string; filter?: Partial<IEventFilter> } = {}) => {
  const ui = useEventsUi.getState();
  if (target.filter) ui.setFilter(target.filter);
  if (target.eventId) ui.select(target.eventId);
  runCommand(WORKBENCH_COMMANDS.SHOW_PANEL_TAB, EVENTS_PANEL_TAB);
};
