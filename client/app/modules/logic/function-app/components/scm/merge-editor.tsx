import { useMemo, useState } from "react";
import Editor, { type Monaco } from "@monaco-editor/react";
import { AlertTriangle, CheckCircle2, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { monacoThemeData, monacoThemeName, THEMES } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import { useCommit, useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { formatRelativeTime } from "@/modules/logic/functions/utils/format";
import {
  conflictCount,
  parseConflicts,
  resolveEach,
  type BlockChoice,
  type MergePart,
} from "@/modules/logic/function-app/utils/conflict-markers";
import { languageOf } from "@/modules/logic/function-app/utils/workspace";
import { authorName } from "@/modules/logic/function-app/components/scm/scm-logic";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { useConflict, useSaveDraftFile } from "@/modules/logic/function-app/components/scm/use-scm";
import "@/modules/logic/function-app/components/scm/scm.css";

let themesDefined = false;
const defineThemes = (monaco: Monaco) => {
  if (themesDefined) return;
  themesDefined = true;
  THEMES.forEach((theme) => monaco.editor.defineTheme(monacoThemeName(theme.id), monacoThemeData(theme)));
};

type PaneSide = "theirs" | "yours";

interface IPaneProps {
  side: PaneSide;
  parts: MergePart[];
  onAccept: (block: number) => void;
}

type PaneRow = { kind: "line"; no: number; text: string; conflict: boolean } | { kind: "accept"; block: number };

/** The lines one side shows, numbered, with an "accept" row before each conflict block. */
export const paneRows = (parts: MergePart[], side: PaneSide): PaneRow[] => {
  const rows: PaneRow[] = [];
  let block = 0;
  let no = 0;
  for (const part of parts) {
    const conflict = part.kind === "conflict";
    if (conflict) {
      rows.push({ kind: "accept", block });
      block += 1;
    }
    const lines = part.kind === "text" ? part.lines : part[side];
    for (const text of lines) {
      no += 1;
      rows.push({ kind: "line", no, text, conflict });
    }
  }
  return rows;
};

/** One side of the merge (theirs or mine) with its conflict lines marked and "Accept …" above each block. */
const SidePane = ({ side, parts, onAccept }: Readonly<IPaneProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const rows = useMemo(() => paneRows(parts, side), [parts, side]);
  return (
    <pre className="scm-code">
      {rows.map((row) =>
        row.kind === "accept" ? (
          <span key={`accept-${row.block}`} className="scm-code-accept">
            <button type="button" className="scm-link" onClick={() => onAccept(row.block)}>
              {side === "theirs" ? t("SCM.ACCEPT_THEIRS") : t("SCM.ACCEPT_MINE")}
            </button>
          </span>
        ) : (
          <span key={`line-${row.no}`} className="scm-code-line" data-conflict={row.conflict}>
            <span className="scm-code-no">{row.no}</span>
            <span>{row.text}</span>
          </span>
        ),
      )}
    </pre>
  );
};

const blocksOf = (parts: MergePart[]) => parts.filter((part) => part.kind === "conflict").length;

interface IMergeEditorProps {
  path: string;
  /** After the result was saved (no conflict left in this file). */
  onDone: () => void;
  onCancel: () => void;
}

/**
 * Resolves one file a merge left with conflicts: theirs and mine side by side, Accept theirs / mine / both per block,
 * and an editable result. Complete merge saves the result into the draft.
 */
export const MergeEditor = ({ path, onDone, onCancel }: Readonly<IMergeEditorProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { theme } = useWorkbenchTheme();
  const { data: conflict, isLoading, isError, refetch } = useConflict(path);
  const { data: copy } = useWorkspace();
  const { data: theirsCommit } = useCommit(conflict?.theirsCommitId);
  const save = useSaveDraftFile();
  const merged = conflict?.merged ?? "";
  const parts = useMemo(() => parseConflicts(merged), [merged]);
  const [choices, setChoices] = useState<Record<number, BlockChoice>>({});
  const [edited, setEdited] = useState<string | null>(null);
  const result = edited ?? resolveEach(parts, choices);
  const left = conflictCount(result);
  const blocks = blocksOf(parts);

  const choose = (block: number, choice: BlockChoice) => {
    setEdited(null);
    setChoices((current) => ({ ...current, [block]: choice }));
  };

  const complete = async () => {
    if (!copy) return;
    try {
      await save.mutateAsync({ path, content: result, version: copy.version });
      showSuccessToast({ description: t("SCM.MERGED") });
      onDone();
    } catch (error) {
      showErrorToast({ errors: scmErrorMessage(error, t("SCM.MERGE_FAILED")) });
    }
  };

  if (isError) {
    return (
      <div className="wb-editor-empty">
        <span>{t("SCM.LOAD_FAILED")} </span>
        <button type="button" className="scm-link" onClick={() => refetch()}>
          {t("SCM.RETRY")}
        </button>
      </div>
    );
  }
  if (isLoading || !conflict) return <div className="wb-editor-empty">{t("SCM.LOADING")}</div>;

  const theirsName = authorName(theirsCommit?.authorEmail, t("SCM.SOMEONE"));

  return (
    <div className="scm-editor">
      <div className="scm-merge-alert" role="alert">
        <AlertTriangle className="mr-1.5 inline h-3.5 w-3.5" />
        <strong>{t("SCM.MERGE_ALERT", { name: theirsName })}</strong>{" "}
        {theirsCommit && <span>{formatRelativeTime(theirsCommit.createdAt)}</span>}
      </div>
      <div className="scm-merge-panes">
        <div className="scm-merge-pane">
          <div className="scm-pane-title">
            <strong>{t("SCM.THEIRS")}</strong>
            <span>{theirsName}</span>
          </div>
          <SidePane side="theirs" parts={parts} onAccept={(block) => choose(block, "theirs")} />
        </div>
        <div className="scm-merge-pane">
          <div className="scm-pane-title">
            <strong>{t("SCM.MINE")}</strong>
            <span>{t("SCM.YOUR_DRAFT")}</span>
          </div>
          <SidePane side="yours" parts={parts} onAccept={(block) => choose(block, "yours")} />
        </div>
      </div>
      <div className="scm-merge-result">
        <div className="scm-pane-title">
          <strong>{t("SCM.RESULT")}</strong>
          <span>{path}</span>
        </div>
        {blocks > 0 && (
          <div className="scm-merge-blocks">
            {Array.from({ length: blocks }, (_, block) => (
              <span key={`block-${block}`}>
                <span>{t("SCM.BLOCK", { index: block + 1 })} </span>
                <button type="button" className="scm-link" onClick={() => choose(block, "both")}>
                  {t("SCM.ACCEPT_BOTH")}
                </button>
                <span> | </span>
                <button type="button" className="scm-link" onClick={() => choose(block, null)}>
                  {t("SCM.RESET")}
                </button>
              </span>
            ))}
          </div>
        )}
        <div className="min-h-0 flex-1">
          <Editor
            height="100%"
            path={`merge:${path}`}
            language={languageOf(path)}
            theme={monacoThemeName(theme.id)}
            value={result}
            onChange={(value) => setEdited(value ?? "")}
            beforeMount={defineThemes}
            options={{ minimap: { enabled: false }, fontSize: 14, lineHeight: 20, automaticLayout: true }}
          />
        </div>
      </div>
      <div className="scm-merge-foot">
        {left === 0 ? (
          <span className="scm-ok">
            <CheckCircle2 className="mr-1 inline h-3.5 w-3.5" />
            <span>{t("SCM.NO_CONFLICT_LEFT")}</span>
          </span>
        ) : (
          <span>{t("SCM.CONFLICT_BLOCKS_LEFT", { count: left })}</span>
        )}
        <span className="wb-acts">
          <button type="button" className="scm-btn scm-btn-secondary" onClick={onCancel}>
            {t("common:CANCEL")}
          </button>
          <button type="button" className="scm-btn" disabled={left > 0 || save.isPending || !copy} onClick={() => complete()}>
            {save.isPending && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
            <span>{t("SCM.COMPLETE_MERGE")}</span>
          </button>
        </span>
      </div>
    </div>
  );
};
