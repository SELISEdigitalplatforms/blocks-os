import { type ReactNode } from "react";
import { ArrowLeft, Gauge, Layers, Pause, Replace, Trash2, Zap } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useAutoSavedSettings } from "@/modules/logic/function-app/components/settings-editor/hooks/use-auto-saved-settings";
import { triggersOf } from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import { DangerSection } from "@/modules/logic/function-app/components/settings-editor/sections/danger-section";
import { LimitsSection } from "@/modules/logic/function-app/components/settings-editor/sections/limits-section";
import { MiddlewareSection, shownFor } from "@/modules/logic/function-app/components/settings-editor/sections/middleware-section";
import { PauseSection } from "@/modules/logic/function-app/components/settings-editor/sections/pause-section";
import { TriggerSection } from "@/modules/logic/function-app/components/settings-editor/sections/trigger-section";
import { UsesSection } from "@/modules/logic/function-app/components/settings-editor/sections/uses-section";
import { functionPage, useSettingsNav, type FunctionSettingsSection } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";
import { SettingsLayout, type ISettingsMenuItem } from "@/modules/logic/function-app/components/settings-editor/settings-layout";
import { useAppModel } from "@/modules/logic/function-app/hooks/use-app-model";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useProjectConfig } from "@/modules/logic/function-app/hooks/use-project-config";
import { MIDDLEWARE_PHASES, type IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";
import { parseFunctionSettings, serializeSettings, toFunctionEntry } from "@/modules/logic/function-app/utils/settings-files";
import { functionSettingsFile } from "@/modules/logic/function-app/utils/workspace";

type Section = FunctionSettingsSection;

type Translate = (key: string, options?: Record<string, string | number>) => string;

const parse = (text: string | undefined) => parseFunctionSettings(text);

const triggerStatus = (settings: IFunctionSettings, t: Translate) => {
  const triggers = triggersOf(settings);
  if (triggers.includes("http")) return t("SETTINGS_TAB.WEB_SHORT");
  if (triggers.includes("action")) return t("SETTINGS_TAB.EVENT_SHORT");
  if (triggers.includes("schedule")) return t("SETTINGS_TAB.SCHEDULE_SHORT");
  return t("SETTINGS_TAB.OFF");
};

/** The "← All functions" link and the name switcher at the top of one function's menu. */
const FunctionMenuHead = ({ functionId, section }: Readonly<{ functionId: string; section: Section }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const go = useSettingsNav((state) => state.go);
  const { functions } = useAppModel();
  return (
    <div className="se-menu-head">
      <button type="button" className="se-link se-row w-fit" onClick={() => go({ kind: "functions" })}>
        <ArrowLeft size={13} aria-hidden />
        <span>{t("SETTINGS_TAB.BACK_TO_FUNCTIONS")}</span>
      </button>
      <select className="se-select se-mono" aria-label={t("SETTINGS_TAB.SWITCH_FUNCTION")} value={functionId} onChange={(event) => go(functionPage(event.target.value, section))}>
        {!functions.some((fn) => fn.id === functionId) && <option value={functionId}>{functionId}</option>}
        {functions.map((fn) => (
          <option key={fn.id} value={fn.id}>
            {fn.id}
          </option>
        ))}
      </select>
    </div>
  );
};

/**
 * One function's settings (Settings › Functions › name): Trigger, Middleware, Uses, Limits, Pause, Danger zone. Project
 * things (config, secrets, packages, live logs) are not here: Uses shows what the function reads and links to them.
 */
export const FunctionSettings = ({ functionId, codePath }: Readonly<{ functionId: string; codePath: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const page = useSettingsNav((state) => state.page);
  const go = useSettingsNav((state) => state.go);
  const section: Section = page.kind === "function" && page.functionId === functionId ? page.section : "trigger";
  const { workspace, snapshot, functions, activeMiddleware } = useAppModel();
  const settingsPath = functionSettingsFile(functionId);
  const draft = useAutoSavedSettings<IFunctionSettings>(settingsPath, snapshot.get(settingsPath), parse, serializeSettings);
  const { data: appSettings } = useFunctionAppSettings();
  const paused = appSettings?.pausedFunctions.includes(functionId) ?? false;
  const fn = toFunctionEntry(functionId, draft.value);
  const notSet = useProjectConfig().notSetFor(functionId);
  const used = new Set(MIDDLEWARE_PHASES.flatMap((phase) => shownFor(activeMiddleware, fn, phase)).filter((entry) => !fn.skipMiddleware.includes(entry.name)).map((entry) => entry.name));

  const items: ISettingsMenuItem[] = [
    { id: "trigger", label: t("SETTINGS_TAB.TRIGGER"), icon: Zap, status: { text: triggerStatus(draft.value, t), tone: "plain" }, keywords: ["http", "route", "schedule", "cron", "action", "role", "permission", "access", "signed-in", "public"] },
    { id: "middleware", label: t("SETTINGS_TAB.MIDDLEWARE"), icon: Layers, status: { text: String(used.size), tone: "plain" }, keywords: ["tags", "order", "skip"] },
    {
      id: "uses",
      label: t("SETTINGS_TAB.USES"),
      icon: Replace,
      status: notSet > 0 ? { text: t("SETTINGS_TAB.N_NOT_SET", { count: notSet }), tone: "warn" } : undefined,
      keywords: ["config", "secret", "package", "npm", "import", "env", "reads"],
    },
    { id: "limits", label: t("SETTINGS_TAB.LIMITS"), icon: Gauge, keywords: ["body", "size", "rate", "limit", "requests", "minute"] },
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
    uses: () => <UsesSection functionId={functionId} />,
    limits: () => <LimitsSection key={functionId} settings={draft.value} onChange={draft.patch} />,
    pause: () => <PauseSection functionId={functionId} />,
    danger: () => <DangerSection functionId={functionId} codePath={codePath} settingsPath={settingsPath} workspace={workspace} />,
  };
  const current = items.find((item) => item.id === section);

  return (
    <SettingsLayout
      crumbs={[t("SETTINGS_TAB.SETTINGS"), t("SETTINGS_TAB.FUNCTIONS"), functionId, ...(current ? [current.label] : [])]}
      items={items}
      menuHead={<FunctionMenuHead functionId={functionId} section={section} />}
      active={section}
      onSelect={(id) => go(functionPage(functionId, id as Section))}
    >
      {body[section]()}
    </SettingsLayout>
  );
};
