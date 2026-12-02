import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { useEditorStatus } from "@/modules/logic/function-app/components/workbench/state/status-store";
import { activeTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { withEditorOf } from "@/modules/logic/function-app/components/problems/reveal";

/** The file the person was in last (the guide's own tabs are not files, so it is remembered here). */
let lastFile: string | null = null;

/** Starts remembering the last code file; returns what stops it. */
export const trackLastFile = () => {
  const remember = (layout = useEditorStore.getState().layout) => {
    const tab = activeTab(layout);
    if (tab?.kind === "file") lastFile = tab.target;
  };
  remember();
  return useEditorStore.subscribe((state) => remember(state.layout));
};

/** The file "Insert at cursor" would write into, or null when no code file is open. */
export const insertTarget = (): string | null => {
  const files = useEditorStore.getState().layout.groups.flatMap((group) => group.tabs.filter((tab) => tab.kind === "file"));
  if (files.length === 0) return null;
  return files.find((tab) => tab.target === lastFile)?.target ?? files[0].target;
};

/** Puts text into the last code file at its last cursor (the end of the file when it has none). False when no file is open. */
export const insertAtCursor = (text: string): boolean => {
  const path = insertTarget();
  if (!path) return false;
  withEditorOf(path, (editor) => {
    const model = editor.getModel();
    if (!model) return;
    const cursor = useEditorStatus.getState().cursor;
    const lastLine = model.getLineCount();
    const line = cursor?.line ?? lastLine;
    const column = cursor?.column ?? model.getLineMaxColumn(lastLine);
    const range = { startLineNumber: line, startColumn: column, endLineNumber: line, endColumn: column };
    editor.executeEdits("guide", [{ range, text, forceMoveMarkers: true }]);
    editor.focus();
  });
  return true;
};
