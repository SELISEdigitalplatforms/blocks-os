import type { ReactNode } from "react";
import { Code, Gauge, KeyRound, List, Package, Palette, ScrollText } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { AllFunctionsSection } from "@/modules/logic/function-app/components/settings-editor/sections/all-functions-section";
import { ConfigSection } from "@/modules/logic/function-app/components/settings-editor/sections/config-section";
import { EditorSection } from "@/modules/logic/function-app/components/settings-editor/sections/editor-section";
import { LimitsPlanSection } from "@/modules/logic/function-app/components/settings-editor/sections/limits-plan-section";
import { LiveLogsSection } from "@/modules/logic/function-app/components/settings-editor/sections/live-logs-section";
import { PackagesSection } from "@/modules/logic/function-app/components/settings-editor/sections/packages-section";
import { ThemeSection } from "@/modules/logic/function-app/components/settings-editor/sections/theme-section";
import { SettingsLayout, type ISettingsMenuGroup } from "@/modules/logic/function-app/components/settings-editor/settings-layout";
import { useSettingsNav, type ProjectPage, type SettingsPage } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import { useAppModel } from "@/modules/logic/function-app/hooks/use-app-model";
import { usePackageList } from "@/modules/logic/function-app/hooks/use-package-list";
import { packageUsage } from "@/modules/logic/function-app/hooks/use-packages";
import { useProjectConfig } from "@/modules/logic/function-app/hooks/use-project-config";
import { useProjectLimits } from "@/modules/logic/function-app/hooks/use-project-limits";
import type { StorageLevel } from "@/modules/logic/function-app/types/limits.types";
import { storageLevel } from "@/modules/logic/function-app/utils/limits";

const PLAIN = "plain" as const;

type ProjectId = ProjectPage | "functions" | "theme" | "editor";

const idOf = (page: SettingsPage): ProjectId => {
  if (page.kind === "project") return page.page;
  return page.kind === "function" ? "functions" : page.kind;
};

const pageOf = (id: string): SettingsPage => {
  if (id === "functions" || id === "theme" || id === "editor") return { kind: id };
  return { kind: "project", page: id as ProjectPage };
};

/** The menu note of "Limits & plan" while the storage is nearly full or over its quota. */
const STORAGE_STATUS: Partial<Record<StorageLevel, { key: string; tone: "warn" | "error" }>> = {
  warn: { key: "LIMITS.MENU_STORAGE_WARN", tone: "warn" },
  over: { key: "LIMITS.MENU_STORAGE_OVER", tone: "error" },
};

const BODY: Record<ProjectId, () => ReactNode> = {
  config: () => <ConfigSection />,
  packages: () => <PackagesSection />,
  logs: () => <LiveLogsSection />,
  limits: () => <LimitsPlanSection />,
  functions: () => <AllFunctionsSection />,
  theme: () => <ThemeSection />,
  editor: () => <EditorSection />,
};

/**
 * The Settings tab outside one function: PROJECT (Config & secrets, Packages, Live logs, Limits & plan), FUNCTIONS (All functions) and
 * YOU (Theme), each group saying whom it is for.
 */
export const ProjectSettings = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const page = useSettingsNav((state) => state.page);
  const go = useSettingsNav((state) => state.go);
  const { functions } = useAppModel();
  const project = useProjectConfig();
  const { packages, snapshot } = usePackageList();
  const { theme } = useWorkbenchTheme();
  const formatOnSave = useWorkbenchPrefs((state) => state.prefs.formatOnSave);
  const storageStatus = STORAGE_STATUS[storageLevel(useProjectLimits().data?.storage)];
  const projectLabel = t("SETTINGS_TAB.GROUP_PROJECT");
  const youLabel = t("SETTINGS_TAB.GROUP_YOU");
  const notSet = project.missingConfig.length + project.missingSecrets.length;
  const notAdded = [...packageUsage(snapshot).keys()].filter((name) => !Object.hasOwn(packages, name)).length;

  const groups: ISettingsMenuGroup[] = [
    {
      id: "project",
      label: projectLabel,
      note: t("SETTINGS_TAB.GROUP_PROJECT_NOTE"),
      items: [
        {
          id: "config",
          label: t("SETTINGS_TAB.CONFIG"),
          icon: KeyRound,
          status: notSet > 0 ? { text: t("SETTINGS_TAB.N_NOT_SET", { count: notSet }), tone: "warn" } : undefined,
          keywords: ["secret", "config", "env", "value", "variable"],
        },
        {
          id: "packages",
          label: t("SETTINGS_TAB.PACKAGES"),
          icon: Package,
          status: notAdded > 0 ? { text: t("SETTINGS_TAB.N_MISSING", { count: notAdded }), tone: "error" } : undefined,
          keywords: ["npm", "import", "version", "package.json"],
        },
        { id: "logs", label: t("LIVE_LOGS.TITLE"), icon: ScrollText, status: { text: `● ${t("SETTINGS_TAB.LOGS_ALL")}`, tone: "ok" }, keywords: ["logs", "live", "stream", "console", "output"] },
        {
          id: "limits",
          label: t("LIMITS.TITLE"),
          icon: Gauge,
          status: storageStatus ? { text: t(storageStatus.key), tone: storageStatus.tone } : undefined,
          keywords: ["limits", "plan", "quota", "storage", "timeout", "retention", "instances"],
        },
      ],
    },
    {
      id: "functions",
      label: t("SETTINGS_TAB.GROUP_FUNCTIONS"),
      items: [{ id: "functions", label: t("SETTINGS_TAB.ALL_FUNCTIONS"), icon: List, status: { text: String(functions.length), tone: PLAIN }, keywords: ["function", "trigger", "access", "who can call", "route", "schedule"] }],
    },
    {
      id: "you",
      label: youLabel,
      note: t("SETTINGS_TAB.GROUP_YOU_NOTE"),
      items: [{ id: "theme", label: t("SETTINGS_TAB.THEME"), icon: Palette, status: { text: theme.label, tone: PLAIN }, keywords: ["color", "dark", "light", "editor"] },
        {
          id: "editor",
          label: t("SETTINGS_TAB.EDITOR"),
          icon: Code,
          status: { text: formatOnSave ? t("SETTINGS_TAB.FORMAT_ON_SAVE_ON") : t("SETTINGS_TAB.FORMAT_ON_SAVE_OFF"), tone: PLAIN },
          keywords: ["format", "formatter", "prettier", "save", "indent", "code"],
        },
      ],
    },
  ];

  const active = idOf(page);
  const crumb: Record<ProjectId, string[]> = {
    config: [projectLabel, t("SETTINGS_TAB.CONFIG")],
    packages: [projectLabel, t("SETTINGS_TAB.PACKAGES")],
    logs: [projectLabel, t("LIVE_LOGS.TITLE")],
    limits: [projectLabel, t("LIMITS.TITLE")],
    functions: [t("SETTINGS_TAB.GROUP_FUNCTIONS")],
    theme: [youLabel, t("SETTINGS_TAB.THEME")],
    editor: [youLabel, t("SETTINGS_TAB.EDITOR")],
  };

  return (
    <SettingsLayout crumbs={[t("SETTINGS_TAB.SETTINGS"), ...crumb[active]]} groups={groups} active={active} onSelect={(id) => go(pageOf(id))}>
      {BODY[active]()}
    </SettingsLayout>
  );
};
