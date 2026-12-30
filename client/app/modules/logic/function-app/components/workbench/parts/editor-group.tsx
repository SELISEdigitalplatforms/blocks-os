import type { CSSProperties } from "react";
import { ChevronRight, Columns2, Palette, Settings, X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, SETTINGS_TAB_TARGET } from "@/modules/logic/function-app/constants/function-app.constant";
import { CodeEditorTab } from "@/modules/logic/function-app/components/workbench/editors/code-editor-tab";
import { editorKindOf, runCommand, useEditorKinds, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { FileIcon } from "@/modules/logic/function-app/components/workbench/parts/file-icon";
import { TabErrorBoundary } from "@/modules/logic/function-app/components/workbench/parts/tab-error-boundary";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { useEditorStatus } from "@/modules/logic/function-app/components/workbench/state/status-store";
import type { IEditorGroup, IEditorTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { markOf } from "@/modules/logic/function-app/utils/workspace";

const fileName = (path: string) => path.split("/").at(-1) ?? path;

/** The tab label: the file name for code, the registered kind's title for anything else. */
const useTabTitle = () => {
  useEditorKinds();
  return (tab: IEditorTab) => (tab.kind === "file" ? fileName(tab.target) : (editorKindOf(tab.kind)?.title(tab) ?? fileName(tab.target)));
};

interface ITabProps {
  tab: IEditorTab;
  title: string;
  active: boolean;
  groupIndex: number;
}

/** The tab's icon: the file's icon for code, the kind's own icon, else the settings gear. */
const TabIcon = ({ tab }: Readonly<{ tab: IEditorTab }>) => {
  useEditorKinds();
  if (tab.kind === "file") return <FileIcon path={tab.target} />;
  const Icon = editorKindOf(tab.kind)?.icon ?? Settings;
  return <Icon className="h-3.5 w-3.5" aria-hidden="true" />;
};

const Tab = ({ tab, title, active, groupIndex }: Readonly<ITabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const { activate, close } = useEditorStore();
  const dirty = useEditorStatus((state) => tab.kind === "file" && state.dirty.includes(tab.target));
  const file = tab.kind === "file" ? workspace?.files.find((item) => item.path === tab.target) : undefined;
  const mark = file ? markOf(file, workspace?.conflicts ?? []) : null;

  return (
    <div className="wb-tab" data-active={active}>
      <button
        type="button"
        className="wb-tab-open"
        title={tab.kind === "file" ? tab.target : title}
        aria-current={active ? "true" : undefined}
        onClick={() => activate(groupIndex, tab.id)}
      >
        <TabIcon tab={tab} />
        <span>{title}</span>
        {mark && <span className={`wb-mark wb-mark-${mark}`}>{mark}</span>}
      </button>
      <button
        type="button"
        className="wb-tab-close"
        data-dirty={dirty}
        aria-label={dirty ? t("WORKBENCH.CLOSE_UNSAVED", { name: title }) : t("WORKBENCH.CLOSE", { name: title })}
        onClick={() => close(groupIndex, tab.id)}
      >
        {dirty && <span className="wb-dirty-dot" />}
        <X className="wb-close-x h-3.5 w-3.5" />
      </button>
    </div>
  );
};

const Breadcrumbs = ({ tab }: Readonly<{ tab: IEditorTab }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const parts = tab.target.split("/");
  const last = parts.length - 1;
  return (
    <nav className="wb-crumbs" aria-label={t("WORKBENCH.BREADCRUMBS")}>
      {parts.map((part, index) => (
        <span key={parts.slice(0, index + 1).join("/")} className="flex items-center gap-0.5" aria-current={index === last ? "page" : undefined}>
          {index > 0 && <ChevronRight className="h-3 w-3 opacity-70" />}
          {index === last && tab.kind === "file" && <FileIcon path={tab.target} />}
          <span>{part}</span>
        </span>
      ))}
      {tab.kind !== "file" && (
        <span className="flex items-center gap-0.5" aria-current="page">
          <ChevronRight className="h-3 w-3 opacity-70" />
          <span>{t("WORKBENCH.SETTINGS")}</span>
        </span>
      )}
    </nav>
  );
};

/** What the active tab shows: the code editor for files, the registered editor for other kinds (a broken one shows a message, not a crash). */
const TabContent = ({ tab, groupIndex, isActiveGroup }: Readonly<{ tab: IEditorTab; groupIndex: number; isActiveGroup: boolean }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  useEditorKinds();
  if (tab.kind === "file") return <CodeEditorTab key={tab.id} tab={tab} groupIndex={groupIndex} isActiveGroup={isActiveGroup} />;
  const Editor = editorKindOf(tab.kind)?.component;
  if (!Editor) return <div className="wb-editor-empty">{t("WORKBENCH.NO_EDITOR")}</div>;
  return (
    <TabErrorBoundary key={tab.id}>
      <Editor tab={tab} groupIndex={groupIndex} isActiveGroup={isActiveGroup} />
    </TabErrorBoundary>
  );
};

interface IEditorGroupProps {
  group: IEditorGroup;
  index: number;
  focused: boolean;
  style?: CSSProperties;
}

/** One editor group: tabs, title actions (settings, theme, split), breadcrumbs and the active tab's editor. */
export const EditorGroupView = ({ group, index, focused, style }: Readonly<IEditorGroupProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { split, focusGroup } = useEditorStore();
  const setThemePickerOpen = useWorkbenchUi((state) => state.setThemePickerOpen);
  const title = useTabTitle();
  useEditorKinds();
  const active = group.tabs.find((tab) => tab.id === group.activeId) ?? null;
  const settingsOpen = active?.kind === "settings" && active.target === SETTINGS_TAB_TARGET;
  const isTool = !!active && !!editorKindOf(active.kind)?.tool;

  return (
    <div
      className="wb-group"
      data-index={index}
      data-focused={focused}
      style={style}
      onFocusCapture={() => !focused && focusGroup(index)}
      onPointerDownCapture={() => !focused && focusGroup(index)}
    >
      <div className="wb-tabs">
        <div className="wb-tab-list">
          {group.tabs.map((tab) => (
            <Tab key={tab.id} tab={tab} title={title(tab)} active={tab.id === group.activeId} groupIndex={index} />
          ))}
        </div>
        <div className="wb-acts">
          <button
            type="button"
            className="wb-icon-btn"
            title={t("WORKBENCH.OPEN_SETTINGS")}
            aria-label={t("WORKBENCH.OPEN_SETTINGS")}
            aria-pressed={settingsOpen}
            onClick={() => runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS)}
          >
            <Settings className="h-[15px] w-[15px]" />
          </button>
          <button type="button" className="wb-icon-btn" title={t("WORKBENCH.COLOR_THEME")} aria-label={t("WORKBENCH.COLOR_THEME")} onClick={() => setThemePickerOpen(true)}>
            <Palette className="h-[15px] w-[15px]" />
          </button>
          <button type="button" className="wb-icon-btn" title={t("WORKBENCH.SPLIT_RIGHT")} aria-label={t("WORKBENCH.SPLIT_RIGHT")} disabled={!active} onClick={() => active && split(active, isTool)}>
            <Columns2 className="h-[15px] w-[15px]" />
          </button>
        </div>
      </div>
      {active && !settingsOpen && !isTool && <Breadcrumbs tab={active} />}
      {active ? (
        <TabContent tab={active} groupIndex={index} isActiveGroup={focused} />
      ) : (
        <div className="wb-editor-empty">{t("WORKBENCH.NO_OPEN_FILE")}</div>
      )}
    </div>
  );
};
