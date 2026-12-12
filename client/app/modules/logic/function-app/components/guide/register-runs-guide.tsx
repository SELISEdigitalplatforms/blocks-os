import { Activity, BookOpen, CircleAlert, Inbox, ScrollText, Search } from "lucide-react";
import { tStatic } from "@seliseblocks/genesis-os";
import { CtxReferenceEditor } from "@/modules/logic/function-app/components/guide/ctx-reference-editor";
import { ExamplePreviewEditor } from "@/modules/logic/function-app/components/guide/example-preview-editor";
import { ExamplesEditor } from "@/modules/logic/function-app/components/guide/examples-editor";
import { GuideLimitsEditor } from "@/modules/logic/function-app/components/guide/guide-limits-editor";
import { GuideStartEditor } from "@/modules/logic/function-app/components/guide/guide-start-editor";
import { GUIDE_EXAMPLES_TARGET, GUIDE_START_TARGET, GUIDE_TABS } from "@/modules/logic/function-app/components/guide/guide-tabs";
import { GuideView } from "@/modules/logic/function-app/components/guide/guide-view";
import { trackLastFile } from "@/modules/logic/function-app/components/guide/insert-at-cursor";
import { StorageStatusItem } from "@/modules/logic/function-app/components/limits/storage-notice";
import { AppLogPanel } from "@/modules/logic/function-app/components/app-log/app-log-panel";
import { EventsPanel } from "@/modules/logic/function-app/components/events/events-panel";
import { EventsBadge, EventsStatusItem, WaitingStatusItem } from "@/modules/logic/function-app/components/inbox-signals/inbox-signals";
import { ProblemsPanel } from "@/modules/logic/function-app/components/problems/problems-panel";
import { ProblemsBadge, ProblemsStatusItem } from "@/modules/logic/function-app/components/problems/problems-status-item";
import { RunsPanel } from "@/modules/logic/function-app/components/runs-panel/runs-panel";
import { SearchView } from "@/modules/logic/function-app/components/search-view/search-view";
import { GUIDE_VIEW, SEARCH_VIEW } from "@/modules/logic/function-app/components/workbench/builtins/register-builtins";
import { PROBLEMS_VIEW } from "@/modules/logic/function-app/components/workbench/builtins/status-items";
import {
  openEditor,
  registerCommand,
  registerEditorKind,
  registerStatusItem,
  registerView,
  runCommand,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";
import { toolPage } from "@/modules/logic/function-app/components/workbench/parts/tool-page";
import { TOOL_TABS } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { exampleById } from "@/modules/logic/function-app/constants/guide-examples";

const showGuideAnd = (open: () => void) => () => {
  runCommand(WORKBENCH_COMMANDS.SHOW_VIEW, GUIDE_VIEW);
  open();
};

const toolTitle = (key: string) => () => tStatic(FUNCTION_APP_MODULE, key);

/**
 * Registers the Runs, Events, Logs, Problems, Search and Guide features in the workbench: the activity bar items (Search,
 * Problems and Guide side bar views; Runs, Events and Logs tools that open as editor tabs), their badges, the status bar
 * items (problems, events that need you, waiting, storage), the guide editor kinds and the Get started / Browse examples
 * commands. Call it where the shell registers its own parts; returns what removes them.
 */
export const registerRunsAndGuide = () => {
  const stopTracking = trackLastFile();
  const removers = [
    registerView({ id: SEARCH_VIEW, order: 20, titleKey: "WORKBENCH.VIEW_SEARCH", icon: Search, shortcut: "Ctrl+Shift+F", component: SearchView }),
    registerView({ id: TOOL_TABS.RUNS, order: 40, titleKey: "WORKBENCH.VIEW_RUNS", icon: Activity, shortcut: "Ctrl+J", tool: TOOL_TABS.RUNS }),
    registerView({ id: TOOL_TABS.EVENTS, order: 50, titleKey: "WORKBENCH.VIEW_EVENTS", icon: Inbox, tool: TOOL_TABS.EVENTS, badge: EventsBadge }),
    registerView({ id: TOOL_TABS.LOGS, order: 60, titleKey: "WORKBENCH.VIEW_LOGS", icon: ScrollText, tool: TOOL_TABS.LOGS }),
    registerView({ id: PROBLEMS_VIEW, order: 70, titleKey: "WORKBENCH.VIEW_PROBLEMS", icon: CircleAlert, component: ProblemsPanel, badge: ProblemsBadge }),
    registerView({ id: GUIDE_VIEW, order: 80, titleKey: "WORKBENCH.VIEW_GUIDE", icon: BookOpen, component: GuideView }),

    registerEditorKind({ id: TOOL_TABS.RUNS, title: toolTitle("WORKBENCH.VIEW_RUNS"), icon: Activity, tool: true, component: toolPage(RunsPanel) }),
    registerEditorKind({ id: TOOL_TABS.EVENTS, title: toolTitle("WORKBENCH.VIEW_EVENTS"), icon: Inbox, tool: true, component: toolPage(EventsPanel) }),
    registerEditorKind({ id: TOOL_TABS.LOGS, title: toolTitle("WORKBENCH.VIEW_LOGS"), icon: ScrollText, tool: true, component: toolPage(AppLogPanel) }),

    registerStatusItem({ id: "events", side: "left", order: 30, component: EventsStatusItem }),
    registerStatusItem({ id: "waiting", side: "left", order: 40, component: WaitingStatusItem }),
    registerStatusItem({ id: "problems", side: "right", order: 10, component: ProblemsStatusItem }),
    registerStatusItem({ id: "storage", side: "right", order: 50, component: StorageStatusItem }),

    registerEditorKind({ id: GUIDE_TABS.START, title: () => tStatic(FUNCTION_APP_MODULE, "GUIDE.START_TAB"), component: GuideStartEditor }),
    registerEditorKind({ id: GUIDE_TABS.REFERENCE, title: () => tStatic(FUNCTION_APP_MODULE, "GUIDE.REFERENCE_TAB"), component: CtxReferenceEditor }),
    registerEditorKind({ id: GUIDE_TABS.LIMITS, title: () => tStatic(FUNCTION_APP_MODULE, "LIMITS.GUIDE_TAB"), component: GuideLimitsEditor }),
    registerEditorKind({ id: GUIDE_TABS.EXAMPLES, title: () => tStatic(FUNCTION_APP_MODULE, "GUIDE.EXAMPLES"), component: ExamplesEditor }),
    registerEditorKind({
      id: GUIDE_TABS.PREVIEW,
      title: (tab) => tStatic(FUNCTION_APP_MODULE, "GUIDE.PREVIEW_TAB", { title: exampleById(tab.target)?.title ?? tab.target }),
      component: ExamplePreviewEditor,
    }),

    registerCommand(WORKBENCH_COMMANDS.GET_STARTED, showGuideAnd(() => openEditor(GUIDE_TABS.START, GUIDE_START_TARGET))),
    registerCommand(WORKBENCH_COMMANDS.BROWSE_EXAMPLES, showGuideAnd(() => openEditor(GUIDE_TABS.EXAMPLES, GUIDE_EXAMPLES_TARGET))),
  ];
  return () => {
    stopTracking();
    removers.forEach((remove) => remove());
  };
};
