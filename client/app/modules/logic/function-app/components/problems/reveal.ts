import { loader, type OnMount } from "@monaco-editor/react";
import { openFile } from "@/modules/logic/function-app/components/workbench/extensions";

type EditorInstance = Parameters<OnMount>[0];

/** How long a freshly opened file is waited for (its editor mounts a moment after the tab opens). */
const WAIT_STEP_MS = 100;
const WAIT_TRIES = 30;

const editorOf = (path: string): EditorInstance | undefined => {
  const monaco = loader.__getMonacoInstance();
  const editors = monaco?.editor.getEditors() ?? [];
  return editors.find((editor) => editor.getModel()?.uri.path === `/${path}`) as EditorInstance | undefined;
};

/** Opens a workspace file and runs `work` with its editor as soon as the editor is there (gives up after 3 s). */
export const withEditorOf = (path: string, work: (editor: EditorInstance) => void) => {
  openFile(path);
  let tries = 0;
  const attempt = () => {
    const editor = editorOf(path);
    if (editor) {
      work(editor);
      return;
    }
    tries += 1;
    if (tries < WAIT_TRIES) setTimeout(attempt, WAIT_STEP_MS);
  };
  attempt();
};

/** Opens a workspace file and puts the cursor on a line (centered). */
export const revealInFile = (path: string, line: number, column = 1) =>
  withEditorOf(path, (editor) => {
    editor.revealLineInCenter(line);
    editor.setPosition({ lineNumber: line, column });
    editor.focus();
  });
