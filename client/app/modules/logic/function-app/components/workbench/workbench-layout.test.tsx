import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const workspace = vi.hoisted(() => ({ current: undefined as unknown }));
const inbox = vi.hoisted(() => ({ overview: vi.fn() }));
const problems = vi.hoisted(() => ({ errors: 0 }));

vi.mock("@/modules/logic/function-app/hooks/use-workspace", () => ({ useWorkspace: () => ({ data: workspace.current }) }));
vi.mock("@/modules/logic/function-app/services/inbox.service", () => ({ inboxService: inbox }));
vi.mock("@/modules/logic/function-app/components/problems/use-problems", () => ({
  useProblems: () => ({ problems: [], counts: { errors: problems.errors, warnings: 0 }, missing: [], isLoading: false }),
  useProblemsRuntime: () => undefined,
}));
vi.mock("@/modules/logic/function-app/components/workbench/parts/status-bar", () => ({ StatusBar: () => <div>status</div> }));
vi.mock("@/modules/logic/function-app/components/workbench/parts/side-bar", async () => {
  const { useWorkbenchUi } = await import("@/modules/logic/function-app/components/workbench/state/ui-store");
  return {
    SideBar: () => (
      <aside className="wb-side" aria-label="side">
        <button type="button">side:{useWorkbenchUi((state) => state.activeView)}</button>
      </aside>
    ),
  };
});
vi.mock("@/modules/logic/function-app/components/workbench/parts/editor-area", async () => {
  const { useEditorStore } = await import("@/modules/logic/function-app/components/workbench/state/editor-store");
  const { activeTab } = await import("@/modules/logic/function-app/components/workbench/state/tab-model");
  return {
    EditorArea: () => {
      const layout = useEditorStore((state) => state.layout);
      return (
        <div>
          <output aria-label="focused tab">{activeTab(layout)?.id ?? ""}</output>
          <output aria-label="open tabs">{layout.groups.map((group) => group.tabs.map((tab) => tab.id).join(",")).join(" | ")}</output>
        </div>
      );
    },
  };
});

import { ActivityBadge, badgeText } from "@/modules/logic/function-app/components/workbench/parts/activity-badge";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { layoutKey, writeLayout } from "@/modules/logic/function-app/components/workbench/state/layout-memory";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { makeTab, TOOL_TARGET } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { EXPLORER_VIEW, useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { Workbench } from "@/modules/logic/function-app/components/workbench/workbench";

const PROJECT = "tenant-1";
const FILE = "functions/a.ts";
const RUNS_TAB = "runs:@project";
const PRESSED = "aria-pressed";
const OPEN_SETTINGS = "Open settings";

const counts = (values: Partial<Record<"queued" | "retrying" | "parked" | "failed" | "deadSends" | "scheduled", number>>) =>
  Object.fromEntries(
    ["queued", "retrying", "parked", "failed", "deadSends", "scheduled"].map((name) => [name, { count: values[name as keyof typeof values] ?? 0, atLeast: false }]),
  );

const bar = () => screen.getByRole("navigation", { name: "Views" });
const item = (name: RegExp) => within(bar()).getByRole("button", { name });
const focused = () => screen.getByRole("status", { name: "focused tab" }).textContent;
const openTabs = () => screen.getByRole("status", { name: "open tabs" }).textContent;
const workbench = () => screen.getByRole("region", { name: "Code editor" });
const press = (key: string, extra: Partial<KeyboardEventInit> = {}) => fireEvent.keyDown(document.activeElement as Element, { key, ctrlKey: true, ...extra });

const renderWorkbench = () => {
  const view = renderWithProviders(<Workbench />);
  act(() => workbench().focus());
  return view;
};

beforeEach(() => {
  workspace.current = { files: [{ path: FILE, hash: "h", size: 1, status: "unchanged" }], conflicts: [] };
  inbox.overview.mockResolvedValue({ counts: counts({}) });
  problems.errors = 0;
  globalThis.localStorage.clear();
  act(() => {
    useWorkbenchPrefs.getState().update({ sideCollapsed: false });
    useWorkbenchUi.setState({ activeView: EXPLORER_VIEW, narrow: false, narrowSideOpen: false });
    useEditorStore.getState().reset();
  });
});

afterEach(() => {
  act(() => useProjectStore.setState({ selectedProject: undefined } as never));
});

describe("Workbench layout", () => {
  it("HasNoBottomPanel_AnyMore", () => {
    renderWorkbench();
    expect(screen.queryByRole("region", { name: "Bottom panel" })).toBeNull();
    expect(screen.queryByRole("tablist")).toBeNull();
  });

  it("ActivityBar_ListsTheViewsInOrder_WithSettingsLast", () => {
    renderWorkbench();
    const names = within(bar())
      .getAllByRole("button")
      .map((button) => button.textContent || button.getAttribute("aria-label"));
    expect(names).toEqual(["Files", "Search", "Changes", "Runs", "Events", "Logs", "Problems", "Guide", OPEN_SETTINGS]);
  });

  it("Tooltips_NameTheViewAndItsShortcut", () => {
    renderWorkbench();
    expect(item(/^Runs/)).toHaveAttribute("title", "Runs (Ctrl+J)");
    expect(item(/^Runs/)).toHaveAttribute("aria-keyshortcuts", "Control+J");
    expect(item(/^Changes/)).toHaveAttribute("title", "Changes (Ctrl+Shift+G)");
    expect(item(/^Events/)).toHaveAttribute("title", "Events");
    expect(within(bar()).getByRole("button", { name: OPEN_SETTINGS })).toHaveAttribute("title", "Settings (Ctrl+,)");
  });

  it("ToolIcon_OpensOneEditorTab_AndAgainOnlyFocusesIt", () => {
    renderWorkbench();
    fireEvent.click(item(/^Runs/));
    expect(focused()).toBe(RUNS_TAB);
    expect(item(/^Runs/)).toHaveAttribute(PRESSED, "true");

    act(() => useEditorStore.getState().open("file", FILE));
    expect(item(/^Runs/)).toHaveAttribute(PRESSED, "false");
    fireEvent.click(item(/^Runs/));

    expect(focused()).toBe(RUNS_TAB);
    expect(openTabs()).toBe(`${RUNS_TAB},file:${FILE}`);
  });

  it("ToolIcon_DoesNotHideOrSwitchTheSideBar", () => {
    renderWorkbench();
    fireEvent.click(item(/^Logs/));
    expect(focused()).toBe("logs:@project");
    expect(screen.getByRole("button", { name: `side:${EXPLORER_VIEW}` })).toBeInTheDocument();
  });

  it("SideViewIcon_ShowsTheView_AndClickingTheOpenOneHidesTheSideBar", () => {
    renderWorkbench();
    fireEvent.click(item(/^Problems/));
    expect(screen.getByRole("button", { name: "side:problems" })).toBeInTheDocument();
    expect(item(/^Problems/)).toHaveAttribute(PRESSED, "true");

    fireEvent.click(item(/^Problems/));
    expect(screen.queryByRole("complementary", { name: "side" })).toBeNull();
    expect(useWorkbenchPrefs.getState().prefs.sideCollapsed).toBe(true);
  });

  it("ArrowKeys_MoveBetweenIcons_HomeAndEndJump", () => {
    renderWorkbench();
    act(() => item(/^Files/).focus());
    fireEvent.keyDown(item(/^Files/), { key: "ArrowDown" });
    expect(document.activeElement).toBe(item(/^Search/));
    fireEvent.keyDown(item(/^Search/), { key: "End" });
    expect(document.activeElement).toBe(within(bar()).getByRole("button", { name: OPEN_SETTINGS }));
    fireEvent.keyDown(document.activeElement as Element, { key: "ArrowDown" });
    expect(document.activeElement).toBe(item(/^Files/));
  });
});

describe("Workbench keys", () => {
  it("CtrlJ_OpensRuns", () => {
    renderWorkbench();
    press("j");
    expect(focused()).toBe(RUNS_TAB);
  });

  it("CtrlB_HidesAndShowsTheSideBar", () => {
    renderWorkbench();
    press("b");
    expect(screen.queryByRole("complementary", { name: "side" })).toBeNull();
    press("b");
    expect(screen.getByRole("complementary", { name: "side" })).toBeInTheDocument();
  });

  it("CtrlShiftG_ShowsChanges_EvenWhenTheSideBarWasHidden", () => {
    renderWorkbench();
    press("b");
    press("G", { shiftKey: true });
    expect(screen.getByRole("button", { name: "side:scm" })).toBeInTheDocument();
  });

  it("Keys_OutsideTheWorkbench_DoNothing", () => {
    renderWorkbench();
    act(() => (document.activeElement as HTMLElement).blur());
    fireEvent.keyDown(document.body, { key: "j", ctrlKey: true });
    expect(focused()).toBe("");
  });
});

describe("Workbench badges", () => {
  it("EventsBadge_CountsFailedParkedAndDeadSends", async () => {
    inbox.overview.mockResolvedValue({ counts: counts({ failed: 2, parked: 1, deadSends: 4, queued: 30, retrying: 9 }) });
    renderWorkbench();
    expect(await within(item(/^Events/)).findByText("7")).toBeInTheDocument();
    expect(item(/^Events/)).toHaveAccessibleName("Events, 7 events need you");
  });

  it("EventsBadge_IsHidden_AtZeroAndWhenTheInboxCannotBeRead", async () => {
    inbox.overview.mockRejectedValue(Object.assign(new Error("forbidden"), { status: 403 }));
    renderWorkbench();
    await waitFor(() => expect(inbox.overview).toHaveBeenCalled());
    expect(item(/^Events/)).toHaveAccessibleName("Events");
  });

  it("ProblemsBadge_ShowsErrors_CappedAt99", () => {
    problems.errors = 150;
    renderWorkbench();
    expect(within(item(/^Problems/)).getByText("99+")).toBeInTheDocument();
    expect(item(/^Problems/)).toHaveAccessibleName("Problems, 150 errors");
  });

  it("BadgeText_ShowsTheNumberUpTo99", () => {
    expect(badgeText(1)).toBe("1");
    expect(badgeText(99)).toBe("99");
    expect(badgeText(100)).toBe("99+");
  });

  it("Badge_ShowsNothingForZeroNegativeOrUnknown", () => {
    const { container, rerender } = renderWithProviders(<ActivityBadge count={0} label="x" />);
    expect(container).toBeEmptyDOMElement();
    rerender(<ActivityBadge count={-2} label="x" />);
    expect(container).toBeEmptyDOMElement();
    rerender(<ActivityBadge count={null} label="x" />);
    expect(container).toBeEmptyDOMElement();
  });
});

describe("Workbench narrow", () => {
  it("NarrowWorkbench_HidesTheSideBar_OpensItOverTheEditorOnAsk_AndEscapeClosesIt", () => {
    renderWorkbench();
    act(() => useWorkbenchUi.getState().setNarrow(true));
    expect(screen.queryByRole("complementary", { name: "side" })).toBeNull();
    expect(workbench()).toHaveAttribute("data-narrow", "true");

    fireEvent.click(item(/^Files/));
    const inside = screen.getByRole("button", { name: `side:${EXPLORER_VIEW}` });
    expect(useWorkbenchPrefs.getState().prefs.sideCollapsed).toBe(false);

    act(() => inside.focus());
    fireEvent.keyDown(inside, { key: "Escape" });
    expect(screen.queryByRole("complementary", { name: "side" })).toBeNull();
    expect(document.activeElement).toBe(workbench());
    expect(useWorkbenchPrefs.getState().prefs.sideCollapsed).toBe(false);
  });

  it("Escape_OnAWideWorkbench_KeepsTheSideBar", () => {
    renderWorkbench();
    const inside = screen.getByRole("button", { name: `side:${EXPLORER_VIEW}` });
    act(() => inside.focus());
    fireEvent.keyDown(inside, { key: "Escape" });
    expect(screen.getByRole("complementary", { name: "side" })).toBeInTheDocument();
  });
});

describe("Workbench remembers the layout per project", () => {
  const select = (tenantId: string) => act(() => useProjectStore.setState({ selectedProject: { tenantId } } as never));

  it("OpensLastTimesTabsAndView_DroppingFilesThatAreGone", () => {
    select(PROJECT);
    writeLayout(null, PROJECT, {
      view: "scm",
      tabs: [makeTab("file", FILE), makeTab("file", "functions/gone.ts"), makeTab("runs", TOOL_TARGET)],
      activeId: RUNS_TAB,
    });
    renderWorkbench();

    expect(openTabs()).toBe(`file:${FILE},${RUNS_TAB}`);
    expect(focused()).toBe(RUNS_TAB);
    expect(screen.getByRole("button", { name: "side:scm" })).toBeInTheDocument();
  });

  it("RemembersWhatIsOpened_ForThisProjectOnly", () => {
    select(PROJECT);
    renderWorkbench();
    fireEvent.click(item(/^Events/));

    const stored = JSON.parse(globalThis.localStorage.getItem(layoutKey(null, PROJECT)) ?? "{}");
    expect(stored.tabs).toEqual([makeTab("events", TOOL_TARGET)]);
    expect(globalThis.localStorage.getItem(layoutKey(null, "tenant-2"))).toBeNull();
  });

  it("BrokenStoredLayout_StartsEmpty", () => {
    select(PROJECT);
    globalThis.localStorage.setItem(layoutKey(null, PROJECT), "{oops");
    renderWorkbench();
    expect(openTabs()).toBe("");
  });

  it("NoProject_StartsEmpty_AndRemembersNothing", () => {
    renderWorkbench();
    fireEvent.click(item(/^Runs/));
    const keys = Array.from({ length: globalThis.localStorage.length }, (_, at) => globalThis.localStorage.key(at));
    expect(keys.filter((key) => key?.startsWith("blocks.functions.layout"))).toEqual([]);
  });
});
