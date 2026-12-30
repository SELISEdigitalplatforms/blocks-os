/** The editor action ids Monaco gives Format Document and Format Selection. */
export const FORMAT_ACTIONS = {
  DOCUMENT: "editor.action.formatDocument",
  SELECTION: "editor.action.formatSelection",
} as const;

interface IActionEditor {
  getAction: (id: string) => { isSupported: () => boolean; run: () => Promise<unknown> } | null;
  getRawOptions: () => { readOnly?: boolean };
}

let active: IActionEditor | null = null;

/** The code editor the person used last (focus), so workbench commands know which editor to act on. */
export const setActiveEditor = (editor: IActionEditor | null) => {
  active = editor;
};

export const getActiveEditor = () => active;

/** Runs an editor action on the active editor; false when there is none, it is read-only, or it does not support the action. */
export const runEditorAction = (id: string): boolean => {
  const editor = active;
  if (!editor || editor.getRawOptions().readOnly) return false;
  const action = editor.getAction(id);
  if (!action?.isSupported()) return false;
  action.run().catch(() => undefined);
  return true;
};
