import { Activity, BookOpen, Files, GitBranch, Search } from "lucide-react";
import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { ExplorerView } from "@/modules/logic/function-app/components/workbench/explorer/explorer-view";
import {
  registerCommand,
  registerEditorKind,
  registerPanelTab,
  registerStatusItem,
  registerView,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";
import {
  CursorStatusItem,
  DraftStatusItem,
  LanguageStatusItem,
  LiveStatusItem,
  PROBLEMS_PANEL_TAB,
  PanelStatusItem,
  ProblemsStatusItem,
  RulesStatusItem,
  SaveStatusItem,
  SOURCE_CONTROL_VIEW,
  ThemeStatusItem,
} from "@/modules/logic/function-app/components/workbench/builtins/status-items";
import { FORMAT_ACTIONS, runEditorAction } from "@/modules/logic/function-app/components/workbench/editors/active-editor";
import { placeholder } from "@/modules/logic/function-app/components/workbench/parts/placeholder";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { EXPLORER_VIEW, RUNS_PANEL_TAB, useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";

/** Changed files on the Source Control icon. */
const SourceControlBadge = () => {
  const { data: workspace } = useWorkspace();
  const count = changeCount(workspace);
  return count > 0 ? <span className="wb-act-badge">{count}</span> : null;
};

const FALLBACK = { fallback: true };

const SettingsPlaceholder = placeholder("WORKBENCH.SETTINGS_SOON");

/**
 * The shell's own parts: the Explorer, placeholder views and panel tabs (Search, Source Control, Runs, Guide; RUNS,
 * LOGS, PROBLEMS, TIMELINE) and the status bar items. Features replace a placeholder by registering the same id.
 * Returns a function that removes them all.
 */
export const registerBuiltins = () => {
  const removers = [
    registerView({ id: EXPLORER_VIEW, order: 10, titleKey: "WORKBENCH.VIEW_EXPLORER", icon: Files, component: ExplorerView }, FALLBACK),
    registerView({ id: "search", order: 20, titleKey: "WORKBENCH.VIEW_SEARCH", icon: Search, component: placeholder("WORKBENCH.SEARCH_SOON") }, FALLBACK),
    registerView({
      id: SOURCE_CONTROL_VIEW,
      order: 30,
      titleKey: "WORKBENCH.VIEW_SOURCE_CONTROL",
      icon: GitBranch,
      component: placeholder("WORKBENCH.SOURCE_CONTROL_SOON"),
      badge: SourceControlBadge,
    }, FALLBACK),
    registerView({ id: "runs", order: 40, titleKey: "WORKBENCH.VIEW_RUNS", icon: Activity, component: placeholder("WORKBENCH.RUNS_SOON") }, FALLBACK),
    registerView({ id: "guide", order: 50, titleKey: "WORKBENCH.VIEW_GUIDE", icon: BookOpen, component: placeholder("WORKBENCH.GUIDE_SOON") }, FALLBACK),

    registerPanelTab({ id: RUNS_PANEL_TAB, order: 10, titleKey: "WORKBENCH.PANEL_RUNS", component: placeholder("WORKBENCH.PANEL_RUNS_SOON") }, FALLBACK),
    registerPanelTab({ id: "logs", order: 20, titleKey: "WORKBENCH.PANEL_LOGS", component: placeholder("WORKBENCH.PANEL_LOGS_SOON") }, FALLBACK),
    registerPanelTab({ id: PROBLEMS_PANEL_TAB, order: 30, titleKey: "WORKBENCH.PANEL_PROBLEMS", component: placeholder("WORKBENCH.PANEL_PROBLEMS_SOON") }, FALLBACK),
    registerPanelTab({ id: "timeline", order: 40, titleKey: "WORKBENCH.PANEL_TIMELINE", component: placeholder("WORKBENCH.PANEL_TIMELINE_SOON") }, FALLBACK),

    registerStatusItem({ id: "live", side: "left", order: 10, component: LiveStatusItem }, FALLBACK),
    registerStatusItem({ id: "draft", side: "left", order: 20, component: DraftStatusItem }, FALLBACK),
    registerStatusItem({ id: "save", side: "left", order: 30, component: SaveStatusItem }, FALLBACK),
    registerStatusItem({ id: "rules", side: "left", order: 40, component: RulesStatusItem }, FALLBACK),
    registerStatusItem({ id: "cursor", side: "right", order: 10, component: CursorStatusItem }, FALLBACK),
    registerStatusItem({ id: "language", side: "right", order: 20, component: LanguageStatusItem }, FALLBACK),
    registerStatusItem({ id: "theme", side: "right", order: 30, component: ThemeStatusItem }, FALLBACK),
    registerStatusItem({ id: "panel", side: "right", order: 50, component: PanelStatusItem }, FALLBACK),
    registerStatusItem({ id: "problems", side: "right", order: 40, component: ProblemsStatusItem }, FALLBACK),

    registerEditorKind({
      id: "settings",
      title: (tab) =>
        tStatic(FUNCTION_APP_MODULE, "WORKBENCH.SETTINGS_TAB", { name: (tab.target.split("/").at(-1) ?? tab.target).replace(/\.ts$/, "") }),
      component: SettingsPlaceholder,
    }, FALLBACK),

    registerCommand(WORKBENCH_COMMANDS.TOGGLE_PANEL, () => {
      const { prefs, update } = useWorkbenchPrefs.getState();
      update({ panelHidden: !prefs.panelHidden });
    }, FALLBACK),
    registerCommand(WORKBENCH_COMMANDS.SHOW_PANEL_TAB, (id) => {
      if (typeof id === "string") useWorkbenchUi.getState().setActivePanelTab(id);
      useWorkbenchPrefs.getState().update({ panelHidden: false });
    }, FALLBACK),
    registerCommand(WORKBENCH_COMMANDS.SHOW_VIEW, (id) => {
      if (typeof id === "string") useWorkbenchUi.getState().setActiveView(id);
      useWorkbenchPrefs.getState().update({ sideCollapsed: false });
    }, FALLBACK),
    registerCommand(WORKBENCH_COMMANDS.FORMAT_DOCUMENT, () => runEditorAction(FORMAT_ACTIONS.DOCUMENT)),
    registerCommand(WORKBENCH_COMMANDS.FORMAT_SELECTION, () => runEditorAction(FORMAT_ACTIONS.SELECTION)),
    registerCommand(WORKBENCH_COMMANDS.PICK_THEME, () => useWorkbenchUi.getState().setThemePickerOpen(true), FALLBACK),
  ];
  return () => removers.forEach((remove) => remove());
};
