import { useState } from "react";
import { ChevronDown, ChevronRight, FileText, GitCompare, Undo2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { ConfirmDialog } from "@/components/confirm-dialog/confirm-dialog";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { openFile } from "@/modules/logic/function-app/components/workbench/extensions";
import { FileIcon } from "@/modules/logic/function-app/components/workbench/parts/file-icon";
import { splitPath } from "@/modules/logic/function-app/components/scm/scm-logic";
import { openDiff, openMerge } from "@/modules/logic/function-app/components/scm/scm-open";
import { useDiscardChanges } from "@/modules/logic/function-app/components/scm/use-scm";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { DRAFT } from "@/modules/logic/function-app/components/scm/scm.types";
import { changedFiles, markOf } from "@/modules/logic/function-app/utils/workspace";
import type { IWorkingCopy, IWorkspaceFile } from "@/modules/logic/function-app/types/function-app.types";

const ICON = "h-4 w-4";
const DISCARD_KEY = "SCM.DISCARD";

interface IChangeRowProps {
  file: IWorkspaceFile;
  copy: IWorkingCopy;
  onDiscard: (path: string) => void;
}

const ChangeRow = ({ file, copy, onDiscard }: Readonly<IChangeRowProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const mark = markOf(file, copy.conflicts);
  const { name, folder } = splitPath(file.path);
  const deleted = file.status === "deleted";
  const open = () => {
    if (mark === "C") openMerge(file.path);
    else openDiff({ path: file.path, from: copy.baseCommitId, to: DRAFT });
  };
  return (
    <div className="wb-row" data-deleted={deleted}>
      <button type="button" className="wb-row-main" style={{ paddingLeft: 20 }} onClick={open} title={file.path}>
        <FileIcon path={file.path} />
        <span className={`wb-label wb-mark-${mark ?? ""}`} style={{ flex: "none", maxWidth: "60%" }}>
          {name}
        </span>
        <span className="scm-dim">{folder}</span>
        <span className="flex-1" />
        {mark && <span className={`wb-mark wb-mark-${mark}`}>{mark}</span>}
      </button>
      <span className="wb-row-acts">
        <button type="button" className="wb-icon-btn" title={t("SCM.OPEN_DIFF")} aria-label={t("SCM.OPEN_DIFF")} onClick={open}>
          <GitCompare className={ICON} />
        </button>
        <button type="button" className="wb-icon-btn" title={t(DISCARD_KEY)} aria-label={t(DISCARD_KEY)} onClick={() => onDiscard(file.path)}>
          <Undo2 className={ICON} />
        </button>
        {!deleted && (
          <button type="button" className="wb-icon-btn" title={t("SCM.OPEN_FILE")} aria-label={t("SCM.OPEN_FILE")} onClick={() => openFile(file.path)}>
            <FileText className={ICON} />
          </button>
        )}
      </span>
    </div>
  );
};

/** What the discard confirm asks about: one file or every change. */
type Pending = { path: string } | { all: true } | null;

/** "Changes (N)": the files that differ from the last saved version, with diff, discard and open actions. */
export const ChangesSection = ({ copy, pendingAll, onPendingAllChange }: Readonly<{ copy: IWorkingCopy; pendingAll: boolean; onPendingAllChange: (open: boolean) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [expanded, setExpanded] = useState(true);
  const [pendingFile, setPendingFile] = useState<string | null>(null);
  const discard = useDiscardChanges();
  const files = changedFiles(copy);
  let pending: Pending = null;
  if (pendingAll) pending = { all: true };
  else if (pendingFile) pending = { path: pendingFile };

  const close = () => {
    setPendingFile(null);
    onPendingAllChange(false);
  };

  const confirm = async () => {
    if (!pending) return;
    const path = "path" in pending ? pending.path : null;
    try {
      await discard.mutateAsync({ version: copy.version, path });
      showSuccessToast({ description: path ? t("SCM.DISCARDED_FILE", { name: splitPath(path).name }) : t("SCM.DISCARDED_ALL") });
      close();
    } catch (error) {
      showErrorToast({ errors: scmErrorMessage(error, t("SCM.DISCARD_FAILED")) });
    }
  };

  return (
    <section aria-label={t("SCM.CHANGES")}>
      <div className="wb-section-head">
        <button type="button" className="scm-section-toggle" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
          {expanded ? <ChevronDown className={ICON} /> : <ChevronRight className={ICON} />}
          <span>{t("SCM.CHANGES")}</span>
        </button>
        <span className="scm-count">{files.length}</span>
        <span className="wb-acts">
          <button
            type="button"
            className="wb-icon-btn"
            title={t("SCM.DISCARD_ALL")}
            aria-label={t("SCM.DISCARD_ALL")}
            disabled={files.length === 0}
            onClick={() => onPendingAllChange(true)}
          >
            <Undo2 className={ICON} />
          </button>
        </span>
      </div>
      {expanded && files.length === 0 && <p className="scm-empty">{t("SCM.NO_CHANGES")}</p>}
      {expanded && files.map((file) => <ChangeRow key={file.path} file={file} copy={copy} onDiscard={setPendingFile} />)}
      <ConfirmDialog
        open={pending !== null}
        onOpenChange={(next) => !next && close()}
        title={pending && "path" in pending ? t("SCM.DISCARD_FILE_TITLE", { name: splitPath(pending.path).name }) : t("SCM.DISCARD_ALL_TITLE")}
        description={pending && "path" in pending ? t("SCM.DISCARD_FILE_TEXT") : t("SCM.DISCARD_ALL_TEXT", { count: files.length })}
        confirmLabel={t(DISCARD_KEY)}
        cancelLabel={t("common:CANCEL")}
        onConfirm={() => {
          confirm().catch(() => undefined);
        }}
        isPending={discard.isPending}
        destructive
      />
    </section>
  );
};
