import { afterEach, describe, expect, it, vi } from "vitest";
import {
  clampPanelHeight,
  clampSideWidth,
  clampSplitRatio,
  collapsesSide,
  DEFAULT_PREFS,
  LAYOUT_MIN,
  prefsKey,
  readPrefs,
  writePrefs,
} from "@/modules/logic/function-app/components/workbench/state/prefs";

const USER = "user-1";

afterEach(() => {
  vi.restoreAllMocks();
  globalThis.localStorage.clear();
});

describe("sash sizes", () => {
  it("SideBar_NeverSmallerThanMinimum_NorTakesTheEditorsRoom", () => {
    expect(clampSideWidth(40, 1000)).toBe(LAYOUT_MIN.SIDE);
    expect(clampSideWidth(900, 1000)).toBe(1000 - LAYOUT_MIN.EDITOR);
  });

  it("SideBar_DraggedBelowHalfItsMinimum_Collapses", () => {
    expect(collapsesSide(LAYOUT_MIN.SIDE / 2 - 1)).toBe(true);
    expect(collapsesSide(LAYOUT_MIN.SIDE / 2)).toBe(false);
  });

  it("Panel_KeepsBetweenItsMinimumAndTheEditorsMinimumHeight", () => {
    expect(clampPanelHeight(10, 800)).toBe(LAYOUT_MIN.PANEL);
    expect(clampPanelHeight(790, 800)).toBe(800 - LAYOUT_MIN.EDITOR_HEIGHT);
  });

  it("Split_KeepsBothGroupsAtLeastTheirMinimumWidth", () => {
    expect(clampSplitRatio(0.05, 1000)).toBeCloseTo(LAYOUT_MIN.EDITOR / 1000);
    expect(clampSplitRatio(0.99, 1000)).toBeCloseTo(1 - LAYOUT_MIN.EDITOR / 1000);
  });

  it("Split_TooNarrowForTwoMinimums_StaysHalfAndHalf", () => {
    expect(clampSplitRatio(0.2, LAYOUT_MIN.EDITOR * 2 - 1)).toBe(0.5);
  });
});

describe("stored prefs", () => {
  it("Prefs_AreRememberedPerPerson", () => {
    writePrefs(USER, { ...DEFAULT_PREFS, sideWidth: 300, theme: "monokai" });
    expect(readPrefs(USER)).toMatchObject({ sideWidth: 300, theme: "monokai" });
    expect(readPrefs("someone-else")).toEqual(DEFAULT_PREFS);
  });

  it("BadStoredData_FallsBackToDefaultsPerField", () => {
    globalThis.localStorage.setItem(prefsKey(USER), JSON.stringify({ sideWidth: "wide", theme: "neon", panelHidden: true }));
    expect(readPrefs(USER)).toEqual({ ...DEFAULT_PREFS, panelHidden: true });
  });

  it("FormatOnSave_IsOffByDefault_AndKeptPerPerson_AndBadValuesFallBack", () => {
    expect(DEFAULT_PREFS.formatOnSave).toBe(false);
    writePrefs(USER, { ...DEFAULT_PREFS, formatOnSave: true });
    expect(readPrefs(USER).formatOnSave).toBe(true);
    expect(readPrefs("someone-else").formatOnSave).toBe(false);
    globalThis.localStorage.setItem(prefsKey(USER), JSON.stringify({ formatOnSave: "yes" }));
    expect(readPrefs(USER).formatOnSave).toBe(false);
  });

  it("BrokenJson_GivesDefaults", () => {
    globalThis.localStorage.setItem(prefsKey(USER), "{not json");
    expect(readPrefs(USER)).toEqual(DEFAULT_PREFS);
  });

  it("BlockedStorage_NeverBreaksThePage", () => {
    vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
      throw new Error("blocked");
    });
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("blocked");
    });
    expect(() => writePrefs(USER, DEFAULT_PREFS)).not.toThrow();
    expect(readPrefs(USER)).toEqual(DEFAULT_PREFS);
  });
});
