import { AlertTriangle, Braces, Check, CircleX, GitBranch, Loader2, Palette } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { totalProblems, useEditorStatus } from "@/modules/logic/function-app/components/workbench/state/status-store";
import { showView } from "@/modules/logic/function-app/components/workbench/state/side-bar";
import { activeTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import { useVersionName } from "@/modules/logic/function-app/hooks/use-deploy-status";
import { useTenantStatus } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { useFnRulesStore } from "@/modules/logic/function-app/hooks/fn-rules-store";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";

export const SOURCE_CONTROL_VIEW = "scm";
export const PROBLEMS_VIEW = "problems";

type LiveState = "live" | "paused" | "none";

const LIVE_KEY: Readonly<Record<LiveState, string>> = {
  live: "WORKBENCH.STATUS_LIVE",
  paused: "WORKBENCH.STATUS_PAUSED",
  none: "WORKBENCH.STATUS_NOT_LIVE",
};

/** "● Live · v12", "Paused · v12" or "Not deployed": what runs now; opens Changes (its versions). */
export const LiveStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: settings } = useFunctionAppSettings();
  const { data: status } = useTenantStatus();
  const versionName = useVersionName();
  const deployed = settings?.deployedCommitId;
  let state: LiveState = "none";
  if (deployed) state = status?.state === "paused" ? "paused" : "live";
  const label = t(LIVE_KEY[state], { version: versionName(deployed) });
  return (
    <button type="button" className="wb-status-item wb-status-pill" data-state={state} title={label} onClick={() => showView(SOURCE_CONTROL_VIEW)}>
      {state !== "none" && <span className="wb-live-dot" aria-hidden="true" />}
      <span className="wb-status-text">{label}</span>
    </button>
  );
};

/** "3 changes not deployed": draft changes not live yet; opens Changes. Nothing when the draft is the same as live. */
export const ChangesStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const count = changeCount(workspace);
  if (count === 0) return null;
  const label = t("WORKBENCH.HEADER_NOT_DEPLOYED", { count });
  return (
    <button type="button" className="wb-status-item" title={label} onClick={() => showView(SOURCE_CONTROL_VIEW)}>
      <GitBranch className="h-3 w-3" />
      <span className="wb-status-text">{label}</span>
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
  return <span className="wb-status-item" data-priority="low">{t("WORKBENCH.STATUS_CURSOR", { line: cursor.line, column: cursor.column })}</span>;
};

/** The language of the focused file. */
export const LanguageStatusItem = () => {
  const tab = useEditorStore((state) => activeTab(state.layout));
  if (tab?.kind !== "file") return null;
  return (
    <span className="wb-status-item" data-priority="low">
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
    <button type="button" className="wb-status-item" data-priority="low" onClick={() => setThemePickerOpen(true)}>
      <Palette className="h-3 w-3" />
      <span>{t("WORKBENCH.STATUS_THEME", { theme: theme.label })}</span>
    </button>
  );
};

/** Error and warning counts; opens the Problems view. */
export const ProblemsStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const problems = useEditorStatus((state) => state.problems);
  const { errors, warnings } = totalProblems(problems);
  return (
    <button
      type="button"
      className="wb-status-item"
      aria-label={t("WORKBENCH.STATUS_PROBLEMS", { errors, warnings })}
      onClick={() => showView(PROBLEMS_VIEW)}
    >
      <CircleX className="h-3 w-3" />
      <span>{errors}</span>
      <AlertTriangle className="h-3 w-3" />
      <span>{warnings}</span>
    </button>
  );
};
