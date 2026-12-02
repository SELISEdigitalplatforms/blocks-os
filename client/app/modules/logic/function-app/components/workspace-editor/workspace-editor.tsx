import { useEffect, useRef, useState } from "react";
import Editor, { DiffEditor, type Monaco, type OnMount } from "@monaco-editor/react";
import { useTheme } from "@seliseblocks/genesis-os/hooks";
import { typescriptApi } from "@/modules/logic/lib/monaco-loader";

/**
 * Types of the handler arguments, so a function file type-checks in the editor without the SDK installed in the
 * browser. The build type-checks against the real SDK.
 */
const HANDLER_TYPES = `
declare interface FnInput { method: string; path: string; params: Record<string, string>; query: Record<string, string>; headers: Record<string, string>; body: any; }
declare interface FnContext {
  config: Record<string, string>;
  secret(name: string): Promise<string | undefined>;
  context: { userId?: string; tenantId: string; roles: string[]; permissions: string[]; organizationId?: string };
  blocks: any; db: any; cache: any; queue: any;
  log: { debug(m: string, d?: unknown): void; info(m: string, d?: unknown): void; warn(m: string, d?: unknown): void; error(m: string, d?: unknown): void };
}
declare type Next = () => Promise<unknown>;
`;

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
    esModuleInterop: true,
    noEmit: true,
    lib: ["esnext", "dom"],
  });
  typescript.typescriptDefaults.setDiagnosticsOptions({
    noSyntaxValidation: false,
    noSemanticValidation: false,
    // 2307 / 7016 / 2792: imports of `@lib/…` and npm packages resolve in the build, not in the browser.
    diagnosticCodesToIgnore: [2307, 7016, 2792],
  });
  typescript.typescriptDefaults.addExtraLib(HANDLER_TYPES, "file:///blocks-function-app.d.ts");
};

const BASE_OPTIONS = {
  minimap: { enabled: false },
  scrollBeyondLastLine: false,
  automaticLayout: true,
  fontSize: 13,
  lineHeight: 20,
  tabSize: 2,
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

  return (
    <Editor
      path={`file:///${path}`}
      language={language}
      value={value}
      height={height}
      theme={theme ?? (resolvedTheme === "dark" ? "vs-dark" : "vs")}
      beforeMount={(monaco) => {
        configureTypeScript(monaco);
        registerQuickFix(monaco);
        beforeMount?.(monaco);
      }}
      onMount={(editor, monaco) => {
        setMounted({ editor, monaco });
        onMount?.(editor, monaco);
      }}
      onChange={(next) => onChange?.(next ?? "")}
      options={{ ...BASE_OPTIONS, ...options, readOnly, ariaLabel }}
    />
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
