import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

vi.mock("@/modules/logic/function-app/hooks/use-workspace", () => ({ useWorkspace: () => ({ data: undefined }) }));
vi.mock("@/modules/logic/function-app/components/workbench/editors/code-editor-tab", () => ({ CodeEditorTab: () => <div>code</div> }));

import { ActivityBar } from "@/modules/logic/function-app/components/workbench/parts/activity-bar";
import { EditorGroupView } from "@/modules/logic/function-app/components/workbench/parts/editor-group";
import { registerCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";

const OPEN_SETTINGS = "Open settings";
const PRESSED = "aria-pressed";

describe("Settings gear", () => {
  const removers: Array<() => void> = [];
  const open = vi.fn();
  beforeEach(() => {
    open.mockClear();
    useEditorStore.getState().reset();
    removers.push(registerCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, open));
  });
  afterEach(() => removers.splice(0).forEach((remove) => remove()));

  it("ActivityBarGear_SitsAtTheBottom_OpensSettingsHome", () => {
    renderWithProviders(<ActivityBar />);
    const items = screen.getAllByRole("button");

    expect(items.at(-1)).toBe(screen.getByRole("button", { name: OPEN_SETTINGS }));
    fireEvent.click(screen.getByRole("button", { name: OPEN_SETTINGS }));

    expect(open).toHaveBeenCalledWith();
  });

  it("ActivityBarGear_IsHighlightedWhileSettingsIsActive", () => {
    renderWithProviders(<ActivityBar />);
    expect(screen.getByRole("button", { name: OPEN_SETTINGS })).toHaveAttribute(PRESSED, "false");

    act(() => useEditorStore.getState().open("settings", "@settings"));
    expect(screen.getByRole("button", { name: OPEN_SETTINGS })).toHaveAttribute(PRESSED, "true");

    act(() => useEditorStore.getState().open("file", "functions/a.ts"));
    expect(screen.getByRole("button", { name: OPEN_SETTINGS })).toHaveAttribute(PRESSED, "false");
  });

  it("EditorTopRightGear_ShowsOnAnyFile_OpensHome_AndIsPressedOnTheSettingsTab", () => {
    useEditorStore.getState().open("file", "lib/helpers.ts");
    const group = () => useEditorStore.getState().layout.groups[0];
    const { rerender } = renderWithProviders(<EditorGroupView group={group()} index={0} focused />);
    const gear = screen.getByRole("button", { name: OPEN_SETTINGS });

    fireEvent.click(gear);
    expect(open).toHaveBeenCalledWith();
    expect(gear).toHaveAttribute(PRESSED, "false");

    act(() => useEditorStore.getState().open("settings", "@settings"));
    rerender(<EditorGroupView group={group()} index={0} focused />);
    expect(screen.getByRole("button", { name: OPEN_SETTINGS })).toHaveAttribute(PRESSED, "true");
  });
});
