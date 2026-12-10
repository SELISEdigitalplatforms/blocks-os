import { useEffect } from "react";
import { tStatic, useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, SETTINGS_TAB_TARGET } from "@/modules/logic/function-app/constants/function-app.constant";
import { FunctionSettings } from "@/modules/logic/function-app/components/settings-editor/function-settings";
import { OPEN_CONFIG_COMMAND } from "@/modules/logic/function-app/components/deploy-dialog/deploy-review";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { MiddlewareFileSettings } from "@/modules/logic/function-app/components/settings-editor/middleware-file-settings";
import { ProjectSettings } from "@/modules/logic/function-app/components/settings-editor/settings-app";
import { functionPage, HOME_PAGE, useSettingsNav } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";
import {
  openSettingsTab,
  registerCommand,
  registerEditorKind,
  WORKBENCH_COMMANDS,
  type IEditorTabProps,
} from "@/modules/logic/function-app/components/workbench/extensions";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import {
  functionIdOf,
  functionIdOfSettings,
  functionPathIn,
  middlewareNameOf,
  middlewareNameOfSettings,
} from "@/modules/logic/function-app/utils/workspace";

/** Opens the Settings tab (no argument: home; a function id or file path: that function). Same id as `WORKBENCH_COMMANDS.OPEN_SETTINGS`. */
export const OPEN_SETTINGS_COMMAND = WORKBENCH_COMMANDS.OPEN_SETTINGS;

/** What a settings tab is for: the one Settings tab (`app`), or a middleware file's own settings, by the tab's target. */
export const settingsSubject = (target: string): { kind: "app" | "function" | "middleware"; name: string } | null => {
  if (target === SETTINGS_TAB_TARGET) return { kind: "app", name: "" };
  const functionId = functionIdOf(target) ?? functionIdOfSettings(target);
  if (functionId) return { kind: "function", name: functionId };
  const middleware = middlewareNameOf(target) ?? middlewareNameOfSettings(target);
  return middleware ? { kind: "middleware", name: middleware } : null;
};

/** The one Settings tab: a function's settings when the page is a function, else the project pages. */
const SettingsApp = () => {
  const { data: workspace } = useWorkspace();
  const page = useSettingsNav((state) => state.page);
  if (page.kind === "function") return <FunctionSettings key={page.functionId} functionId={page.functionId} codePath={functionPathIn(workspace, page.functionId)} />;
  return <ProjectSettings />;
};

/** The `settings` editor kind: the Settings tab, or a middleware's settings by the tab's target. */
export const SettingsEditorTab = ({ tab }: Readonly<IEditorTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const subject = settingsSubject(tab.target);
  if (subject?.kind === "middleware") return <MiddlewareFileSettings key={subject.name} name={subject.name} />;
  if (!subject) return <div className="wb-editor-empty">{t("SETTINGS_TAB.NO_SETTINGS")}</div>;
  return <SettingsApp />;
};

/** Where `functions.openSettings` goes: home, a function (its id or one of its files), or a middleware file's own tab. */
const openFrom = (arg: unknown) => {
  const nav = useSettingsNav.getState();
  if (typeof arg === "string") {
    const subject = settingsSubject(arg);
    if (subject?.kind === "middleware") {
      openSettingsTab(arg);
      return;
    }
    if (subject?.kind === "function") nav.go(functionPage(subject.name));
    else nav.home();
  } else if (arg && typeof arg === "object" && "functionId" in arg && typeof arg.functionId === "string") {
    nav.go(functionPage(arg.functionId));
  } else {
    nav.home();
  }
  openSettingsTab(SETTINGS_TAB_TARGET);
};

/** Registers the settings editor and its command; returns a function that removes them. */
export const registerSettingsEditor = () => {
  const removers = [
    registerEditorKind({
      id: "settings",
      title: (tab) => {
        const subject = settingsSubject(tab.target);
        return subject?.kind === "app" || !subject
          ? tStatic(FUNCTION_APP_MODULE, "WORKBENCH.SETTINGS")
          : tStatic(FUNCTION_APP_MODULE, "WORKBENCH.SETTINGS_TAB", { name: subject.name });
      },
      component: SettingsEditorTab,
    }),
    registerCommand(OPEN_SETTINGS_COMMAND, openFrom),
  ];
  return () => removers.forEach((remove) => remove());
};

/**
 * Registers `functions.openConfig` (the deploy review's "Fix"): closes the deploy dialog and opens Settings on
 * Project · Config & secrets, where every value that is not set can be added.
 */
export const useOpenConfigCommand = () => {
  useEffect(
    () =>
      registerCommand(OPEN_CONFIG_COMMAND, () => {
        useDeployDialog.getState().close();
        useSettingsNav.getState().go(HOME_PAGE);
        openSettingsTab(SETTINGS_TAB_TARGET);
      }),
    [],
  );
};
