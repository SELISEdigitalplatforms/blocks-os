import { AlertTriangle, Braces, Check, CircleX, GitBranch, Loader2, Palette, PanelBottom } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { totalProblems, useEditorStatus } from "@/modules/logic/function-app/components/workbench/state/status-store";
import { activeTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { useFnRulesStore } from "@/modules/logic/function-app/hooks/fn-rules-store";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";

export const SOURCE_CONTROL_VIEW = "scm";
export const PROBLEMS_PANEL_TAB = "problems";

/** "Live · a41f9c2": what is live now (the deployed version). */
export const LiveStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: settings } = useFunctionAppSettings();
  const deployed = settings?.deployedCommitId;
  return (
    <span className="wb-status-item wb-status-pill">
      {deployed && <span className="wb-live-dot" aria-hidden="true" />}
      <span>{deployed ? t("WORKBENCH.STATUS_LIVE", { version: shortId(deployed) }) : t("WORKBENCH.STATUS_NOT_LIVE")}</span>
    </span>
  );
};

/** "Draft · 3 changes": changes not saved as a version yet; opens Source Control. */
export const DraftStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const setActiveView = useWorkbenchUi((state) => state.setActiveView);
  return (
    <button type="button" className="wb-status-item" onClick={() => setActiveView(SOURCE_CONTROL_VIEW)}>
      <GitBranch className="h-3 w-3" />
      <span>{t("WORKBENCH.STATUS_DRAFT", { count: changeCount(workspace) })}</span>
    </button>
  );
};

/** Saved / Saving… / Not saved, for the drafts of the open editors. */
export const SaveStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const saving = useEditorStatus((state) => state.saving.length > 0);
  const failed = useEditorStatus((state) => state.failed.length > 0);
  const dirty = useEditorStatus((state) => state.dirty.length > 0);
  if (saving) {
    return (
      <span className="wb-status-item">
        <Loader2 className="h-3 w-3 animate-spin" />
        <span>{t("WORKBENCH.STATUS_SAVING")}</span>
      </span>
    );
  }
  if (failed) {
    return (
      <span className="wb-status-item">
        <AlertTriangle className="h-3 w-3" />
        <span>{t("WORKBENCH.STATUS_NOT_SAVED")}</span>
      </span>
    );
  }
  return (
    <span className="wb-status-item">
      {!dirty && <Check className="h-3 w-3" />}
      <span>{dirty ? t("WORKBENCH.STATUS_UNSAVED") : t("WORKBENCH.STATUS_SAVED")}</span>
    </span>
  );
};

/**
 * A quiet notice when the editor does not check with the Function BE's own rules: the service could not be reached
 * (built-in rules and loose types), or some of its example cases are answered differently by the console's code, or
 * the Guide does not explain some SDK members yet.
 */
export const RulesStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const builtIn = useFnRulesStore((state) => state.rulesSource === "built-in" || state.sdkSource === "built-in");
  const outOfDate = useFnRulesStore((state) => state.mismatches.length + state.guideGaps.length > 0);
  if (!builtIn && !outOfDate) return null;
  const key = builtIn ? "WORKBENCH.STATUS_RULES_BUILT_IN" : "WORKBENCH.STATUS_RULES_OUT_OF_DATE";
  return (
    <span className="wb-status-item" title={t(`${key}_HINT`)}>
      <AlertTriangle className="h-3 w-3" />
      <span>{t(key)}</span>
    </span>
  );
};

/** "Ln 8, Col 12" of the focused code editor. */
export const CursorStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const cursor = useEditorStatus((state) => state.cursor);
  const hasFile = useEditorStore((state) => activeTab(state.layout)?.kind === "file");
  if (!cursor || !hasFile) return null;
  return <span className="wb-status-item">{t("WORKBENCH.STATUS_CURSOR", { line: cursor.line, column: cursor.column })}</span>;
};

/** The language of the focused file. */
export const LanguageStatusItem = () => {
  const tab = useEditorStore((state) => activeTab(state.layout));
  if (tab?.kind !== "file") return null;
  return (
    <span className="wb-status-item">
      <Braces className="h-3 w-3" />
      <span>{tab.target.endsWith(".json") ? "JSON" : "TypeScript"}</span>
    </span>
  );
};

/** "Theme: Light+": opens the theme picker. */
export const ThemeStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { theme } = useWorkbenchTheme();
  const setThemePickerOpen = useWorkbenchUi((state) => state.setThemePickerOpen);
  return (
    <button type="button" className="wb-status-item" onClick={() => setThemePickerOpen(true)}>
      <Palette className="h-3 w-3" />
      <span>{t("WORKBENCH.STATUS_THEME", { theme: theme.label })}</span>
    </button>
  );
};

/** Shows or hides the bottom panel, so it can be opened again after it was closed. */
export const PanelStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const hidden = useWorkbenchPrefs((state) => state.prefs.panelHidden);
  const label = t(hidden ? "WORKBENCH.PANEL_SHOW" : "WORKBENCH.PANEL_HIDE");
  return (
    <button
      type="button"
      className="wb-status-item"
      title={label}
      aria-label={label}
      aria-pressed={!hidden}
      onClick={() => runCommand(WORKBENCH_COMMANDS.TOGGLE_PANEL)}
    >
      <PanelBottom className="h-3 w-3" />
    </button>
  );
};

/** Error and warning counts; opens the PROBLEMS panel tab. */
export const ProblemsStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const problems = useEditorStatus((state) => state.problems);
  const { errors, warnings } = totalProblems(problems);
  return (
    <button
      type="button"
      className="wb-status-item"
      aria-label={t("WORKBENCH.STATUS_PROBLEMS", { errors, warnings })}
      onClick={() => runCommand(WORKBENCH_COMMANDS.SHOW_PANEL_TAB, PROBLEMS_PANEL_TAB)}
    >
      <CircleX className="h-3 w-3" />
      <span>{errors}</span>
      <AlertTriangle className="h-3 w-3" />
      <span>{warnings}</span>
    </button>
  );
};
