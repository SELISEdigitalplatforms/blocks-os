import { useCallback, useEffect, useRef } from "react";
import type { Monaco, OnMount } from "@monaco-editor/react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { LibUsage } from "@/modules/logic/function-app/components/settings-editor/lib-usage";
import { SaveConflictBanner } from "@/modules/logic/function-app/components/save-conflict/save-conflict";
import { WorkspaceEditor } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";
import type { IEditorTabProps } from "@/modules/logic/function-app/components/workbench/extensions";
import { setActiveEditor, getActiveEditor } from "@/modules/logic/function-app/components/workbench/editors/active-editor";
import { formatForSave } from "@/modules/logic/function-app/components/workspace-editor/format";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { registerDraftFlush, useEditorStatus } from "@/modules/logic/function-app/components/workbench/state/status-store";
import { monacoThemeData, monacoThemeName, THEMES } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import { useFileDraft } from "@/modules/logic/function-app/hooks/use-file-draft";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { languageOf } from "@/modules/logic/function-app/utils/workspace";

/** Typing pause (ms) before the draft is saved. */
export const AUTO_SAVE_MS = 2000;

/** VS Code's editor font and size. */
const EDITOR_OPTIONS = {
  fontFamily: 'Consolas, "Cascadia Code", Menlo, "Courier New", monospace',
  fontSize: 14,
  lineHeight: 20,
  minimap: { enabled: true, renderCharacters: false, scale: 1 },
  renderLineHighlight: "line",
  smoothScrolling: true,
  padding: { top: 2 },
};

type EditorInstance = Parameters<OnMount>[0];

const MARKER_ERROR = 8;
const MARKER_WARNING = 4;

let themesDefined = false;

/** Defines the six workbench themes in Monaco once. */
const defineThemes = (monaco: Monaco) => {
  if (themesDefined) return;
  themesDefined = true;
  THEMES.forEach((theme) => monaco.editor.defineTheme(monacoThemeName(theme.id), monacoThemeData(theme)));
};

/** Alt+Z (also in F1 and the right-click menu): wraps long lines in every code editor, remembered per person. */
const addWordWrapAction = (editor: EditorInstance, monaco: Monaco, label: string) => {
  editor.addAction({
    id: "blocks.toggleWordWrap",
    label,
    keybindings: [monaco.KeyMod.Alt | monaco.KeyCode.KeyZ],
    contextMenuGroupId: "9_view",
    run: () => {
      const { prefs, update } = useWorkbenchPrefs.getState();
      update({ wordWrap: !prefs.wordWrap });
    },
  });
};

/** Cursor and problem counts of one mounted editor, sent to the status bar. */
const watchEditor = (editor: EditorInstance, monaco: Monaco, path: string) => {
  const status = useEditorStatus.getState();
  const countProblems = () => {
    const model = editor.getModel();
    if (!model) return;
    const markers: { severity: number }[] = monaco.editor.getModelMarkers({ resource: model.uri });
    status.setProblems(path, {
      errors: markers.filter((marker) => marker.severity === MARKER_ERROR).length,
      warnings: markers.filter((marker) => marker.severity === MARKER_WARNING).length,
    });
  };
  const cursor = editor.onDidChangeCursorPosition((event) =>
    useEditorStatus.getState().setCursor({ line: event.position.lineNumber, column: event.position.column }),
  );
  const focus = editor.onDidFocusEditorText(() => {
    setActiveEditor(editor);
    const position = editor.getPosition();
    if (position) useEditorStatus.getState().setCursor({ line: position.lineNumber, column: position.column });
  });
  const markers = monaco.editor.onDidChangeMarkers(countProblems);
  countProblems();
  editor.onDidDispose(() => {
    if (getActiveEditor() === (editor as unknown)) setActiveEditor(null);
    cursor.dispose();
    focus.dispose();
    markers.dispose();
  });
};

/**
 * A workspace file in Monaco: the draft saves itself a moment after typing stops (and when the tab closes). A save
 * stopped by a newer version elsewhere shows the conflict banner; nothing is overwritten without the person choosing.
 * When the same file is open in both groups, only the focused group edits it (both show the same text).
 */
export const CodeEditorTab = ({ tab, groupIndex, isActiveGroup }: Readonly<IEditorTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const path = tab.target;
  const draft = useFileDraft(path);
  const { theme } = useWorkbenchTheme();
  const openElsewhere = useEditorStore((state) =>
    state.layout.groups.some((group, index) => index !== groupIndex && group.tabs.some((item) => item.id === tab.id)),
  );
  const readOnly = path === WORKSPACE_PATHS.PACKAGE_JSON || (openElsewhere && !isActiveGroup);
  const canSave = draft.exists && !readOnly && !draft.conflict;
  const setFileState = useEditorStatus((state) => state.setFileState);
  const formatOnSave = useWorkbenchPrefs((state) => state.prefs.formatOnSave);
  const wordWrap = useWorkbenchPrefs((state) => state.prefs.wordWrap);
  const mounted = useRef<{ editor: EditorInstance; monaco: Monaco } | null>(null);

  // The latest values for the timer and the flush, which outlive renders.
  const latest = useRef({ draft, canSave, t, formatOnSave });
  useEffect(() => {
    latest.current = { draft, canSave, t, formatOnSave };
  });

  const save = useCallback(async () => {
    const { draft: current, canSave: allowed, t: translate, formatOnSave: format } = latest.current;
    if (!allowed || !current.isDirty) return;
    setFileState(path, { saving: true });
    try {
      // Format on save: only here, when the save runs (never per keystroke); a file that cannot be formatted saves as it is.
      const target = format ? mounted.current : null;
      const formatted = target ? await formatForSave(target.monaco, target.editor) : null;
      await current.saveDraft(undefined, formatted ?? undefined);
      setFileState(path, { failed: false });
    } catch (error) {
      setFileState(path, { failed: true });
      showErrorToast({ errors: errorInfo(error).message ?? translate("FILES.SAVE_FAILED") });
    } finally {
      setFileState(path, { saving: false });
    }
  }, [path, setFileState]);

  useEffect(() => {
    setFileState(path, { dirty: draft.isDirty });
    if (!draft.isDirty || !canSave) return undefined;
    const timer = setTimeout(() => {
      save().catch(() => undefined);
    }, AUTO_SAVE_MS);
    return () => clearTimeout(timer);
  }, [draft.draft, draft.isDirty, canSave, path, save, setFileState]);

  // Saves on close, and lets rename/delete/deploy save every open draft first.
  useEffect(() => {
    const unregister = registerDraftFlush(`${groupIndex}:${path}`, save);
    return () => {
      unregister();
      save().catch(() => undefined);
    };
  }, [groupIndex, path, save]);

  if (draft.isError) return <div className="wb-editor-empty">{t("WORKBENCH.FILE_LOAD_FAILED")}</div>;
  if (!draft.exists) return <div className="wb-editor-empty">{t("WORKBENCH.FILE_GONE")}</div>;

  return (
    <div className="wb-editor-body">
      {draft.conflict && (
        <div className="p-2">
          <SaveConflictBanner
            path={path}
            conflict={draft.conflict}
            mine={draft.draft}
            onReloadTheirs={draft.reloadTheirs}
            onKeepMine={() => draft.keepMine()}
          />
        </div>
      )}
      <LibUsage path={path} />
      {readOnly && path !== WORKSPACE_PATHS.PACKAGE_JSON && <div className="wb-editor-note">{t("WORKBENCH.EDIT_IN_OTHER_GROUP")}</div>}
      <div className="min-h-0 min-w-0 flex-1">
        {!draft.isLoading && (
          <WorkspaceEditor
            path={path}
            language={languageOf(path)}
            value={draft.draft}
            onChange={draft.setDraft}
            readOnly={readOnly}
            navigation
            ariaLabel={path}
            theme={monacoThemeName(theme.id)}
            options={{ ...EDITOR_OPTIONS, wordWrap: wordWrap ? "on" : "off" }}
            beforeMount={defineThemes}
            onMount={(editor, monaco) => {
              mounted.current = { editor, monaco };
              watchEditor(editor, monaco, path);
              addWordWrapAction(editor, monaco, t("WORKBENCH.TOGGLE_WORD_WRAP"));
            }}
          />
        )}
      </div>
    </div>
  );
};
