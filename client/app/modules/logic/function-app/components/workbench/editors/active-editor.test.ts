import { afterEach, describe, expect, it, vi } from "vitest";
import { FORMAT_ACTIONS, runEditorAction, setActiveEditor } from "@/modules/logic/function-app/components/workbench/editors/active-editor";
import { registerBuiltins } from "@/modules/logic/function-app/components/workbench/builtins/register-builtins";
import { hasCommand, runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";

const editorWith = (options: { readOnly?: boolean }, supported = true) => {
  const run = vi.fn().mockResolvedValue(undefined);
  const getAction = vi.fn(() => ({ isSupported: () => supported, run }));
  return { editor: { getAction, getRawOptions: () => options }, run, getAction };
};

afterEach(() => setActiveEditor(null));

describe("format commands", () => {
  it("AreInTheWorkbenchRegistry", () => {
    const remove = registerBuiltins();
    expect(hasCommand(WORKBENCH_COMMANDS.FORMAT_DOCUMENT)).toBe(true);
    expect(hasCommand(WORKBENCH_COMMANDS.FORMAT_SELECTION)).toBe(true);
    remove();
  });

  it("RunTheMatchingMonacoAction_OnTheActiveEditor", () => {
    const remove = registerBuiltins();
    const { editor, getAction, run } = editorWith({});
    setActiveEditor(editor);
    expect(runCommand(WORKBENCH_COMMANDS.FORMAT_DOCUMENT)).toBe(true);
    expect(getAction).toHaveBeenLastCalledWith(FORMAT_ACTIONS.DOCUMENT);
    runCommand(WORKBENCH_COMMANDS.FORMAT_SELECTION);
    expect(getAction).toHaveBeenLastCalledWith(FORMAT_ACTIONS.SELECTION);
    expect(run).toHaveBeenCalledTimes(2);
    remove();
  });

  it("DoNothing_ForAReadOnlyEditor_NoEditor_OrAnUnsupportedAction", () => {
    const readOnly = editorWith({ readOnly: true });
    setActiveEditor(readOnly.editor);
    expect(runEditorAction(FORMAT_ACTIONS.DOCUMENT)).toBe(false);
    expect(readOnly.run).not.toHaveBeenCalled();

    const unsupported = editorWith({}, false);
    setActiveEditor(unsupported.editor);
    expect(runEditorAction(FORMAT_ACTIONS.DOCUMENT)).toBe(false);

    setActiveEditor(null);
    expect(runEditorAction(FORMAT_ACTIONS.DOCUMENT)).toBe(false);
  });
});
