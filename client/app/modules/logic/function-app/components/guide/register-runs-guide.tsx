import { Activity, BookOpen, Search } from "lucide-react";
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
import { EVENTS_PANEL_TAB } from "@/modules/logic/function-app/components/events/events-store";
import { ProblemsPanel } from "@/modules/logic/function-app/components/problems/problems-panel";
import { ProblemsStatusItem } from "@/modules/logic/function-app/components/problems/problems-status-item";
import { RunsPanel } from "@/modules/logic/function-app/components/runs-panel/runs-panel";
import { RunsView } from "@/modules/logic/function-app/components/runs-panel/runs-view";
import { SearchView } from "@/modules/logic/function-app/components/search-view/search-view";
import {
  openEditor,
  registerCommand,
  registerEditorKind,
  registerPanelTab,
  registerStatusItem,
  registerView,
  runCommand,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { exampleById } from "@/modules/logic/function-app/constants/guide-examples";

const GUIDE_VIEW = "guide";

const showGuideAnd = (open: () => void) => () => {
  runCommand(WORKBENCH_COMMANDS.SHOW_VIEW, GUIDE_VIEW);
  open();
};

/**
 * Registers the Runs, Logs, Problems, Search and Guide features in the workbench: the Search, Runs and Guide side bar
 * views, the RUNS, LOGS, EVENTS and PROBLEMS panel tabs, the problems count and the storage notice in the status bar, the five guide editor kinds and
 * the Get started / Browse examples commands. Call it where the shell registers its own parts; returns what removes them.
 */
export const registerRunsAndGuide = () => {
  const stopTracking = trackLastFile();
  const removers = [
    registerView({ id: "search", order: 20, titleKey: "WORKBENCH.VIEW_SEARCH", icon: Search, component: SearchView }),
    registerView({ id: "runs", order: 40, titleKey: "WORKBENCH.VIEW_RUNS", icon: Activity, component: RunsView }),
    registerView({ id: GUIDE_VIEW, order: 50, titleKey: "WORKBENCH.VIEW_GUIDE", icon: BookOpen, component: GuideView }),

    registerPanelTab({ id: "runs", order: 10, titleKey: "WORKBENCH.PANEL_RUNS", component: RunsPanel }),
    registerPanelTab({ id: "logs", order: 20, titleKey: "WORKBENCH.PANEL_LOGS", component: AppLogPanel }),
    registerPanelTab({ id: EVENTS_PANEL_TAB, order: 25, titleKey: "WORKBENCH.PANEL_EVENTS", component: EventsPanel }),
    registerPanelTab({ id: "problems", order: 30, titleKey: "WORKBENCH.PANEL_PROBLEMS", component: ProblemsPanel }),

    registerStatusItem({ id: "problems", side: "right", order: 40, component: ProblemsStatusItem }),
    registerStatusItem({ id: "storage", side: "right", order: 45, component: StorageStatusItem }),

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
