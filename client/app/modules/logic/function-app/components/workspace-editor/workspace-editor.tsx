import Editor, { DiffEditor, type Monaco } from "@monaco-editor/react";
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

interface IWorkspaceEditorProps {
  path: string;
  language: Language;
  value: string;
  onChange?: (value: string) => void;
  readOnly?: boolean;
  height?: string | number;
  ariaLabel?: string;
}

/** Monaco on one workspace file. The model is keyed by the path, so each file keeps its own undo history. */
export const WorkspaceEditor = ({ path, language, value, onChange, readOnly, height = "100%", ariaLabel }: IWorkspaceEditorProps) => {
  const { resolvedTheme } = useTheme();
  return (
    <Editor
      path={`file:///${path}`}
      language={language}
      value={value}
      height={height}
      theme={resolvedTheme === "dark" ? "vs-dark" : "vs"}
      beforeMount={configureTypeScript}
      onChange={(next) => onChange?.(next ?? "")}
      options={{ ...BASE_OPTIONS, readOnly, ariaLabel }}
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
