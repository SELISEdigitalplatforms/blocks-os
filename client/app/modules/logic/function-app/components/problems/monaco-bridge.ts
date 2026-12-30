import type { Monaco } from "@monaco-editor/react";
import { typescriptApi } from "@/modules/logic/lib/monaco-loader";
import { PACKAGE_MARKER_OWNER, type IMarkerLike } from "@/modules/logic/function-app/components/problems/problem-model";
import { useProblemsStore } from "@/modules/logic/function-app/components/problems/problems-store";
import { CLIENT_LIB_ROOT, SDK_LIB_FILES } from "@/modules/logic/function-app/constants/sdk-types";
import { useFnRulesStore } from "@/modules/logic/function-app/hooks/fn-rules-store";
import type { ISdkTypes } from "@/modules/logic/function-app/types/fn-rules.types";
import { CLIENT_TYPE_FILES } from "@/modules/logic/function-app/constants/client-types";
import { ACTION_TYPES_URI } from "@/modules/logic/function-app/utils/action-types";
import type { IMissingImport } from "@/modules/logic/function-app/utils/code-scan";

/**
 * The parts of Monaco that the Problems and IntelliSense features use: the typed SDK (global author types, and `@seliseblocks/client` for `ctx.blocks`), the
 * "Add package" code action, the markers of imports that are not installed, and the list of markers for the panel.
 */

const ADD_PACKAGE_COMMAND = "blocks.functions.addPackage";
const PACKAGE_MARKER_SOURCE = "blocks-functions-packages";

let sdkInstalled = false;
let actionRegistered = false;
let sdkLibs: { version: string; handles: { dispose: () => void }[] } | null = null;

type TypeScriptApi = NonNullable<ReturnType<typeof typescriptApi>>;

/** Puts the SDK files in the editor, replacing the ones before (the built-in default, then the service's). */
const setSdkLibs = (typescript: TypeScriptApi, sdk: ISdkTypes) => {
  if (sdkLibs?.version === sdk.version) return;
  sdkLibs?.handles.forEach((handle) => handle.dispose());
  const handles = Object.entries(SDK_LIB_FILES).flatMap(([name, uri]) => {
    const text = sdk.files[name];
    return text === undefined ? [] : [typescript.typescriptDefaults.addExtraLib(text, uri)];
  });
  sdkLibs = { version: sdk.version, handles };
};

/**
 * Makes the global `FnHandler`, `FnContext`, ... types (no import line) and `ctx.` (also `ctx.blocks.`) completion and
 * hover docs work in every file. The SDK files are the Function BE's (`GET /manage/sdk-types`); they replace the loose
 * default as soon as they arrive.
 */
export const installSdkTypes = (monaco: Monaco) => {
  if (sdkInstalled) return;
  const typescript = typescriptApi(monaco);
  if (!typescript) return;
  sdkInstalled = true;
  setSdkLibs(typescript, useFnRulesStore.getState().sdkTypes);
  useFnRulesStore.subscribe((state) => setSdkLibs(typescript, state.sdkTypes));
  for (const [name, text] of Object.entries(CLIENT_TYPE_FILES)) {
    typescript.typescriptDefaults.addExtraLib(text, `${CLIENT_LIB_ROOT}${name}`);
  }
};

let actionTypesLib: { handle: { dispose: () => void }; text: string } | null = null;

/**
 * Gives the editor the generated `blocks-actions.d.ts` (from `.blocks/actions.json` and the functions with the `action`
 * trigger), so `ctx.send.workflow.<name>(payload)` is typed. Replaces the previous text; the same text is not set twice.
 */
export const setActionTypes = (monaco: Monaco, text: string) => {
  if (actionTypesLib?.text === text) return;
  const typescript = typescriptApi(monaco);
  if (!typescript) return;
  actionTypesLib?.handle.dispose();
  actionTypesLib = { handle: typescript.typescriptDefaults.addExtraLib(text, ACTION_TYPES_URI), text };
};

/** "Add package" on a package marker: the quick fix (light bulb, Ctrl+.) calls the store's `addPackage`. */
export const registerAddPackageAction = (monaco: Monaco, title: (name: string) => string) => {
  if (actionRegistered) return;
  actionRegistered = true;
  monaco.editor.registerCommand(ADD_PACKAGE_COMMAND, (_accessor: unknown, name: string) => {
    useProblemsStore.getState().addPackage?.(name)?.catch(() => undefined);
  });
  monaco.languages.registerCodeActionProvider("typescript", {
    provideCodeActions: (_model, _range, context) => {
      const actions = context.markers
        .filter((marker) => marker.source === PACKAGE_MARKER_SOURCE && typeof marker.code === "string")
        .map((marker) => {
          const name = marker.code as string;
          const text = title(name);
          return { title: text, kind: "quickfix", diagnostics: [marker], isPreferred: true, command: { id: ADD_PACKAGE_COMMAND, title: text, arguments: [name] } };
        });
      return { actions, dispose: () => undefined };
    },
  });
};

/** Copies Monaco's markers (all open files) into the store. Returns what stops the watching. */
export const watchMarkers = (monaco: Monaco): (() => void) => {
  const sync = () => useProblemsStore.getState().setMarkers(monaco.editor.getModelMarkers({}) as IMarkerLike[]);
  const subscription = monaco.editor.onDidChangeMarkers(sync);
  sync();
  return () => subscription.dispose();
};

/** Puts a warning under each import of a missing package, in the models that are open (`message` is translated). */
export const showPackageMarkers = (monaco: Monaco, missing: readonly IMissingImport[], message: (name: string) => string) => {
  monaco.editor.getModels().forEach((model) => {
    const path = model.uri.path.replace(/^\//, "");
    const markers = missing
      .filter((item) => item.path === path)
      .map((item) => ({
        severity: monaco.MarkerSeverity.Warning,
        message: message(item.name),
        source: PACKAGE_MARKER_SOURCE,
        code: item.name,
        startLineNumber: item.line,
        endLineNumber: item.line,
        startColumn: item.startColumn,
        endColumn: item.endColumn,
      }));
    monaco.editor.setModelMarkers(model, PACKAGE_MARKER_OWNER, markers);
  });
};
