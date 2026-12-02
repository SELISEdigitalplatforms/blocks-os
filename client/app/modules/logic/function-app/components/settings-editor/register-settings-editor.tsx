import { tStatic, useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { FunctionSettings } from "@/modules/logic/function-app/components/settings-editor/function-settings";
import { MiddlewareFileSettings } from "@/modules/logic/function-app/components/settings-editor/middleware-file-settings";
import {
  openSettingsTab,
  registerCommand,
  registerEditorKind,
  type IEditorTabProps,
} from "@/modules/logic/function-app/components/workbench/extensions";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { activeTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import {
  functionIdOf,
  functionIdOfSettings,
  functionPathIn,
  middlewareNameOf,
  middlewareNameOfSettings,
} from "@/modules/logic/function-app/utils/workspace";

/** Opens the settings tab of the focused function or middleware file (Ctrl+, and the editor's ⚙ button). */
export const OPEN_SETTINGS_COMMAND = "functions.openSettings";

/** What a settings tab is for: a function or a middleware, by its code file or its settings file. */
export const settingsSubject = (target: string): { kind: "function" | "middleware"; name: string } | null => {
  const functionId = functionIdOf(target) ?? functionIdOfSettings(target);
  if (functionId) return { kind: "function", name: functionId };
  const middleware = middlewareNameOf(target) ?? middlewareNameOfSettings(target);
  return middleware ? { kind: "middleware", name: middleware } : null;
};

/** The `settings` editor kind: a function's settings or a middleware's settings, by the tab's target. */
export const SettingsEditorTab = ({ tab }: Readonly<IEditorTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const subject = settingsSubject(tab.target);
  if (!subject) return <div className="wb-editor-empty">{t("SETTINGS_TAB.NO_SETTINGS")}</div>;
  if (subject.kind === "middleware") return <MiddlewareFileSettings key={subject.name} name={subject.name} />;
  return <FunctionSettings key={subject.name} functionId={subject.name} codePath={functionPathIn(workspace, subject.name)} />;
};

const openForActiveFile = () => {
  const tab = activeTab(useEditorStore.getState().layout);
  if (tab?.kind === "file" && settingsSubject(tab.target)) openSettingsTab(tab.target);
};

/** Registers the settings editor and its command; returns a function that removes them. */
export const registerSettingsEditor = () => {
  const removers = [
    registerEditorKind({
      id: "settings",
      title: (tab) => tStatic(FUNCTION_APP_MODULE, "WORKBENCH.SETTINGS_TAB", { name: settingsSubject(tab.target)?.name ?? tab.target }),
      component: SettingsEditorTab,
    }),
    registerCommand(OPEN_SETTINGS_COMMAND, openForActiveFile),
  ];
  return () => removers.forEach((remove) => remove());
};
