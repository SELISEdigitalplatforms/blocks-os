import { useRef, useState } from "react";
import { DiffEditor, type DiffOnMount, type Monaco } from "@monaco-editor/react";
import { ArrowDown, ArrowUp, FileText, Undo2 } from "lucide-react";
import { tStatic, useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { openFile, type IEditorTabProps } from "@/modules/logic/function-app/components/workbench/extensions";
import { monacoThemeData, monacoThemeName, THEMES } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { languageOf } from "@/modules/logic/function-app/utils/workspace";
import {
  decodeDiffTarget,
  isDraft,
  isTooLargeToCompare,
  revertChange,
  splitPath,
  versionNumbers,
  type ILineChange,
} from "@/modules/logic/function-app/components/scm/scm-logic";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { useFileDiff, useSaveDraftFile, useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import type { IEditorTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import "@/modules/logic/function-app/components/scm/scm.css";

type DiffInstance = Parameters<DiffOnMount>[0];

const OPEN_FILE_KEY = "SCM.OPEN_FILE";

const OPTIONS = {
  fontFamily: 'Consolas, "Cascadia Code", Menlo, "Courier New", monospace',
  fontSize: 14,
  lineHeight: 20,
  readOnly: true,
  originalEditable: false,
  minimap: { enabled: false },
  renderOverviewRuler: true,
  useInlineViewWhenSpaceIsLimited: false,
  automaticLayout: true,
};

let themesDefined = false;
const defineThemes = (monaco: Monaco) => {
  if (themesDefined) return;
  themesDefined = true;
  THEMES.forEach((theme) => monaco.editor.defineTheme(monacoThemeName(theme.id), monacoThemeData(theme)));
};

const sideLabel = (id: string | null) => {
  if (id === null) return tStatic(FUNCTION_APP_MODULE, "SCM.NEW_FILE");
  return isDraft(id) ? tStatic(FUNCTION_APP_MODULE, "SCM.DRAFT") : shortId(id);
};

/** Tab title: "create-order.ts (a41f9c2 ↔ Draft)". */
export const diffTabTitle = (tab: IEditorTab) => {
  const target = decodeDiffTarget(tab.target);
  if (!target) return tab.target;
  return tStatic(FUNCTION_APP_MODULE, "SCM.TAB_DIFF", { name: splitPath(target.path).name, from: sideLabel(target.from), to: sideLabel(target.to) });
};

/** "v12 · Live" / "Draft · your changes · not saved" above each side. */
const useSideTitle = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: versions } = useVersions(VERSIONS_PAGE);
  const { data: settings } = useFunctionAppSettings();
  const numbers = versionNumbers(versions?.items ?? [], versions?.totalCount ?? 0);
  return (id: string | null) => {
    if (id === null) return t("SCM.SIDE_NOTHING");
    if (isDraft(id)) return t("SCM.SIDE_DRAFT");
    const number = numbers.get(id);
    const name = number ? `v${number}` : shortId(id);
    return id === settings?.deployedCommitId ? t("SCM.SIDE_LIVE", { name }) : name;
  };
};

/** Change navigation (previous / next) over Monaco's computed line changes. */
const useChanges = () => {
  const editor = useRef<DiffInstance | null>(null);
  const [changes, setChanges] = useState<ILineChange[]>([]);
  const [current, setCurrent] = useState(0);

  const reveal = (index: number) => {
    const change = changes[index];
    const modified = editor.current?.getModifiedEditor();
    if (!change || !modified) return;
    const line = Math.max(1, change.modifiedStartLineNumber);
    modified.revealLineInCenter(line);
    modified.setPosition({ lineNumber: line, column: 1 });
    setCurrent(index);
  };

  const onMount: DiffOnMount = (instance) => {
    editor.current = instance;
    instance.onDidUpdateDiff(() => {
      const list = (instance.getLineChanges() ?? []) as ILineChange[];
      setChanges(list);
      setCurrent(0);
      // Starts at the first change, like VS Code.
      if (list[0]) instance.getModifiedEditor().revealLineInCenter(Math.max(1, list[0].modifiedStartLineNumber));
    });
  };

  return {
    onMount,
    changes,
    current: Math.min(current, Math.max(0, changes.length - 1)),
    next: () => reveal((current + 1) % Math.max(1, changes.length)),
    previous: () => reveal((current - 1 + changes.length) % Math.max(1, changes.length)),
  };
};

/**
 * The diff editor tab (Monaco, VS Code colors): two versions of one file side by side or inline, change navigation,
 * and — when the right side is the draft — "Revert this change" for the current block.
 */
export const DiffEditorTab = ({ tab }: Readonly<IEditorTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const target = decodeDiffTarget(tab.target);
  const { theme } = useWorkbenchTheme();
  const [sideBySide, setSideBySide] = useState(true);
  const { data: entry, isLoading, isError } = useFileDiff(target ?? {}, { enabled: !!target });
  const { data: copy } = useWorkspace();
  const save = useSaveDraftFile();
  const sideTitle = useSideTitle();
  const nav = useChanges();
  const editsDraft = !!target && isDraft(target.to);

  if (!target) return <div className="wb-editor-empty">{t("SCM.LOAD_FAILED")}</div>;
  if (isError) return <div className="wb-editor-empty">{t("SCM.LOAD_FAILED")}</div>;
  if (isLoading) return <div className="wb-editor-empty">{t("SCM.LOADING")}</div>;

  const original = entry?.oldContent ?? "";
  const modified = entry?.newContent ?? "";

  const revert = async () => {
    const change = nav.changes[nav.current];
    if (!change || !copy) return;
    try {
      await save.mutateAsync({ path: target.path, content: revertChange(original, modified, change), version: copy.version });
      showSuccessToast({ description: t("SCM.REVERTED") });
    } catch (error) {
      showErrorToast({ errors: scmErrorMessage(error, t("SCM.REVERT_FAILED")) });
    }
  };

  if (!entry) {
    return <div className="wb-editor-empty">{t("SCM.NO_DIFFERENCE")}</div>;
  }
  if (isTooLargeToCompare(original, modified)) {
    return (
      <div className="wb-editor-empty">
        <span>{t("SCM.TOO_LARGE")} </span>
        {entry.newContent !== null && editsDraft && (
          <button type="button" className="scm-link" onClick={() => openFile(target.path)}>
            {t(OPEN_FILE_KEY)}
          </button>
        )}
      </div>
    );
  }

  return (
    <div className="scm-editor">
      <div className="scm-editor-bar">
        <span className="min-w-0 truncate">{target.path}</span>
        <span className="wb-acts">
          <span>{nav.changes.length ? t("SCM.CHANGE_OF", { index: nav.current + 1, total: nav.changes.length }) : t("SCM.NO_CHANGE_BLOCKS")}</span>
          <button type="button" className="wb-icon-btn" title={t("SCM.PREVIOUS_CHANGE")} aria-label={t("SCM.PREVIOUS_CHANGE")} disabled={!nav.changes.length} onClick={nav.previous}>
            <ArrowUp className="h-4 w-4" />
          </button>
          <button type="button" className="wb-icon-btn" title={t("SCM.NEXT_CHANGE")} aria-label={t("SCM.NEXT_CHANGE")} disabled={!nav.changes.length} onClick={nav.next}>
            <ArrowDown className="h-4 w-4" />
          </button>
          {editsDraft && (
            <button type="button" className="wb-icon-btn" title={t("SCM.REVERT_CHANGE")} aria-label={t("SCM.REVERT_CHANGE")} disabled={!nav.changes.length || save.isPending} onClick={() => revert()}>
              <Undo2 className="h-4 w-4" />
            </button>
          )}
          {editsDraft && entry.newContent !== null && (
            <button type="button" className="wb-icon-btn" title={t(OPEN_FILE_KEY)} aria-label={t(OPEN_FILE_KEY)} onClick={() => openFile(target.path)}>
              <FileText className="h-4 w-4" />
            </button>
          )}
          <button type="button" className="scm-toggle-btn" aria-pressed={sideBySide} onClick={() => setSideBySide(true)}>
            {t("SCM.SIDE_BY_SIDE")}
          </button>
          <button type="button" className="scm-toggle-btn" aria-pressed={!sideBySide} onClick={() => setSideBySide(false)}>
            {t("SCM.INLINE")}
          </button>
        </span>
      </div>
      {sideBySide && (
        <div className="scm-editor-sides">
          <span>{sideTitle(target.from)}</span>
          <span>{sideTitle(target.to)}</span>
        </div>
      )}
      <div className="min-h-0 flex-1">
        <DiffEditor
          height="100%"
          language={languageOf(target.path)}
          theme={monacoThemeName(theme.id)}
          original={original}
          modified={modified}
          beforeMount={defineThemes}
          onMount={nav.onMount}
          options={{ ...OPTIONS, renderSideBySide: sideBySide }}
        />
      </div>
    </div>
  );
};
