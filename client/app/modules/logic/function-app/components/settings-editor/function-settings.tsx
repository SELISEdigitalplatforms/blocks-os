import { useMemo, type ReactNode } from "react";
import { KeyRound, Layers, Package, Pause, ScrollText, Trash2, Zap } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { missingPackages } from "@/modules/logic/function-app/components/detail/packages-panel";
import { useAutoSavedSettings } from "@/modules/logic/function-app/components/settings-editor/hooks/use-auto-saved-settings";
import { useConfigStatus } from "@/modules/logic/function-app/components/settings-editor/hooks/use-config-status";
import { functionReads } from "@/modules/logic/function-app/components/settings-editor/model/code-reads";
import { triggersOf } from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import { ConfigSection, type IConfigRow } from "@/modules/logic/function-app/components/settings-editor/sections/config-section";
import { DangerSection } from "@/modules/logic/function-app/components/settings-editor/sections/danger-section";
import { LiveLogsSection } from "@/modules/logic/function-app/components/settings-editor/sections/live-logs-section";
import { MiddlewareSection, shownFor } from "@/modules/logic/function-app/components/settings-editor/sections/middleware-section";
import { PauseSection } from "@/modules/logic/function-app/components/settings-editor/sections/pause-section";
import { PackagesSection } from "@/modules/logic/function-app/components/settings-editor/sections/packages-section";
import { TriggerSection } from "@/modules/logic/function-app/components/settings-editor/sections/trigger-section";
import { useSettingsSection, type FunctionSettingsSection } from "@/modules/logic/function-app/components/settings-editor/settings-section-store";
import { SettingsLayout, type ISettingsMenuItem } from "@/modules/logic/function-app/components/settings-editor/settings-layout";
import { useAppModel } from "@/modules/logic/function-app/hooks/use-app-model";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { usePackageList } from "@/modules/logic/function-app/hooks/use-package-list";
import { MIDDLEWARE_PHASES, type IFunctionEntry, type IFunctionSettings, type IMiddlewareEntry } from "@/modules/logic/function-app/types/settings.types";
import { runsFor, sortMiddleware } from "@/modules/logic/function-app/utils/middleware-match";
import { parseFunctionSettings, serializeSettings, toFunctionEntry } from "@/modules/logic/function-app/utils/settings-files";
import { functionSettingsFile, middlewareFile } from "@/modules/logic/function-app/utils/workspace";

type Section = FunctionSettingsSection;

type Translate = (key: string, options?: Record<string, string | number>) => string;

const parse = (text: string | undefined) => parseFunctionSettings(text);

/** The config and secret rows of the function, with their status once it loads. */
const useConfigRows = (codePath: string, sharedPaths: readonly string[], snapshot: ReadonlyMap<string, string>) => {
  const sharedKey = sharedPaths.join("|");
  // eslint-disable-next-line react-hooks/exhaustive-deps -- sharedKey stands for sharedPaths (a new array each render).
  const reads = useMemo(() => functionReads(codePath, sharedPaths, snapshot), [codePath, sharedKey, snapshot]);
  const status = useConfigStatus(
    reads.config.map((read) => read.name),
    reads.secrets.map((read) => read.name),
  );
  const rows: IConfigRow[] = [
    ...reads.config.map(({ name, from }) => ({ name, from, kind: "config" as const, isSet: status.data ? (status.data.config[name]?.set ?? false) : null })),
    ...reads.secrets.map(({ name, from }) => ({
      name,
      from,
      kind: "secret" as const,
      isSet: status.data ? (status.data.secrets[name]?.set ?? false) : null,
      reason: status.data?.secrets[name]?.reason,
    })),
  ];
  return { rows, isError: status.isError };
};

/** `init.ts` and the middleware that run for the function (rules match, not skipped), in run order: they read config too. */
const sharedCodePaths = (fn: IFunctionEntry, middleware: readonly IMiddlewareEntry[]) => [
  WORKSPACE_PATHS.INIT,
  ...sortMiddleware(middleware.filter((entry) => runsFor(entry, fn))).map((entry) => middlewareFile(entry.name)),
];

const triggerStatus = (settings: IFunctionSettings, t: Translate) => {
  const triggers = triggersOf(settings);
  if (triggers.includes("http")) return t("SETTINGS_TAB.WEB_SHORT");
  if (triggers.includes("action")) return t("SETTINGS_TAB.EVENT_SHORT");
  if (triggers.includes("schedule")) return t("SETTINGS_TAB.SCHEDULE_SHORT");
  return t("SETTINGS_TAB.OFF");
};

/** The settings tab of one function: Trigger, Middleware, Config & secrets, Packages, Live logs, Pause, Danger zone. */
export const FunctionSettings = ({ functionId, codePath }: Readonly<{ functionId: string; codePath: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const section = useSettingsSection((state) => state.sections[functionId] ?? "trigger");
  const showSection = useSettingsSection((state) => state.show);
  const { workspace, snapshot, functions, activeMiddleware } = useAppModel();
  const settingsPath = functionSettingsFile(functionId);
  const draft = useAutoSavedSettings<IFunctionSettings>(settingsPath, snapshot.get(settingsPath), parse, serializeSettings);
  const { packages } = usePackageList();
  const { data: appSettings } = useFunctionAppSettings();
  const paused = appSettings?.pausedFunctions.includes(functionId) ?? false;
  const code = snapshot.get(codePath) ?? "";
  const missing = missingPackages(code, packages).length;
  const fn = toFunctionEntry(functionId, draft.value);
  const config = useConfigRows(codePath, sharedCodePaths(fn, activeMiddleware), snapshot);
  const notSet = config.rows.filter((row) => row.isSet === false).length;
  const used = new Set(MIDDLEWARE_PHASES.flatMap((phase) => shownFor(activeMiddleware, fn, phase)).filter((entry) => !fn.skipMiddleware.includes(entry.name)).map((entry) => entry.name));

  const items: ISettingsMenuItem[] = [
    { id: "trigger", label: t("SETTINGS_TAB.TRIGGER"), icon: Zap, status: { text: triggerStatus(draft.value, t), tone: "plain" }, keywords: ["http", "route", "schedule", "cron", "action", "role", "permission", "access", "signed-in", "public"] },
    { id: "middleware", label: t("SETTINGS_TAB.MIDDLEWARE"), icon: Layers, status: { text: String(used.size), tone: "plain" }, keywords: ["tags", "order", "skip"] },
    {
      id: "config",
      label: t("SETTINGS_TAB.CONFIG"),
      icon: KeyRound,
      status: notSet > 0 ? { text: t("SETTINGS_TAB.N_NOT_SET", { count: notSet }), tone: "warn" } : { text: String(config.rows.length), tone: "plain" },
      keywords: ["secret", "config", "env"],
    },
    {
      id: "packages",
      label: t("SETTINGS_TAB.PACKAGES"),
      icon: Package,
      status: missing > 0 ? { text: t("SETTINGS_TAB.N_MISSING", { count: missing }), tone: "error" } : undefined,
      keywords: ["npm", "import", "version"],
    },
    { id: "logs", label: t("LIVE_LOGS.TITLE"), icon: ScrollText, keywords: ["logs", "live", "stream", "console", "output"] },
    {
      id: "pause",
      label: t("SETTINGS_TAB.PAUSE"),
      icon: Pause,
      status: paused ? { text: t("SETTINGS_TAB.PAUSED_SHORT"), tone: "warn" } : undefined,
      keywords: ["pause", "resume", "stop", "503"],
    },
    { id: "danger", label: t("SETTINGS_TAB.DANGER"), icon: Trash2, danger: true, keywords: ["delete", "remove"] },
  ];

  const sectionProps = { functionId, settings: draft.value, onChange: draft.patch };
  const body: Record<Section, () => ReactNode> = {
    trigger: () => <TriggerSection {...sectionProps} />,
    middleware: () => <MiddlewareSection {...sectionProps} context={{ workspace, snapshot, all: activeMiddleware, functions }} />,
    config: () => <ConfigSection rows={config.rows} isError={config.isError} />,
    packages: () => <PackagesSection code={code} />,
    logs: () => <LiveLogsSection key={functionId} functionId={functionId} />,
    pause: () => <PauseSection functionId={functionId} />,
    danger: () => <DangerSection functionId={functionId} codePath={codePath} settingsPath={settingsPath} workspace={workspace} />,
  };

  return (
    <SettingsLayout name={functionId} items={items} active={section} onSelect={(id) => showSection(functionId, id as Section)}>
      {body[section]()}
    </SettingsLayout>
  );
};
