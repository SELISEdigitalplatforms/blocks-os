import { describe, expect, it } from "vitest";
import {
  activeTab,
  closeTab,
  closeTabsWhere,
  EMPTY_LAYOUT,
  makeTab,
  MAX_GROUPS,
  moveRight,
  openTab,
  renameInTabs,
  revealTab,
  splitRight,
  TOOL_TARGET,
  type IEditorLayout,
} from "@/modules/logic/function-app/components/workbench/state/tab-model";

const A_PATH = "functions/a.ts";
const A = makeTab("file", A_PATH);
const B = makeTab("file", "functions/b.ts");
const C = makeTab("file", "lib/c.ts");

const withTabs = (...tabs: ReturnType<typeof makeTab>[]): IEditorLayout => tabs.reduce((layout, tab) => openTab(layout, tab), EMPTY_LAYOUT);

describe("editor tabs", () => {
  it("OpeningAnOpenFile_FocusesIt_WithoutADuplicateTab", () => {
    const layout = openTab(withTabs(A, B), A);
    expect(layout.groups[0].tabs.map((tab) => tab.id)).toEqual([A.id, B.id]);
    expect(activeTab(layout)?.id).toBe(A.id);
  });

  it("NewTab_OpensRightOfTheActiveTab", () => {
    const layout = openTab(openTab(withTabs(A, B), A), C);
    expect(layout.groups[0].tabs.map((tab) => tab.id)).toEqual([A.id, C.id, B.id]);
  });

  it("ClosingTheActiveTab_FocusesItsRightNeighbour_ElseTheLeft", () => {
    const middle = closeTab(openTab(withTabs(A, B, C), B), 0, B.id);
    expect(activeTab(middle)?.id).toBe(C.id);
    const last = closeTab(withTabs(A, B, C), 0, C.id);
    expect(activeTab(last)?.id).toBe(B.id);
  });

  it("SplitRight_MakesAtMostTwoGroups", () => {
    const once = splitRight(withTabs(A, B));
    expect(once.groups).toHaveLength(2);
    expect(activeTab(once)?.id).toBe(B.id);
    const twice = splitRight(openTab(once, C, 0), C);
    expect(twice.groups).toHaveLength(MAX_GROUPS);
    expect(twice.groups[1].tabs.map((tab) => tab.id)).toEqual([B.id, C.id]);
  });

  it("ClosingTheLastTabOfTheSecondGroup_ClosesThatGroup", () => {
    const split = splitRight(withTabs(A, B));
    const closed = closeTab(split, 1, B.id);
    expect(closed.groups).toHaveLength(1);
    expect(closed.activeGroup).toBe(0);
  });

  it("DeletingAFolder_ClosesItsTabsInBothGroups", () => {
    const split = splitRight(withTabs(A, C), C);
    const closed = closeTabsWhere(split, (tab) => tab.target.startsWith("lib/"));
    expect(closed.groups).toHaveLength(1);
    expect(closed.groups[0].tabs.map((tab) => tab.id)).toEqual([A.id]);
  });

  it("RenamingAFolder_MovesItsOpenTabs_AndKeepsFocus", () => {
    const layout = renameInTabs(withTabs(A, C), "lib/", "shared/");
    expect(layout.groups[0].tabs.map((tab) => tab.target)).toEqual([A_PATH, "shared/c.ts"]);
    expect(activeTab(layout)?.target).toBe("shared/c.ts");
  });

  it("RenamingAFile_DoesNotTouchOtherFilesThatStartTheSame", () => {
    const longer = makeTab("file", "functions/a.tsx");
    const layout = renameInTabs(withTabs(A, longer), A_PATH, "functions/z.ts");
    expect(layout.groups[0].tabs.map((tab) => tab.target)).toEqual(["functions/z.ts", "functions/a.tsx"]);
  });

  it("ClosingTheRightSplit_KeepsTheLeftTabOpenAndFocused", () => {
    const split = splitRight(withTabs(A, B), A);
    const closed = closeTab(split, 1, A.id);
    expect(closed.groups).toHaveLength(1);
    expect(closed.groups[0].tabs.map((tab) => tab.id)).toEqual([A.id, B.id]);
    expect(activeTab(closed)?.id).toBe(B.id); // the left group keeps its own active tab
  });

  it("ClosingTheLeftCopy_KeepsTheRightSplitAsTheOnlyGroup", () => {
    const split = splitRight(withTabs(A), A);
    const closed = closeTab(split, 0, A.id);
    expect(closed.groups).toHaveLength(1);
    expect(closed.groups[0].tabs.map((tab) => tab.id)).toEqual([A.id]);
    expect(closed.activeGroup).toBe(0);
  });

  it("SplittingTwice_DoesNotAddThirdGroupOrDuplicateTab", () => {
    const once = splitRight(withTabs(A), A);
    const twice = splitRight(once, A);
    expect(twice.groups).toHaveLength(MAX_GROUPS);
    expect(twice.groups[1].tabs).toHaveLength(1);
  });

  it("ClosingAnotherFileInTheSplit_LeavesTheSharedFileInBothGroups", () => {
    const split = openTab(splitRight(withTabs(A, B), A), B, 1);
    const closed = closeTab(split, 1, B.id);
    expect(closed.groups.map((group) => group.tabs.map((tab) => tab.id))).toEqual([[A.id, B.id], [A.id]]);
  });
});

describe("tool tabs (Runs, Events, Logs)", () => {
  const RUNS = makeTab("runs", TOOL_TARGET);
  const ids = (layout: IEditorLayout) => layout.groups.map((group) => group.tabs.map((tab) => tab.id));

  it("RevealingAToolOpenInTheOtherGroup_FocusesItThere_WithoutASecondTab", () => {
    const layout = moveRight(withTabs(A, RUNS), RUNS);
    const focused = revealTab({ ...layout, activeGroup: 0 }, RUNS);
    expect(ids(focused)).toEqual([[A.id], [RUNS.id]]);
    expect(focused.activeGroup).toBe(1);
    expect(activeTab(focused)?.id).toBe(RUNS.id);
  });

  it("RevealingAToolOpenNowhere_OpensItInTheActiveGroup", () => {
    const layout = revealTab(withTabs(A), RUNS);
    expect(ids(layout)).toEqual([[A.id, RUNS.id]]);
    expect(activeTab(layout)?.id).toBe(RUNS.id);
  });

  it("SplitRightOnATool_MovesIt_SoItNeverShowsTwice", () => {
    const moved = moveRight(withTabs(A, RUNS), RUNS);
    expect(ids(moved)).toEqual([[A.id], [RUNS.id]]);
    expect(activeTab(moved)?.id).toBe(RUNS.id);
  });

  it("MovingTheOnlyTabOfTheOnlyGroup_ChangesNothing", () => {
    const layout = withTabs(RUNS);
    expect(moveRight(layout, RUNS)).toBe(layout);
  });

  it("MovingATabAlreadyOnTheRight_ChangesNothing", () => {
    const layout = moveRight(withTabs(A, RUNS), RUNS);
    expect(moveRight(layout, RUNS)).toBe(layout);
  });

  it("MovingIntoAnExistingRightGroup_AddsItThere", () => {
    const layout = openTab(splitRight(withTabs(B), B), RUNS, 0);
    const left = closeTab(layout, 0, B.id);
    const moved = moveRight(openTab(left, A, 0), RUNS);
    expect(ids(moved)).toEqual([[A.id], [B.id, RUNS.id]]);
  });
});
