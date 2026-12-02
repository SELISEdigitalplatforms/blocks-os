import { useEffect, useRef } from "react";
import { tStatic, useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { FunctionSettings } from "@/modules/logic/function-app/components/settings-editor/function-settings";
import { OPEN_CONFIG_COMMAND } from "@/modules/logic/function-app/components/deploy-dialog/deploy-review";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { codeReads } from "@/modules/logic/function-app/components/settings-editor/model/code-reads";
import { useSettingsSection } from "@/modules/logic/function-app/components/settings-editor/settings-section-store";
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
import { useWorkspaceSnapshot } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";
import {
  functionIdOf,
  functionIds,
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

const missingNames = (value: unknown) =>
  Array.isArray(value) ? value.map((item: { name?: unknown }) => item?.name).filter((name): name is string => typeof name === "string") : [];

/**
 * Registers `functions.openConfig` (the deploy review's "Fix"): closes the deploy dialog and opens the settings tab of
 * the function that reads a missing value (the focused function first) on its Config & secrets section.
 */
export const useOpenConfigCommand = () => {
  const { workspace, snapshot } = useWorkspaceSnapshot();
  const latest = useRef({ workspace, snapshot });
  useEffect(() => {
    latest.current = { workspace, snapshot };
  });

  useEffect(
    () =>
      registerCommand(OPEN_CONFIG_COMMAND, (missing) => {
        const { workspace: copy, snapshot: files } = latest.current;
        const names = missingNames(missing);
        const tab = activeTab(useEditorStore.getState().layout);
        const focused = tab ? settingsSubject(tab.target) : null;
        const ids = functionIds(copy);
        const ordered = focused?.kind === "function" ? [focused.name, ...ids.filter((id) => id !== focused.name)] : ids;
        const reads = (id: string) => {
          const found = codeReads(functionPathIn(copy, id), files);
          return names.some((name) => found.config.includes(name) || found.secrets.includes(name));
        };
        const target = ordered.find(reads) ?? ordered[0];
        if (!target) return;
        useDeployDialog.getState().close();
        useSettingsSection.getState().show(target, "config");
        openSettingsTab(functionPathIn(copy, target));
      }),
    [],
  );
};
