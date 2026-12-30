import { BookOpen, Files, GitBranch, Search } from "lucide-react";
import { tStatic, useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { ExplorerView } from "@/modules/logic/function-app/components/workbench/explorer/explorer-view";
import {
  openTool,
  registerCommand,
  registerEditorKind,
  registerStatusItem,
  registerView,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";
import {
  ChangesStatusItem,
  CursorStatusItem,
  LanguageStatusItem,
  LiveStatusItem,
  PROBLEMS_VIEW,
  ProblemsStatusItem,
  RulesStatusItem,
  SaveStatusItem,
  SOURCE_CONTROL_VIEW,
  ThemeStatusItem,
} from "@/modules/logic/function-app/components/workbench/builtins/status-items";
import { FORMAT_ACTIONS, runEditorAction } from "@/modules/logic/function-app/components/workbench/editors/active-editor";
import { ActivityBadge } from "@/modules/logic/function-app/components/workbench/parts/activity-badge";
import { placeholder } from "@/modules/logic/function-app/components/workbench/parts/placeholder";
import { showView } from "@/modules/logic/function-app/components/workbench/state/side-bar";
import { TOOL_TABS } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { EXPLORER_VIEW, useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";

/** Changed files on the Source Control icon. */
const SourceControlBadge = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const count = changeCount(workspace);
  return <ActivityBadge count={count} label={t("WORKBENCH.HEADER_NOT_DEPLOYED", { count })} />;
};

const FALLBACK = { fallback: true };

export const SEARCH_VIEW = "search";
export const GUIDE_VIEW = "guide";
/** The file history of Changes (it was the bottom panel's TIMELINE tab). */
export const TIMELINE_TOOL = "timeline";

const TOOL_KINDS = new Set<string>(Object.values(TOOL_TABS));

/**
 * Opens a tool by id: Runs, Events and Logs as editor tabs; Problems and the file history (`timeline`) in the side bar.
 * Older callers still pass the ids of the bottom panel tabs, which are the same.
 */
export const openToolById = (id: unknown) => {
  if (typeof id !== "string") return;
  if (TOOL_KINDS.has(id)) openTool(id);
  else if (id === PROBLEMS_VIEW) showView(PROBLEMS_VIEW);
  else if (id === TIMELINE_TOOL) showView(SOURCE_CONTROL_VIEW);
};

const SettingsPlaceholder = placeholder("WORKBENCH.SETTINGS_SOON");

/**
 * The shell's own parts: the Explorer, placeholder views (Search, Changes, Guide), the status bar items and the
 * commands. Features replace a placeholder by registering the same id. Returns a function that removes them all.
 */
export const registerBuiltins = () => {
  const removers = [
    registerView({ id: EXPLORER_VIEW, order: 10, titleKey: "WORKBENCH.VIEW_EXPLORER", icon: Files, shortcut: "Ctrl+Shift+E", component: ExplorerView }, FALLBACK),
    registerView(
      { id: SEARCH_VIEW, order: 20, titleKey: "WORKBENCH.VIEW_SEARCH", icon: Search, shortcut: "Ctrl+Shift+F", component: placeholder("WORKBENCH.SEARCH_SOON") },
      FALLBACK,
    ),
    registerView({
      id: SOURCE_CONTROL_VIEW,
      order: 30,
      titleKey: "WORKBENCH.VIEW_SOURCE_CONTROL",
      icon: GitBranch,
      shortcut: "Ctrl+Shift+G",
      component: placeholder("WORKBENCH.SOURCE_CONTROL_SOON"),
      badge: SourceControlBadge,
    }, FALLBACK),
    registerView({ id: GUIDE_VIEW, order: 80, titleKey: "WORKBENCH.VIEW_GUIDE", icon: BookOpen, component: placeholder("WORKBENCH.GUIDE_SOON") }, FALLBACK),

    registerStatusItem({ id: "live", side: "left", order: 10, component: LiveStatusItem }, FALLBACK),
    registerStatusItem({ id: "changes", side: "left", order: 20, component: ChangesStatusItem }, FALLBACK),
    registerStatusItem({ id: "save", side: "left", order: 50, component: SaveStatusItem }, FALLBACK),
    registerStatusItem({ id: "rules", side: "left", order: 60, component: RulesStatusItem }, FALLBACK),
    registerStatusItem({ id: "problems", side: "right", order: 10, component: ProblemsStatusItem }, FALLBACK),
    registerStatusItem({ id: "cursor", side: "right", order: 20, component: CursorStatusItem }, FALLBACK),
    registerStatusItem({ id: "language", side: "right", order: 30, component: LanguageStatusItem }, FALLBACK),
    registerStatusItem({ id: "theme", side: "right", order: 40, component: ThemeStatusItem }, FALLBACK),

    registerEditorKind({
      id: "settings",
      title: (tab) =>
        tStatic(FUNCTION_APP_MODULE, "WORKBENCH.SETTINGS_TAB", { name: (tab.target.split("/").at(-1) ?? tab.target).replace(/\.ts$/, "") }),
      component: SettingsPlaceholder,
    }, FALLBACK),

    registerCommand(WORKBENCH_COMMANDS.OPEN_TOOL, openToolById, FALLBACK),
    registerCommand(WORKBENCH_COMMANDS.SHOW_VIEW, (id) => {
      if (typeof id === "string") showView(id);
    }, FALLBACK),
    registerCommand(WORKBENCH_COMMANDS.FORMAT_DOCUMENT, () => runEditorAction(FORMAT_ACTIONS.DOCUMENT)),
    registerCommand(WORKBENCH_COMMANDS.FORMAT_SELECTION, () => runEditorAction(FORMAT_ACTIONS.SELECTION)),
    registerCommand(WORKBENCH_COMMANDS.PICK_THEME, () => useWorkbenchUi.getState().setThemePickerOpen(true), FALLBACK),
  ];
  return () => removers.forEach((remove) => remove());
};
