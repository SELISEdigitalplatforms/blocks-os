import { afterEach, describe, expect, it, vi } from "vitest";
import {
  layoutKey,
  layoutOf,
  MAX_REMEMBERED_TABS,
  readLayout,
  restorableTabs,
  sanitizeLayout,
  writeLayout,
} from "@/modules/logic/function-app/components/workbench/state/layout-memory";
import { EMPTY_LAYOUT, makeTab, openTab, splitRight, TOOL_TARGET } from "@/modules/logic/function-app/components/workbench/state/tab-model";

const USER = "user-1";
const PROJECT = "tenant-dev";
const FILE = makeTab("file", "functions/a.ts");
const RUNS = makeTab("runs", TOOL_TARGET);

afterEach(() => {
  vi.restoreAllMocks();
  globalThis.localStorage.clear();
});

describe("remembered layout", () => {
  it("IsKeptPerPersonAndProject", () => {
    writeLayout(USER, PROJECT, { view: "scm", tabs: [FILE, RUNS], activeId: RUNS.id });

    expect(readLayout(USER, PROJECT)).toEqual({ view: "scm", tabs: [FILE, RUNS], activeId: RUNS.id });
    expect(readLayout(USER, "other-project")).toBeNull();
    expect(readLayout("someone-else", PROJECT)).toBeNull();
  });

  it("NoProject_IsNeitherReadNorWritten", () => {
    writeLayout(USER, "", { view: "scm", tabs: [FILE], activeId: null });
    expect(globalThis.localStorage).toHaveLength(0);
    expect(readLayout(USER, "")).toBeNull();
  });

  it("BrokenOrHandEditedData_DropsTheBadParts", () => {
    globalThis.localStorage.setItem(layoutKey(USER, PROJECT), "{not json");
    expect(readLayout(USER, PROJECT)).toBeNull();

    const raw = { view: 7, tabs: [{ kind: "file", target: "" }, { kind: 1 }, null, { kind: "runs", target: TOOL_TARGET }, { kind: "runs", target: TOOL_TARGET }], activeId: {} };
    expect(sanitizeLayout(raw)).toEqual({ view: "", tabs: [RUNS], activeId: null });
    expect(sanitizeLayout({ tabs: "x" })).toBeNull();
  });

  it("TooManyTabs_OnlyTheFirstOnesAreKept", () => {
    const tabs = Array.from({ length: MAX_REMEMBERED_TABS + 5 }, (_, at) => ({ kind: "file", target: `lib/f${at}.ts` }));
    expect(sanitizeLayout({ tabs })?.tabs).toHaveLength(MAX_REMEMBERED_TABS);
  });

  it("BlockedStorage_NeverBreaksThePage", () => {
    vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
      throw new Error("blocked");
    });
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("blocked");
    });
    expect(() => writeLayout(USER, PROJECT, { view: "scm", tabs: [], activeId: null })).not.toThrow();
    expect(readLayout(USER, PROJECT)).toBeNull();
  });

  it("SplitGroups_AreRememberedAsOneRow_EachTabOnce_WithTheFocusedTab", () => {
    const layout = openTab(splitRight(openTab(EMPTY_LAYOUT, FILE), FILE), RUNS, 1);
    expect(layoutOf(layout, "explorer")).toEqual({ view: "explorer", tabs: [FILE, RUNS], activeId: RUNS.id });
  });

  it("OnlyFilesThatStillExist_TheToolsAndTheSettingsHome_OpenAgain", () => {
    const remembered = {
      view: "explorer",
      tabs: [FILE, makeTab("file", "functions/gone.ts"), RUNS, makeTab("runs", "other"), makeTab("settings", "@settings"), makeTab("diff", "x"), makeTab("guide-start", "@start")],
      activeId: null,
    };
    expect(restorableTabs(remembered, new Set([FILE.target])).map((tab) => tab.id)).toEqual([FILE.id, RUNS.id, "settings:@settings"]);
  });
});
