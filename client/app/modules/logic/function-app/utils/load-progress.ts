import type { EditorChunkStatus } from "@/modules/logic/function-app/utils/editor-chunk";

export type LoadStep = "files" | "editor" | "ready";

export interface ILoadProgress {
  step: LoadStep;
  /** 0-100, from what has really arrived. */
  value: number;
  labelKey: string;
}

const STEPS: Record<LoadStep, ILoadProgress> = {
  files: { step: "files", value: 25, labelKey: "WORKBENCH.LOAD_FILES" },
  editor: { step: "editor", value: 70, labelKey: "WORKBENCH.LOAD_EDITOR" },
  ready: { step: "ready", value: 100, labelKey: "WORKBENCH.LOAD_READY" },
};

/** Where the first load is: waiting for the file list, then for the editor chunk, then done. */
export const loadProgressOf = (hasWorkspace: boolean, editor: EditorChunkStatus): ILoadProgress => {
  if (!hasWorkspace) return STEPS.files;
  return editor === "loading" ? STEPS.editor : STEPS.ready;
};
