import { useEffect, useRef, type CSSProperties, type RefObject } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { registerRunsAndGuide } from "@/modules/logic/function-app/components/guide/register-runs-guide";
import { registerSettingsEditor } from "@/modules/logic/function-app/components/settings-editor/register-settings-editor";
import { useOpenConfigCommand } from "@/modules/logic/function-app/hooks/use-open-config-command";
import { registerBuiltins } from "@/modules/logic/function-app/components/workbench/builtins/register-builtins";
import { openFile, runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { ActivityBar } from "@/modules/logic/function-app/components/workbench/parts/activity-bar";
import { EditorArea } from "@/modules/logic/function-app/components/workbench/parts/editor-area";
import { Panel } from "@/modules/logic/function-app/components/workbench/parts/panel";
import { Sash } from "@/modules/logic/function-app/components/workbench/parts/sash";
import { SideBar } from "@/modules/logic/function-app/components/workbench/parts/side-bar";
import { StatusBar } from "@/modules/logic/function-app/components/workbench/parts/status-bar";
import { ThemePicker } from "@/modules/logic/function-app/components/workbench/parts/theme-picker";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import {
  clampPanelHeight,
  clampSideWidth,
  collapsesSide,
  DEFAULT_PREFS,
} from "@/modules/logic/function-app/components/workbench/state/prefs";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { themeCssVars } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import { useFnRulesSync } from "@/modules/logic/function-app/hooks/use-fn-rules";
import "@/modules/logic/function-app/components/workbench/workbench.css";

const ACTIVITY_BAR_WIDTH = 44;

interface IWorkbenchProps {
  /** A file to open first (e.g. from a `?file=` link). */
  initialFile?: string | null;
  className?: string;
}

/** Ctrl/Cmd+B hides the side bar, Ctrl/Cmd+J the panel and Ctrl/Cmd+, opens Settings, while focus is inside the workbench (VS Code keys). */
const useShortcuts = (root: RefObject<HTMLElement | null>) => {
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (!(event.ctrlKey || event.metaKey) || !root.current?.contains(document.activeElement)) return;
      const key = event.key.toLowerCase();
      if (key === ",") {
        event.preventDefault();
        runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS);
      }
      if (key === "j") {
        event.preventDefault();
        runCommand(WORKBENCH_COMMANDS.TOGGLE_PANEL);
      }
      if (key === "b") {
        event.preventDefault();
        const { prefs, update } = useWorkbenchPrefs.getState();
        update({ sideCollapsed: !prefs.sideCollapsed });
      }
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [root]);
};

/**
 * The Functions workbench (VS Code style): activity bar, side bar, editor groups, bottom panel and status bar, with
 * resizable parts remembered per person. Views, panel tabs, status items, editor kinds and commands come from the
 * registries in `extensions.ts`; the shell registers placeholders that features replace.
 */
export const Workbench = ({ initialFile = null, className }: Readonly<IWorkbenchProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const userId = useAuthStore((state) => state.user?.sub ?? null);
  const { prefs, load, update } = useWorkbenchPrefs();
  const { panelMaximized, themePickerOpen } = useWorkbenchUi();
  const { theme } = useWorkbenchTheme();
  const root = useRef<HTMLElement>(null);
  const body = useRef<HTMLDivElement>(null);
  const main = useRef<HTMLDivElement>(null);
  const start = useRef({ side: prefs.sideWidth, panel: prefs.panelHeight });
  useShortcuts(root);
  useOpenConfigCommand();
  useFnRulesSync();

  useEffect(() => {
    const removers = [registerBuiltins(), registerSettingsEditor(), registerRunsAndGuide()];
    return () => removers.forEach((remove) => remove());
  }, []);
  useEffect(() => load(userId), [load, userId]);

  // Each visit starts with no tabs (files of another environment must not stay open), then opens the linked file.
  useEffect(() => {
    useEditorStore.getState().reset();
    if (initialFile) openFile(initialFile);
  }, [initialFile]);

  const dragSide = (delta: number) => {
    const total = (body.current?.getBoundingClientRect().width ?? 0) - ACTIVITY_BAR_WIDTH;
    const width = start.current.side + delta;
    if (collapsesSide(width)) {
      update({ sideCollapsed: true });
      return;
    }
    update({ sideCollapsed: false, sideWidth: total > 0 ? clampSideWidth(width, total) : width });
  };

  const dragPanel = (delta: number) => {
    const total = main.current?.getBoundingClientRect().height ?? 0;
    const height = start.current.panel - delta;
    update({ panelHeight: total > 0 ? clampPanelHeight(height, total) : height });
  };

  const showEditors = !(panelMaximized && !prefs.panelHidden);
  const style = { ...themeCssVars(theme), colorScheme: theme.group === "dark" || theme.id === "hcd" ? "dark" : "light" } as CSSProperties;

  return (
    <section ref={root} tabIndex={-1} className={`wb ${className ?? ""}`} style={style} data-theme={theme.id} aria-label={t("WORKBENCH.LABEL")}>
      <div ref={body} className="wb-body">
        <ActivityBar />
        {!prefs.sideCollapsed && (
          <>
            <SideBar style={{ width: prefs.sideWidth }} />
            <Sash
              orientation="vertical"
              label={t("WORKBENCH.RESIZE_SIDE")}
              onDragStart={() => {
                start.current.side = prefs.sideWidth;
              }}
              onDrag={dragSide}
              onReset={() => update({ sideWidth: DEFAULT_PREFS.sideWidth })}
            />
          </>
        )}
        <div ref={main} className="wb-main">
          {showEditors && <EditorArea />}
          {!prefs.panelHidden && (
            <>
              {showEditors && (
                <Sash
                  orientation="horizontal"
                  label={t("WORKBENCH.RESIZE_PANEL")}
                  onDragStart={() => {
                    start.current.panel = prefs.panelHeight;
                  }}
                  onDrag={dragPanel}
                  onReset={() => update({ panelHeight: DEFAULT_PREFS.panelHeight })}
                />
              )}
              <Panel style={panelMaximized ? undefined : { height: prefs.panelHeight }} />
            </>
          )}
        </div>
      </div>
      <StatusBar />
      {themePickerOpen && <ThemePicker />}
    </section>
  );
};
