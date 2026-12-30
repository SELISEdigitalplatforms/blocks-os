import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { Monaco } from "@monaco-editor/react";
import { typescriptApi, type MonacoTextModel } from "@/modules/logic/lib/monaco-loader";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { workspacePathOf } from "@/modules/logic/function-app/components/workspace-editor/workspace-models";

/** A place in a file: a cursor, or a selected range. */
export interface ITarget {
  lineNumber: number;
  column: number;
  endLineNumber?: number;
  endColumn?: number;
}

type EditorInstance = ReturnType<Monaco["editor"]["getEditors"]>[number];
type UriLike = { scheme: string; path: string; toString: () => string };

/** A jump to a file that is not open yet waits here until its editor mounts; a wait that nobody collects expires. */
const PENDING_MS = 5000;
const pending = new Map<string, { target: ITarget; at: number }>();

const select = (editor: EditorInstance, target: ITarget) => {
  const range = {
    startLineNumber: target.lineNumber,
    startColumn: target.column,
    endLineNumber: target.endLineNumber ?? target.lineNumber,
    endColumn: target.endColumn ?? target.column,
  };
  editor.setSelection(range);
  editor.revealRangeInCenterIfOutsideViewport(range);
  editor.focus();
};

const editorOnPath = (monaco: Monaco, path: string) =>
  monaco.editor.getEditors().find((editor) => {
    const uri = editor.getModel()?.uri;
    return !!uri && workspacePathOf(uri) === path;
  });

/** Shows the place in an editor that already has the file, or keeps it for the editor that is about to mount. */
export const revealInFile = (monaco: Monaco, path: string, target: ITarget) => {
  const editor = editorOnPath(monaco, path);
  if (editor) {
    select(editor, target);
    return;
  }
  pending.set(path, { target, at: Date.now() });
};

/** Called when an editor mounts on a file: goes to the place a jump asked for, if one is waiting. */
export const revealPending = (editor: EditorInstance, path: string) => {
  const waiting = pending.get(path);
  pending.delete(path);
  if (waiting && Date.now() - waiting.at < PENDING_MS) select(editor, waiting.target);
};

/** Test hook. */
export const forgetPendingReveals = () => pending.clear();

const toTarget = (selection?: ITarget | { lineNumber: number; column: number }): ITarget =>
  selection ?? { lineNumber: 1, column: 1 };

/**
 * A jump to another file (Go to Definition, a reference, a peek result) opens that file as a tab of the group in use and
 * puts the cursor there, instead of Monaco swapping the model of the editor that was clicked, which would show another
 * file under the wrong tab. A jump into the SDK types or a library file goes nowhere (those are not project files);
 * Peek shows them inline. A jump inside the same file is Monaco's own.
 */
export const openFileFromEditor = (
  monaco: Monaco,
  source: EditorInstance,
  resource: UriLike,
  selection?: ITarget,
) => {
  if (source.getModel()?.uri.toString() === resource.toString()) return false;
  const path = workspacePathOf(resource);
  if (!path) return true;
  useEditorStore.getState().open("file", path);
  revealInFile(monaco, path, toTarget(selection));
  return true;
};

interface IRenameLocation {
  fileName: string;
  textSpan: { start: number; length: number };
  prefixText?: string;
  suffixText?: string;
}

interface IRenameInfo {
  canRename: boolean;
  localizedErrorMessage?: string;
  triggerSpan?: { start: number; length: number };
}

interface IRenameWorker {
  getRenameInfo: (file: string, offset: number, options: unknown) => Promise<IRenameInfo>;
  findRenameLocations: (
    file: string,
    offset: number,
    inStrings: boolean,
    inComments: boolean,
    withPrefixAndSuffix: boolean,
  ) => Promise<IRenameLocation[] | undefined>;
}

/** Why a rename is refused, in the shown language (read when the rename is asked for). */
export const RENAME_REJECT = {
  get LIBRARY() {
    return tStatic(FUNCTION_APP_MODULE, "WORKBENCH.RENAME_LIBRARY");
  },
  get UNKNOWN_FILE() {
    return tStatic(FUNCTION_APP_MODULE, "WORKBENCH.RENAME_UNKNOWN_FILE");
  },
};

type Position = { lineNumber: number; column: number };

/** What a rename touches: every place, all in project files. Rejects at once for the SDK, libraries and unknown files. */
const planRename = async (monaco: Monaco, model: MonacoTextModel, position: Position) => {
  const getWorker = await typescriptApi(monaco).getTypeScriptWorker();
  const worker = (await getWorker(model.uri)) as IRenameWorker;
  const file = model.uri.toString();
  const offset = model.getOffsetAt(position);
  const info = await worker.getRenameInfo(file, offset, { allowRenameOfImportPath: false });
  if (model.isDisposed()) return null;
  if (!info.canRename) return { reject: info.localizedErrorMessage ?? RENAME_REJECT.LIBRARY };
  const locations = (await worker.findRenameLocations(file, offset, false, false, true)) ?? [];
  const models = locations.map((location) =>
    monaco.editor.getModel(monaco.Uri.parse(location.fileName)),
  );
  if (models.some((target) => !target)) return { reject: RENAME_REJECT.UNKNOWN_FILE };
  if (models.some((target) => target && workspacePathOf(target.uri) === null))
    return { reject: RENAME_REJECT.LIBRARY };
  return { info, locations, models };
};

/**
 * Rename Symbol (F2) for TypeScript, over every project file. Monaco's own adapter would also rename inside the SDK and
 * library files; this one refuses those first. It is registered `exclusive` so it is the only TypeScript rename provider,
 * whatever order the language service and this code load in.
 */
export const registerRename = (monaco: Monaco) => {
  monaco.languages.registerRenameProvider(
    { language: "typescript", exclusive: true },
    {
      resolveRenameLocation: async (model: MonacoTextModel, position: Position) => {
        const plan = await planRename(monaco, model, position);
        if (!plan) return undefined;
        if ("reject" in plan)
          return {
            range: wordRange(model, position),
            text: wordAt(model, position),
            rejectReason: plan.reject,
          };
        const span = plan.info.triggerSpan;
        if (!span) return undefined;
        const from = model.getPositionAt(span.start);
        const to = model.getPositionAt(span.start + span.length);
        return {
          range: {
            startLineNumber: from.lineNumber,
            startColumn: from.column,
            endLineNumber: to.lineNumber,
            endColumn: to.column,
          },
          text: model.getValueInRange({
            startLineNumber: from.lineNumber,
            startColumn: from.column,
            endLineNumber: to.lineNumber,
            endColumn: to.column,
          }),
        };
      },
      provideRenameEdits: async (model: MonacoTextModel, position: Position, newName: string) => {
        const plan = await planRename(monaco, model, position);
        if (!plan) return undefined;
        if ("reject" in plan) return { edits: [], rejectReason: plan.reject };
        const edits = plan.locations.flatMap((location, at) => {
          const target = plan.models[at];
          if (!target) return [];
          const from = target.getPositionAt(location.textSpan.start);
          const to = target.getPositionAt(location.textSpan.start + location.textSpan.length);
          return [
            {
              resource: target.uri,
              versionId: undefined,
              textEdit: {
                range: {
                  startLineNumber: from.lineNumber,
                  startColumn: from.column,
                  endLineNumber: to.lineNumber,
                  endColumn: to.column,
                },
                text: `${location.prefixText ?? ""}${newName}${location.suffixText ?? ""}`,
              },
            },
          ];
        });
        return { edits };
      },
    },
  );
};

const wordAt = (model: MonacoTextModel, position: Position) =>
  model.getWordAtPosition(position)?.word ?? "";

const wordRange = (model: MonacoTextModel, position: Position) => {
  const word = model.getWordAtPosition(position);
  return {
    startLineNumber: position.lineNumber,
    startColumn: word?.startColumn ?? position.column,
    endLineNumber: position.lineNumber,
    endColumn: word?.endColumn ?? position.column,
  };
};

let registered = false;

/**
 * Go to Definition (F12, Ctrl+click), Peek Definition (Alt+F12), Find All References (Shift+F12) and Rename (F2) are
 * Monaco's own actions: they show in the right-click menu and the Command Palette once a provider answers for the file's
 * language, and hide when the editor is read-only (rename). The TypeScript service answers them; what it needs from here
 * is every project file as a model (see workspace-models) and the two pieces below.
 */
export const registerNavigation = (monaco: Monaco) => {
  if (registered) return;
  registered = true;
  monaco.editor.registerEditorOpener({
    openCodeEditor: (source: EditorInstance, resource: UriLike, selection?: ITarget) =>
      openFileFromEditor(monaco, source, resource, selection),
  });
  registerRename(monaco);
};

/** Test hook: forget that navigation was registered. */
export const forgetNavigation = () => {
  registered = false;
};
