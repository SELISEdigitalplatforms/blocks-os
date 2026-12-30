import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";

/**
 * Whether the side bar shows. On a wide workbench that is the person's remembered choice (Ctrl+B); on a narrow one the
 * side bar opens over the editor only when asked for and is not remembered, so a small window never loses the editor.
 */
export const useSideVisible = () => {
  const narrow = useWorkbenchUi((state) => state.narrow);
  const narrowOpen = useWorkbenchUi((state) => state.narrowSideOpen);
  const collapsed = useWorkbenchPrefs((state) => state.prefs.sideCollapsed);
  return narrow ? narrowOpen : !collapsed;
};

export const isSideVisible = () => {
  const ui = useWorkbenchUi.getState();
  return ui.narrow ? ui.narrowSideOpen : !useWorkbenchPrefs.getState().prefs.sideCollapsed;
};

export const setSideVisible = (visible: boolean) => {
  const ui = useWorkbenchUi.getState();
  if (ui.narrow) ui.setNarrowSideOpen(visible);
  else useWorkbenchPrefs.getState().update({ sideCollapsed: !visible });
};

/** Shows a side bar view (and the side bar). */
export const showView = (id: string) => {
  useWorkbenchUi.getState().setActiveView(id);
  setSideVisible(true);
};
