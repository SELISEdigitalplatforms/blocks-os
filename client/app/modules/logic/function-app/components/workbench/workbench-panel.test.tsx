import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

vi.mock("@/modules/logic/function-app/hooks/use-workspace", () => ({ useWorkspace: () => ({ data: undefined }) }));
vi.mock("@/modules/logic/function-app/components/workbench/parts/status-bar", () => ({ StatusBar: () => <div>status</div> }));
vi.mock("@/modules/logic/function-app/components/workbench/parts/editor-area", () => ({ EditorArea: () => <div>editors</div> }));
vi.mock("@/modules/logic/function-app/components/workbench/parts/side-bar", () => ({ SideBar: () => <div>side</div> }));
vi.mock("@/modules/logic/function-app/components/workbench/parts/activity-bar", () => ({ ActivityBar: () => <div>activity</div> }));

import { PanelStatusItem } from "@/modules/logic/function-app/components/workbench/builtins/status-items";
import { Workbench } from "@/modules/logic/function-app/components/workbench/workbench";
import { registerCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";

const hidden = () => useWorkbenchPrefs.getState().prefs.panelHidden;

describe("Workbench panel reopen", () => {
  beforeEach(() => act(() => useWorkbenchPrefs.getState().update({ panelHidden: false })));

  it("PanelStatusItem_Click_HidesThenShowsThePanel", () => {
    const remove = registerCommand(WORKBENCH_COMMANDS.TOGGLE_PANEL, () => {
      useWorkbenchPrefs.getState().update({ panelHidden: !hidden() });
    });
    renderWithProviders(<PanelStatusItem />);
    const button = screen.getByRole("button", { name: "Hide panel (Ctrl+J)" });
    expect(button).toHaveAttribute("aria-pressed", "true");

    fireEvent.click(button);
    expect(hidden()).toBe(true);
    const show = screen.getByRole("button", { name: "Show panel (Ctrl+J)" });
    expect(show).toHaveAttribute("aria-pressed", "false");

    fireEvent.click(show);
    expect(hidden()).toBe(false);
    remove();
  });

  it("CloseButton_KeepsFocusInWorkbench_SoCtrlJReopensThePanel", () => {
    renderWithProviders(<Workbench />);
    const close = screen.getByRole("button", { name: "Close panel (Ctrl+J)" });
    close.focus();

    fireEvent.click(close);
    expect(hidden()).toBe(true);
    expect(document.activeElement).toBe(screen.getByRole("region", { name: "Code editor" }));

    fireEvent.keyDown(document.activeElement as Element, { key: "j", ctrlKey: true });
    expect(hidden()).toBe(false);
  });
});
