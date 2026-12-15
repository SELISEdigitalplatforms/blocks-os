import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const saveDraft = vi.fn();
const draftState = { text: '{"a":1}', dirty: true };
vi.mock("@/modules/logic/function-app/hooks/use-file-draft", () => ({
  useFileDraft: () => ({
    exists: true,
    isError: false,
    isLoading: false,
    isDirty: draftState.dirty,
    draft: draftState.text,
    conflict: null,
    setDraft: vi.fn(),
    saveDraft,
  }),
}));
const mounts: { onMount: ((editor: unknown, monaco: unknown) => void) | null } = { onMount: null };
vi.mock("@/modules/logic/function-app/components/workspace-editor/workspace-editor", () => ({
  WorkspaceEditor: (props: { onMount: (editor: unknown, monaco: unknown) => void }) => {
    mounts.onMount = props.onMount;
    return <div data-testid="editor" />;
  },
}));
vi.mock("@/modules/logic/function-app/components/settings-editor/lib-usage", () => ({ LibUsage: () => null }));
vi.mock("@/modules/logic/function-app/components/workbench/state/use-workbench-theme", () => ({ useWorkbenchTheme: () => ({ theme: { id: "light-plus" } }) }));

import { AUTO_SAVE_MS, CodeEditorTab } from "@/modules/logic/function-app/components/workbench/editors/code-editor-tab";
import { DEFAULT_PREFS } from "@/modules/logic/function-app/components/workbench/state/prefs";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";

const FORMATTED = '{\n  "a": 1\n}';

/** A JSON model/editor pair; executeEdits turns the text into the formatted one. */
const actions: { id: string; run: () => void }[] = [];

const mountEditor = () => {
  let text = '{"a":1}';
  const model = {
    uri: { toString: () => "file:///functions/a.json" },
    isDisposed: () => false,
    getLanguageId: () => "json",
    getValue: () => text,
    getValueLength: () => text.length,
    getFullModelRange: () => ({ startLineNumber: 1, startColumn: 1, endLineNumber: 1, endColumn: text.length + 1 }),
  };
  const executeEdits = vi.fn(() => {
    text = FORMATTED;
    return true;
  });
  const editor = {
    getModel: () => model,
    executeEdits,
    onDidChangeCursorPosition: () => ({ dispose: vi.fn() }),
    onDidFocusEditorText: () => ({ dispose: vi.fn() }),
    onDidDispose: vi.fn(),
    getPosition: () => null,
    addAction: (action: { id: string; run: () => void }) => actions.push(action),
  };
  const monaco = {
    editor: { getModelMarkers: () => [], onDidChangeMarkers: () => ({ dispose: vi.fn() }) },
    KeyMod: { Alt: 512 },
    KeyCode: { KeyZ: 56 },
  };
  act(() => mounts.onMount?.(editor, monaco));
  return executeEdits;
};

const show = () =>
  renderWithProviders(<CodeEditorTab tab={{ id: "file:functions/a.json", kind: "file", target: "functions/a.json" } as never} groupIndex={0} isActiveGroup />);

describe("CodeEditorTab format on save", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    saveDraft.mockReset().mockResolvedValue(true);
    draftState.dirty = true;
    useWorkbenchPrefs.setState({ userId: "u1", prefs: { ...DEFAULT_PREFS } });
  });
  afterEach(() => vi.useRealTimers());

  it("Off_ByDefault_SavesTheDraftAsItIs", async () => {
    show();
    const executeEdits = mountEditor();
    await act(() => vi.advanceTimersByTimeAsync(AUTO_SAVE_MS));

    expect(executeEdits).not.toHaveBeenCalled();
    expect(saveDraft).toHaveBeenCalledWith(undefined, undefined);
  });

  it("On_FormatsBeforeTheSave_AndSavesTheFormattedText", async () => {
    useWorkbenchPrefs.getState().update({ formatOnSave: true });
    show();
    const executeEdits = mountEditor();
    expect(screen.getByTestId("editor")).toBeInTheDocument();
    expect(executeEdits).not.toHaveBeenCalled();

    await act(() => vi.advanceTimersByTimeAsync(AUTO_SAVE_MS));

    expect(executeEdits).toHaveBeenCalledTimes(1);
    expect(saveDraft).toHaveBeenCalledWith(undefined, FORMATTED);
  });

  it("On_NothingToSave_DoesNotFormat", async () => {
    useWorkbenchPrefs.getState().update({ formatOnSave: true });
    draftState.dirty = false;
    show();
    const executeEdits = mountEditor();
    await act(() => vi.advanceTimersByTimeAsync(AUTO_SAVE_MS * 2));

    expect(executeEdits).not.toHaveBeenCalled();
    expect(saveDraft).not.toHaveBeenCalled();
  });
});

describe("CodeEditorTab word wrap", () => {
  beforeEach(() => {
    actions.length = 0;
    useWorkbenchPrefs.setState({ userId: "u1", prefs: { ...DEFAULT_PREFS } });
  });

  it("ToggleWordWrap_FlipsTheRememberedPref", () => {
    show();
    mountEditor();
    const toggle = actions.find((action) => action.id === "blocks.toggleWordWrap");
    expect(DEFAULT_PREFS.wordWrap).toBe(false);

    act(() => toggle?.run());
    expect(useWorkbenchPrefs.getState().prefs.wordWrap).toBe(true);
    act(() => toggle?.run());
    expect(useWorkbenchPrefs.getState().prefs.wordWrap).toBe(false);
  });
});
