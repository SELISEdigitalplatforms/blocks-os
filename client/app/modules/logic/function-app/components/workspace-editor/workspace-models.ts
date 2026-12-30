import type { Monaco } from "@monaco-editor/react";
import { WORKSPACE_PATHS as P } from "@/modules/logic/function-app/constants/function-app.constant";
import { languageOf } from "@/modules/logic/function-app/utils/workspace";

/** Every workspace file is a Monaco model at `file:///<path>`: the address the TypeScript worker resolves imports to. */
export const MODEL_ROOT = "file:///";

export const modelUriOf = (path: string) => `${MODEL_ROOT}${path}`;

const SOURCE_ROOTS = [P.FUNCTIONS, P.MIDDLEWARE, P.LIB, P.SETTINGS];

/**
 * Files that become models: TypeScript under functions/, middleware/, lib/ and init.ts, and the JSON settings. Not
 * package.json (no TypeScript, read-only) and not `.d.ts` (the SDK types live under `file:///node_modules/`).
 */
export const isModelFile = (path: string) => {
  if (path === P.PACKAGE_JSON || path.endsWith(".d.ts")) return false;
  const inRoot = path === P.INIT || SOURCE_ROOTS.some((root) => path.startsWith(root));
  return inRoot && (path.endsWith(".ts") || path.endsWith(".json"));
};

/** The workspace path a model address stands for, or `null` for the SDK types, library files and anything else. */
export const workspacePathOf = (uri: { scheme: string; path: string; toString: () => string }) => {
  if (uri.scheme !== "file") return null;
  const path = uri.path.replace(/^\//, "");
  return isModelFile(path) ? path : null;
};

/** What the manager needs from the app: file text by hash, and a save that goes the way every save goes. */
export interface IWorkspaceModelIo {
  read: (path: string, hash: string | null) => Promise<string>;
  save: (path: string, content: string) => Promise<void>;
  onSaveError: (path: string, error: unknown) => void;
}

export interface IModelFile {
  path: string;
  hash: string | null;
}

type EditorInstance = ReturnType<Monaco["editor"]["getEditors"]>[number];
type Model = NonNullable<ReturnType<EditorInstance["getModel"]>>;

/** Pause (ms) after the last change to a file nobody is editing before it is saved. */
export const BACKGROUND_SAVE_MS = 400;
const READ_BATCH = 6;

/** Uri strings of the models the manager keeps: the editor wrapper must not dispose them when its editor closes. */
const owned = new Set<string>();

export const isOwnedModel = (model: { uri?: { toString: () => string } }) =>
  !!model.uri && owned.has(model.uri.toString());

interface ITracked {
  model: Model;
  listener: { dispose: () => void };
  hash: string | null;
  saved: string;
  timer: ReturnType<typeof setTimeout> | null;
}

/** A model that an editor shows (and can type in) saves through that editor's draft; the others save from here. */
const typedInByEditor = (monaco: Monaco, model: Model) =>
  monaco.editor
    .getEditors()
    .some((editor) => editor.getModel() === model && !editor.getRawOptions().readOnly);

const shownByEditor = (monaco: Monaco, model: Model) =>
  monaco.editor.getEditors().some((editor) => editor.getModel() === model);

/**
 * One Monaco model per project file, so the TypeScript worker knows every file: Go to Definition, Find All References
 * and Rename reach files that have no editor open. A file nobody has open follows the saved text; a change made to it
 * from outside an editor (a rename in another file) is saved here, as a draft change like any other save.
 */
class WorkspaceModels {
  private readonly tracked = new Map<string, ITracked>();
  private syncing = false;
  private queue: Promise<void> = Promise.resolve();
  private disposed = false;

  constructor(
    private readonly monaco: Monaco,
    private io: IWorkspaceModelIo,
  ) {}

  setIo(io: IWorkspaceModelIo) {
    this.io = io;
  }

  /** Brings the models in line with the files: new ones are created, unopened ones follow the saved text, gone ones are dropped. */
  async sync(files: readonly IModelFile[]) {
    const wanted = files.filter((file) => isModelFile(file.path));
    const paths = new Set(wanted.map((file) => file.path));
    [...this.tracked.keys()].filter((path) => !paths.has(path)).forEach((path) => this.drop(path));
    for (let at = 0; at < wanted.length; at += READ_BATCH) {
      await Promise.all(wanted.slice(at, at + READ_BATCH).map((file) => this.syncFile(file)));
      if (this.disposed) return;
    }
  }

  private async syncFile(file: IModelFile) {
    const uri = this.monaco.Uri.parse(modelUriOf(file.path));
    const existing = this.monaco.editor.getModel(uri);
    const current = this.tracked.get(file.path);
    if (
      existing &&
      (current?.hash === file.hash || shownByEditor(this.monaco, existing) || current?.timer)
    ) {
      this.adopt(file, existing);
      return;
    }
    let text: string;
    try {
      text = await this.io.read(file.path, file.hash);
    } catch {
      return; // not readable now: this file is not navigable until the next sync
    }
    if (this.disposed) return;
    const model = this.monaco.editor.getModel(uri);
    if (!model) {
      this.adopt(file, this.monaco.editor.createModel(text, languageOf(file.path), uri), text);
      return;
    }
    const tracked = this.adopt(file, model, text);
    if (!shownByEditor(this.monaco, model) && !tracked.timer && model.getValue() !== text)
      this.setText(model, text);
    tracked.saved = text;
  }

  private adopt(file: IModelFile, model: Model, text?: string): ITracked {
    owned.add(model.uri.toString());
    const current = this.tracked.get(file.path);
    if (current?.model === model) {
      current.hash = file.hash;
      return current;
    }
    current?.listener.dispose();
    const next: ITracked = {
      model,
      hash: file.hash,
      saved: text ?? model.getValue(),
      timer: null,
      listener: model.onDidChangeContent(() => this.changed(file.path)),
    };
    this.tracked.set(file.path, next);
    return next;
  }

  private setText(model: Model, text: string) {
    this.syncing = true;
    try {
      model.setValue(text);
    } finally {
      this.syncing = false;
    }
  }

  private changed(path: string) {
    const tracked = this.tracked.get(path);
    if (this.syncing || !tracked || this.disposed) return;
    if (tracked.timer) clearTimeout(tracked.timer);
    tracked.timer = setTimeout(() => this.persist(path), BACKGROUND_SAVE_MS);
  }

  /** Saves a file nobody types in. A file with an editor saves through the editor's draft, so it is left alone here. */
  private persist(path: string) {
    const tracked = this.tracked.get(path);
    if (!tracked) return;
    tracked.timer = null;
    const { model } = tracked;
    if (model.isDisposed() || typedInByEditor(this.monaco, model)) return;
    const text = model.getValue();
    if (text === tracked.saved) return;
    this.queue = this.queue.then(async () => {
      try {
        await this.io.save(path, text);
        tracked.saved = text;
      } catch (error) {
        this.io.onSaveError(path, error);
        tracked.hash = null; // the next sync reads the file again and shows what is really saved
      }
    });
  }

  /** Waits for the saves that are running. */
  flushed() {
    return this.queue;
  }

  private drop(path: string) {
    const tracked = this.tracked.get(path);
    if (!tracked) return;
    this.tracked.delete(path);
    tracked.listener.dispose();
    if (tracked.timer) clearTimeout(tracked.timer);
    owned.delete(tracked.model.uri.toString());
    if (!tracked.model.isDisposed() && !shownByEditor(this.monaco, tracked.model))
      tracked.model.dispose();
  }

  /** Saves what is waiting, then lets go of every model (the ones an editor still shows go when that editor closes). */
  dispose() {
    this.tracked.forEach((tracked, path) => {
      if (tracked.timer) {
        clearTimeout(tracked.timer);
        this.persist(path);
      }
    });
    this.disposed = true;
    [...this.tracked.keys()].forEach((path) => this.drop(path));
  }
}

let current: { manager: WorkspaceModels; monaco: Monaco; count: number } | null = null;

export interface IWorkspaceModelsHandle {
  sync: (files: readonly IModelFile[]) => Promise<void>;
  release: () => void;
}

/** Counted: the models stay while any editor needs them, and go when the last one lets go. */
export const acquireWorkspaceModels = (
  monaco: Monaco,
  io: IWorkspaceModelIo,
): IWorkspaceModelsHandle => {
  if (current?.monaco !== monaco) {
    current?.manager.dispose();
    current = { manager: new WorkspaceModels(monaco, io), monaco, count: 0 };
  }
  const mine = current;
  mine.count++;
  mine.manager.setIo(io);
  let released = false;
  return {
    sync: (files) => mine.manager.sync(files),
    release: () => {
      if (released) return;
      released = true;
      mine.count--;
      if (mine.count > 0) return;
      mine.manager.dispose();
      if (current === mine) current = null;
    },
  };
};

/** Test hook: wait for the background saves of the current manager. */
export const settleWorkspaceModels = () => current?.manager.flushed() ?? Promise.resolve();
