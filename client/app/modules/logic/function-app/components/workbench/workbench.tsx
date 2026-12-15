import { useEffect, useRef, type CSSProperties, type RefObject } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { useAuthStore, useProjectStore } from "@seliseblocks/genesis-os/store";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { registerRunsAndGuide } from "@/modules/logic/function-app/components/guide/register-runs-guide";
import { registerSettingsEditor } from "@/modules/logic/function-app/components/settings-editor/register-settings-editor";
import { useOpenConfigCommand } from "@/modules/logic/function-app/hooks/use-open-config-command";
import { registerBuiltins, SEARCH_VIEW } from "@/modules/logic/function-app/components/workbench/builtins/register-builtins";
import { SOURCE_CONTROL_VIEW } from "@/modules/logic/function-app/components/workbench/builtins/status-items";
import { openFile, openTool, runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { ActivityBar } from "@/modules/logic/function-app/components/workbench/parts/activity-bar";
import { EditorArea } from "@/modules/logic/function-app/components/workbench/parts/editor-area";
import { Sash } from "@/modules/logic/function-app/components/workbench/parts/sash";
import { SideBar } from "@/modules/logic/function-app/components/workbench/parts/side-bar";
import { StatusBar } from "@/modules/logic/function-app/components/workbench/parts/status-bar";
import { ThemePicker } from "@/modules/logic/function-app/components/workbench/parts/theme-picker";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { layoutOf, readLayout, restorableTabs, writeLayout } from "@/modules/logic/function-app/components/workbench/state/layout-memory";
import { clampSideWidth, collapsesSide, DEFAULT_PREFS } from "@/modules/logic/function-app/components/workbench/state/prefs";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { isSideVisible, setSideVisible, showView, useSideVisible } from "@/modules/logic/function-app/components/workbench/state/side-bar";
import { TOOL_TABS } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { themeCssVars } from "@/modules/logic/function-app/components/workbench/state/themes";
import { EXPLORER_VIEW, useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import { useFnRulesSync } from "@/modules/logic/function-app/hooks/use-fn-rules";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { presentFiles } from "@/modules/logic/function-app/utils/workspace";
import "@/modules/logic/function-app/components/workbench/workbench.css";

const ACTIVITY_BAR_WIDTH = 44;

/** Below this width the side bar no longer sits beside the editor: it opens over it when asked for. */
export const NARROW_WIDTH = 720;

/** Ctrl/Cmd+Shift+<key> shows a side bar view (VS Code keys). */
const VIEW_KEYS: Readonly<Record<string, string>> = { e: EXPLORER_VIEW, f: SEARCH_VIEW, g: SOURCE_CONTROL_VIEW };

interface IWorkbenchProps {
  /** A file to open first (e.g. from a `?file=` link). */
  initialFile?: string | null;
  className?: string;
}

const onShortcut = (event: KeyboardEvent) => {
  const key = event.key.toLowerCase();
  if (event.shiftKey) {
    const view = VIEW_KEYS[key];
    if (!view) return;
    event.preventDefault();
    showView(view);
    return;
  }
  if (key === ",") runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS);
  else if (key === "j") openTool(TOOL_TABS.RUNS);
  else if (key === "b") setSideVisible(!isSideVisible());
  else return;
  event.preventDefault();
};

/** Escape in the side bar of a narrow workbench closes it (it lies over the editor); focus goes back to the workbench. */
const closeOverlaySide = (root: HTMLElement) => {
  const { narrow, narrowSideOpen } = useWorkbenchUi.getState();
  if (!narrow || !narrowSideOpen || !document.activeElement?.closest(".wb-side")) return;
  root.focus();
  setSideVisible(false);
};

/**
 * While focus is inside the workbench (VS Code keys): Ctrl/Cmd+B hides or shows the side bar, Ctrl/Cmd+J opens Runs,
 * Ctrl/Cmd+, opens Settings, Ctrl/Cmd+Shift+E / F / G show Files, Search and Changes; Escape closes a side bar that
 * lies over the editor.
 */
const useShortcuts = (root: RefObject<HTMLElement | null>) => {
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (!root.current?.contains(document.activeElement)) return;
      if (event.key === "Escape") {
        if (!event.defaultPrevented) closeOverlaySide(root.current);
      } else if ((event.ctrlKey || event.metaKey) && !event.altKey) onShortcut(event);
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [root]);
};

/** Marks the workbench narrow while it is narrower than NARROW_WIDTH (no observer in old browsers or tests: never narrow). */
const useNarrow = (root: RefObject<HTMLElement | null>) => {
  useEffect(() => {
    const element = root.current;
    if (!element || globalThis.ResizeObserver === undefined) return undefined;
    const observer = new ResizeObserver((entries) => {
      const width = entries[0]?.contentRect.width ?? 0;
      if (width > 0) useWorkbenchUi.getState().setNarrow(width < NARROW_WIDTH);
    });
    observer.observe(element);
    return () => {
      observer.disconnect();
      useWorkbenchUi.getState().setNarrow(false);
    };
  }, [root]);
};

/**
 * Each visit starts from what this person had open in this project last time (files that still exist, the tools, the
 * Settings home), then opens the linked file. Tabs of another project or environment never carry over. Changes are
 * remembered as they happen; without a project or with blocked storage the workbench just starts empty.
 */
const useRememberedLayout = (initialFile: string | null) => {
  const userId = useAuthStore((state) => state.user?.sub ?? null);
  const project = useProjectStore((state) => state.selectedProject?.tenantId ?? "");
  const { data: workspace } = useWorkspace();
  const files = useRef<ReadonlySet<string>>(new Set());
  useEffect(() => {
    files.current = new Set(presentFiles(workspace).map((file) => file.path));
  }, [workspace]);

  useEffect(() => {
    const remembered = readLayout(userId, project);
    useEditorStore.getState().reset();
    if (remembered) {
      if (remembered.view) useWorkbenchUi.getState().setActiveView(remembered.view);
      useEditorStore.getState().load(restorableTabs(remembered, files.current), remembered.activeId);
    }
    if (initialFile) openFile(initialFile);
  }, [initialFile, userId, project]);

  useEffect(() => {
    if (!project) return undefined;
    const save = () => writeLayout(userId, project, layoutOf(useEditorStore.getState().layout, useWorkbenchUi.getState().activeView));
    const stopEditors = useEditorStore.subscribe(save);
    const stopUi = useWorkbenchUi.subscribe(save);
    return () => {
      stopEditors();
      stopUi();
    };
  }, [userId, project]);
};

/**
 * The Functions workbench (VS Code style): activity bar, side bar, editor groups and a status bar, with a resizable side
 * bar remembered per person. Runs, Events and Logs open as editor tabs, so they can sit beside the code. Views, status
 * items, editor kinds and commands come from the registries in `extensions.ts`; the shell registers placeholders that
 * features replace.
 */
export const Workbench = ({ initialFile = null, className }: Readonly<IWorkbenchProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const userId = useAuthStore((state) => state.user?.sub ?? null);
  const { prefs, load, update } = useWorkbenchPrefs();
  const themePickerOpen = useWorkbenchUi((state) => state.themePickerOpen);
  const narrow = useWorkbenchUi((state) => state.narrow);
  const sideVisible = useSideVisible();
  const { theme } = useWorkbenchTheme();
  const root = useRef<HTMLElement>(null);
  const body = useRef<HTMLDivElement>(null);
  const start = useRef(prefs.sideWidth);
  useShortcuts(root);
  useNarrow(root);
  useOpenConfigCommand();
  useFnRulesSync();

  useEffect(() => {
    const removers = [registerBuiltins(), registerSettingsEditor(), registerRunsAndGuide()];
    return () => removers.forEach((remove) => remove());
  }, []);
  useEffect(() => load(userId), [load, userId]);
  useRememberedLayout(initialFile);

  const dragSide = (delta: number) => {
    const total = (body.current?.getBoundingClientRect().width ?? 0) - ACTIVITY_BAR_WIDTH;
    const width = start.current + delta;
    if (collapsesSide(width)) {
      update({ sideCollapsed: true });
      return;
    }
    update({ sideCollapsed: false, sideWidth: total > 0 ? clampSideWidth(width, total) : width });
  };

  const style = { ...themeCssVars(theme), colorScheme: theme.group === "dark" || theme.id === "hcd" ? "dark" : "light" } as CSSProperties;

  return (
    <section
      ref={root}
      tabIndex={-1}
      className={`wb ${className ?? ""}`}
      style={style}
      data-theme={theme.id}
      data-narrow={narrow}
      aria-label={t("WORKBENCH.LABEL")}
    >
      <div ref={body} className="wb-body">
        <ActivityBar />
        {sideVisible && <SideBar style={{ width: prefs.sideWidth }} />}
        {sideVisible && !narrow && (
          <Sash
            orientation="vertical"
            label={t("WORKBENCH.RESIZE_SIDE")}
            onDragStart={() => {
              start.current = prefs.sideWidth;
            }}
            onDrag={dragSide}
            onReset={() => update({ sideWidth: DEFAULT_PREFS.sideWidth })}
          />
        )}
        <div className="wb-main">
          <EditorArea />
        </div>
      </div>
      <StatusBar />
      {themePickerOpen && <ThemePicker />}
    </section>
  );
};
