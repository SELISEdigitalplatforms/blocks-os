import { useEffect, useRef, useState } from "react";
import Editor, { DiffEditor, type Monaco, type OnMount } from "@monaco-editor/react";
import { useTheme } from "@seliseblocks/genesis-os/hooks";
import { typescriptApi } from "@/modules/logic/lib/monaco-loader";
import { INDENT_SIZE, registerFormatters } from "@/modules/logic/function-app/components/workspace-editor/format";
import { installSdkTypes } from "@/modules/logic/function-app/components/problems/monaco-bridge";
import { registerNavigation, revealPending } from "@/modules/logic/function-app/components/workspace-editor/code-navigation";
import { WorkspaceModelSync } from "@/modules/logic/function-app/components/workspace-editor/workspace-model-sync";
import { isOwnedModel, MODEL_ROOT } from "@/modules/logic/function-app/components/workspace-editor/workspace-models";

let configured = false;

/** TypeScript for workspace files: ESM, strict off, unresolved imports (`@lib/…`, npm) are not flagged here. */
const configureTypeScript = (monaco: Monaco) => {
  if (configured) return;
  const typescript = typescriptApi(monaco);
  if (!typescript) return;
  configured = true;
  typescript.typescriptDefaults.setCompilerOptions({
    target: typescript.ScriptTarget.ESNext,
    module: typescript.ModuleKind.ESNext,
    moduleResolution: typescript.ModuleResolutionKind.NodeJs,
    allowNonTsExtensions: true,
    // As the builder resolves them: files are addressed from the project root, `@lib/*` is `lib/*`.
    baseUrl: MODEL_ROOT,
    paths: { "@lib/*": ["lib/*"] },
    esModuleInterop: true,
    noEmit: true,
    lib: ["esnext", "dom"],
  });
  typescript.typescriptDefaults.setDiagnosticsOptions({
    noSyntaxValidation: false,
    noSemanticValidation: false,
    // 2307 / 7016 / 2792: imports of `@lib/…` and npm packages resolve in the build, not in the browser.
    // 2580 / 2591 / 2503: Node globals (`Buffer`, `process`, the `NodeJS` namespace). The build checks with the Node types;
    // the browser has none, so these would be false errors (e.g. migrated code in lib/migrated).
    diagnosticCodesToIgnore: [2307, 7016, 2792, 2580, 2591, 2503],
  });
  // The worker knows every project file model (not only the ones an editor shows): definitions, references and rename cross files.
  typescript.typescriptDefaults.setEagerModelSync(true);
  // The typed SDK, so `FnContext` and the other author types are global in the editor; the build checks the real one.
  installSdkTypes(monaco);
};

const BASE_OPTIONS = {
  minimap: { enabled: false },
  scrollBeyondLastLine: false,
  automaticLayout: true,
  fontSize: 13,
  lineHeight: 20,
  tabSize: INDENT_SIZE,
  insertSpaces: true,
  detectIndentation: false,
  formatOnType: false,
  formatOnPaste: false,
  stickyScroll: { enabled: true },
  bracketPairColorization: { enabled: true },
} as const;

type Language = "typescript" | "json";

type EditorInstance = Parameters<OnMount>[0];

/** Imports of packages that are not installed get a warning with an "Add package" quick fix. */
const PACKAGE_SOURCE = "blocks-packages";
const ADD_PACKAGE_COMMAND = "blocks.addPackage";
const addPackageHandlers = new Map<string, { onAdd: (name: string) => void; action: (name: string) => string }>();
let quickFixRegistered = false;

const registerQuickFix = (monaco: Monaco) => {
  if (quickFixRegistered) return;
  quickFixRegistered = true;
  monaco.editor.registerCommand(ADD_PACKAGE_COMMAND, (_accessor: unknown, uri: string, name: string) => addPackageHandlers.get(uri)?.onAdd(name));
  monaco.languages.registerCodeActionProvider("typescript", {
    provideCodeActions: (model, _range, context) => {
      const uri = model.uri.toString();
      const handler = addPackageHandlers.get(uri);
      const markers = handler ? context.markers.filter((marker) => marker.source === PACKAGE_SOURCE && typeof marker.code === "string") : [];
      const actions = markers.map((marker) => {
        const name = marker.code as string;
        const title = handler?.action(name) ?? name;
        return { title, kind: "quickfix", diagnostics: [marker], isPreferred: true, command: { id: ADD_PACKAGE_COMMAND, title, arguments: [uri, name] } };
      });
      return { actions, dispose: () => undefined };
    },
  });
};

/**
 * One Monaco model exists per file path and every editor on that file shares it. The editor wrapper disposes the model
 * when its editor closes, which blanked the other side of a split; so the wrapper keeps models, and this drops a model
 * only when no editor shows it any more (a count, checked after the closing editor has detached). A model the workspace
 * keeps for code navigation (see workspace-models) is not dropped here; it goes when the last editor lets go.
 */
export const releaseModel = (monaco: Pick<Monaco, "editor">, model: { isDisposed: () => boolean; dispose: () => void; uri?: { toString: () => string } }) => {
  if (model.isDisposed() || isOwnedModel(model)) return;
  const stillShown = monaco.editor.getEditors().some((editor) => editor.getModel() === model);
  if (!stillShown) model.dispose();
};

/** Where each package is imported: 1-based line and the columns of its name inside the quotes. */
export const importLocations = (code: string, names: readonly string[]) =>
  code.split("\n").flatMap((line, index) => {
    if (!line.includes("import")) return [];
    return names.flatMap((name) => {
      const at = [`"${name}"`, `'${name}'`, `"${name}/`, `'${name}/`].map((needle) => line.indexOf(needle)).find((position) => position >= 0);
      return at === undefined ? [] : [{ name, line: index + 1, start: at + 2, end: at + 2 + name.length }];
    });
  });

export interface IPackageQuickFix {
  missing: string[];
  onAdd: (name: string) => void;
  message: (name: string) => string;
  action: (name: string) => string;
}

interface IWorkspaceEditorProps {
  path: string;
  language: Language;
  value: string;
  onChange?: (value: string) => void;
  readOnly?: boolean;
  height?: string | number;
  ariaLabel?: string;
  /** Marks imports of packages that are not installed, with an "Add package" quick fix. */
  packages?: IPackageQuickFix;
  /** Gives the TypeScript service every project file (Go to Definition, References, Rename across files); for workbench editors. */
  navigation?: boolean;
  /** Monaco theme name; by default the OS light or dark theme. */
  theme?: string;
  /** Extra editor options (fonts, minimap, …) over the defaults. */
  options?: Record<string, unknown>;
  /** Runs after the shared setup, before the editor is created (e.g. to define themes). */
  beforeMount?: (monaco: Monaco) => void;
  onMount?: (editor: EditorInstance, monaco: Monaco) => void;
}

/** Monaco on one workspace file. The model is keyed by the path, so each file keeps its own undo history. */
export const WorkspaceEditor = ({
  path,
  language,
  value,
  onChange,
  readOnly,
  height = "100%",
  ariaLabel,
  packages,
  navigation,
  theme,
  options,
  beforeMount,
  onMount,
}: IWorkspaceEditorProps) => {
  const { resolvedTheme } = useTheme();
  const [mounted, setMounted] = useState<{ editor: EditorInstance; monaco: Monaco } | null>(null);
  const latest = useRef(packages);
  useEffect(() => {
    latest.current = packages;
  });
  const missingKey = packages?.missing.join(",") ?? "";

  useEffect(() => {
    const model = mounted?.editor.getModel();
    if (!mounted || !model) return undefined;
    const uri = model.uri.toString();
    addPackageHandlers.set(uri, {
      onAdd: (name) => latest.current?.onAdd(name),
      action: (name) => latest.current?.action(name) ?? name,
    });
    const missing = missingKey ? missingKey.split(",") : [];
    const markers = importLocations(model.getValue(), missing).map((item) => ({
      severity: mounted.monaco.MarkerSeverity.Warning,
      message: latest.current?.message(item.name) ?? item.name,
      source: PACKAGE_SOURCE,
      code: item.name,
      startLineNumber: item.line,
      endLineNumber: item.line,
      startColumn: item.start,
      endColumn: item.end,
    }));
    mounted.monaco.editor.setModelMarkers(model, PACKAGE_SOURCE, markers);
    return () => {
      addPackageHandlers.delete(uri);
    };
  }, [mounted, missingKey, value]);

  // On close, the file's model goes only when this was the last editor showing it.
  useEffect(() => {
    if (!mounted) return undefined;
    const { editor, monaco } = mounted;
    let model = editor.getModel();
    const follow = editor.onDidChangeModel(() => {
      model = editor.getModel();
    });
    return () => {
      follow.dispose();
      const closing = model;
      if (closing) setTimeout(() => releaseModel(monaco, closing), 0);
    };
  }, [mounted]);

  return (
    <>
      {navigation && mounted && <WorkspaceModelSync monaco={mounted.monaco} />}
      <Editor
        keepCurrentModel
        path={`file:///${path}`}
        language={language}
        value={value}
        height={height}
        theme={theme ?? (resolvedTheme === "dark" ? "vs-dark" : "vs")}
        beforeMount={(monaco) => {
          configureTypeScript(monaco);
          registerQuickFix(monaco);
          registerFormatters(monaco);
          registerNavigation(monaco);
          beforeMount?.(monaco);
        }}
        onMount={(editor, monaco) => {
          setMounted({ editor, monaco });
          revealPending(editor, path);
          onMount?.(editor, monaco);
        }}
        onChange={(next) => onChange?.(next ?? "")}
        options={{ ...BASE_OPTIONS, ...options, readOnly, ariaLabel }}
      />
    </>
  );
};

interface IWorkspaceDiffProps {
  original: string;
  modified: string;
  language: Language;
  sideBySide?: boolean;
  height?: string | number;
}

/** Read-only diff of two versions of a file; unchanged regions fold away like a code review. */
export const WorkspaceDiff = ({ original, modified, language, sideBySide = false, height = "100%" }: IWorkspaceDiffProps) => {
  const { resolvedTheme } = useTheme();
  return (
    <DiffEditor
      height={height}
      language={language}
      theme={resolvedTheme === "dark" ? "vs-dark" : "vs"}
      original={original}
      modified={modified}
      options={{
        ...BASE_OPTIONS,
        readOnly: true,
        renderSideBySide: sideBySide,
        useInlineViewWhenSpaceIsLimited: false,
        hideUnchangedRegions: { enabled: true, contextLineCount: 3, minimumLineCount: 3, revealLineCount: 20 },
      }}
    />
  );
};
