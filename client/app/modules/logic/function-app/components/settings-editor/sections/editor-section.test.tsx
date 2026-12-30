import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { fireEvent, screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { EditorSection } from "@/modules/logic/function-app/components/settings-editor/sections/editor-section";
import { DEFAULT_PREFS } from "@/modules/logic/function-app/components/workbench/state/prefs";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";

describe("EditorSection (You > Editor)", () => {
  beforeEach(() => useWorkbenchPrefs.setState({ userId: "u1", prefs: { ...DEFAULT_PREFS } }));
  afterEach(() => globalThis.localStorage.clear());

  it("FormatOnSave_StartsOff_TurnsOn_AndIsStoredForThePerson", () => {
    renderWithProviders(<EditorSection />);
    const toggle = screen.getByRole("switch", { name: "Format on save" });
    expect(toggle).toHaveAttribute("aria-checked", "false");

    fireEvent.click(toggle);

    expect(toggle).toHaveAttribute("aria-checked", "true");
    expect(useWorkbenchPrefs.getState().prefs.formatOnSave).toBe(true);
    expect(globalThis.localStorage.getItem("blocks.functions.workbench.u1")).toContain('"formatOnSave":true');
  });
});
