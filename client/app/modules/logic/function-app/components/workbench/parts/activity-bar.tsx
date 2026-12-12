import type { KeyboardEvent } from "react";
import { Settings } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, SETTINGS_TAB_TARGET } from "@/modules/logic/function-app/constants/function-app.constant";
import { isSideView, openTool, runCommand, useViews, WORKBENCH_COMMANDS, type IWorkbenchView } from "@/modules/logic/function-app/components/workbench/extensions";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { setSideVisible, useSideVisible } from "@/modules/logic/function-app/components/workbench/state/side-bar";
import { activeTab, tabId } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";

const SETTINGS_SHORTCUT = "Ctrl+,";

/** "Control+Shift+E" for aria-keyshortcuts. */
const ariaKeys = (shortcut?: string) => shortcut?.replace("Ctrl", "Control").replace("+,", "+Comma");

/** Arrow keys move between the icons (Home / End to the first and last), like VS Code's activity bar. */
const moveFocus = (event: KeyboardEvent<HTMLButtonElement>) => {
  const bar = event.currentTarget.closest(".wb-act");
  const items = bar ? [...bar.querySelectorAll<HTMLButtonElement>(".wb-act-item")] : [];
  const at = items.indexOf(event.currentTarget);
  if (at < 0) return;
  const next: Record<string, number> = { ArrowDown: at + 1, ArrowUp: at - 1, Home: 0, End: items.length - 1 };
  const index = next[event.key];
  if (index === undefined) return;
  event.preventDefault();
  items[(index + items.length) % items.length]?.focus();
};

interface IItemProps {
  view: IWorkbenchView;
  pressed: boolean;
  onSelect: () => void;
}

const ActivityItem = ({ view, pressed, onSelect }: Readonly<IItemProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const Icon = view.icon;
  const Badge = view.badge;
  const name = t(view.titleKey);
  return (
    <button
      type="button"
      className="wb-act-item"
      title={view.shortcut ? t("WORKBENCH.WITH_SHORTCUT", { name, keys: view.shortcut }) : name}
      aria-keyshortcuts={ariaKeys(view.shortcut)}
      aria-pressed={pressed}
      data-tool={!isSideView(view)}
      onClick={onSelect}
      onKeyDown={moveFocus}
    >
      <Icon className="h-6 w-6" strokeWidth={1.5} aria-hidden="true" />
      <span className="sr-only">{name}</span>
      {Badge && <Badge />}
    </button>
  );
};

/**
 * The activity bar: one icon per registered view, Settings pinned at the bottom. A side bar view's icon shows that view
 * (clicking the open one again hides the side bar, as in VS Code); a tool's icon (Runs, Events, Logs) opens or focuses
 * its editor tab and is lit while that tab is in focus.
 */
export const ActivityBar = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const views = useViews();
  const { activeView, setActiveView } = useWorkbenchUi();
  const sideVisible = useSideVisible();
  const focused = useEditorStore((state) => activeTab(state.layout)?.id ?? "");
  const settingsActive = focused === tabId("settings", SETTINGS_TAB_TARGET);

  const select = (view: IWorkbenchView) => {
    if (!isSideView(view)) {
      openTool(view.tool);
      return;
    }
    if (view.id === activeView && sideVisible) {
      setSideVisible(false);
      return;
    }
    setActiveView(view.id);
    setSideVisible(true);
  };

  const pressed = (view: IWorkbenchView) => (isSideView(view) ? view.id === activeView && sideVisible : focused.startsWith(`${view.tool}:`));

  return (
    <nav className="wb-act" aria-label={t("WORKBENCH.ACTIVITY_BAR")}>
      {views.map((view) => (
        <ActivityItem key={view.id} view={view} pressed={pressed(view)} onSelect={() => select(view)} />
      ))}
      <span className="wb-act-gap" aria-hidden="true" />
      <button
        type="button"
        className="wb-act-item"
        title={t("WORKBENCH.WITH_SHORTCUT", { name: t("WORKBENCH.SETTINGS"), keys: SETTINGS_SHORTCUT })}
        aria-label={t("WORKBENCH.OPEN_SETTINGS")}
        aria-keyshortcuts={ariaKeys(SETTINGS_SHORTCUT)}
        aria-pressed={settingsActive}
        onClick={() => runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS)}
        onKeyDown={moveFocus}
      >
        <Settings className="h-6 w-6" strokeWidth={1.5} aria-hidden="true" />
      </button>
    </nav>
  );
};
