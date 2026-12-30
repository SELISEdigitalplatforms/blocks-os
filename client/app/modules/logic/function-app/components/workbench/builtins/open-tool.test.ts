import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { showFileHistory } from "@/modules/logic/function-app/components/scm/scm-open";
import { useScmStore } from "@/modules/logic/function-app/components/scm/scm-store";
import { registerBuiltins } from "@/modules/logic/function-app/components/workbench/builtins/register-builtins";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { activeTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { EXPLORER_VIEW, useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";

const focusedTab = () => activeTab(useEditorStore.getState().layout)?.id ?? null;
const view = () => useWorkbenchUi.getState().activeView;

/** Links and buttons written for the old bottom panel pass its tab ids; each must land on the new place. */
describe("Opening a tool by its old panel id", () => {
  let remove: () => void = () => undefined;
  beforeEach(() => {
    remove = registerBuiltins();
    useEditorStore.getState().reset();
    useWorkbenchUi.setState({ activeView: EXPLORER_VIEW, narrow: false });
    useWorkbenchPrefs.getState().update({ sideCollapsed: true });
  });
  afterEach(() => remove());

  it.each(["runs", "events", "logs"])("%s_OpensItsEditorTab", (id) => {
    runCommand(WORKBENCH_COMMANDS.SHOW_PANEL_TAB, id);
    expect(focusedTab()).toBe(`${id}:@project`);
  });

  it("OldAndNewCommandName_AreTheSameCommand", () => {
    expect(WORKBENCH_COMMANDS.SHOW_PANEL_TAB).toBe(WORKBENCH_COMMANDS.OPEN_TOOL);
  });

  it("Problems_ShowsTheProblemsView", () => {
    runCommand(WORKBENCH_COMMANDS.OPEN_TOOL, "problems");
    expect(view()).toBe("problems");
    expect(useWorkbenchPrefs.getState().prefs.sideCollapsed).toBe(false);
    expect(focusedTab()).toBeNull();
  });

  it("Timeline_ShowsChanges", () => {
    runCommand(WORKBENCH_COMMANDS.OPEN_TOOL, "timeline");
    expect(view()).toBe("scm");
  });

  it("UnknownOrMissingId_ChangesNothing", () => {
    runCommand(WORKBENCH_COMMANDS.OPEN_TOOL, "panel-that-was-never");
    runCommand(WORKBENCH_COMMANDS.OPEN_TOOL);
    expect(focusedTab()).toBeNull();
    expect(view()).toBe(EXPLORER_VIEW);
  });

  it("ShowFileHistory_OpensChangesWithTheHistoryOfThatFile", () => {
    useScmStore.setState({ historyOpen: false, timelinePath: null });
    showFileHistory("functions/a.ts");
    expect(view()).toBe("scm");
    expect(useScmStore.getState()).toMatchObject({ historyOpen: true, timelinePath: "functions/a.ts" });
  });
});
