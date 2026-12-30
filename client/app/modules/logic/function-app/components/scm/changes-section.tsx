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
import { changeList, changeMarkOf, type IChange } from "@/modules/logic/function-app/utils/workspace";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";

const ICON = "h-4 w-4";
const DISCARD_KEY = "SCM.DISCARD";

interface IChangeRowProps {
  change: IChange;
  copy: IWorkingCopy;
  onDiscard: (change: IChange) => void;
}

const ChangeRow = ({ change, copy, onDiscard }: Readonly<IChangeRowProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { file, renamedFrom } = change;
  const mark = changeMarkOf(change, copy.conflicts);
  const { name, folder } = splitPath(file.path);
  const deleted = file.status === "deleted";
  const open = () => {
    if (mark === "C") openMerge(file.path);
    // A rename keeps the content: there is nothing to compare, the file itself opens.
    else if (renamedFrom) openFile(file.path);
    else openDiff({ path: file.path, from: copy.baseCommitId, to: DRAFT });
  };
  const title = renamedFrom ? t("SCM.RENAMED_FROM", { from: renamedFrom, to: file.path }) : file.path;
  return (
    <div className="wb-row" data-deleted={deleted}>
      <button type="button" className="wb-row-main" style={{ paddingLeft: 20 }} onClick={open} title={title}>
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
        <button type="button" className="wb-icon-btn" title={t(DISCARD_KEY)} aria-label={t(DISCARD_KEY)} onClick={() => onDiscard(change)}>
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

/** What the discard confirm asks about: one change (a file, or both paths of a rename) or every change. */
type Pending = { change: IChange } | { all: true } | null;

/** "Changes (N)": the files that differ from the last saved version, with diff, discard and open actions. */
export const ChangesSection = ({ copy, pendingAll, onPendingAllChange }: Readonly<{ copy: IWorkingCopy; pendingAll: boolean; onPendingAllChange: (open: boolean) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [expanded, setExpanded] = useState(true);
  const [pendingChange, setPendingChange] = useState<IChange | null>(null);
  const discard = useDiscardChanges();
  const changes = changeList(copy);
  let pending: Pending = null;
  if (pendingAll) pending = { all: true };
  else if (pendingChange) pending = { change: pendingChange };

  const discardText = (change: IChange) =>
    change.renamedFrom ? t("SCM.DISCARD_RENAME_TEXT", { from: change.renamedFrom }) : t("SCM.DISCARD_FILE_TEXT");

  const close = () => {
    setPendingChange(null);
    onPendingAllChange(false);
  };

  const confirm = async () => {
    if (!pending) return;
    const change = "change" in pending ? pending.change : null;
    const path = change?.renamedFrom ? [change.file.path, change.renamedFrom] : (change?.file.path ?? null);
    try {
      await discard.mutateAsync({ version: copy.version, path });
      showSuccessToast({ description: change ? t("SCM.DISCARDED_FILE", { name: splitPath(change.file.path).name }) : t("SCM.DISCARDED_ALL") });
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
        <span className="scm-count">{changes.length}</span>
        <span className="wb-acts">
          <button
            type="button"
            className="wb-icon-btn"
            title={t("SCM.DISCARD_ALL")}
            aria-label={t("SCM.DISCARD_ALL")}
            disabled={changes.length === 0}
            onClick={() => onPendingAllChange(true)}
          >
            <Undo2 className={ICON} />
          </button>
        </span>
      </div>
      {expanded && changes.length === 0 && <p className="scm-empty">{t("SCM.NO_CHANGES")}</p>}
      {expanded && changes.map((change) => <ChangeRow key={change.file.path} change={change} copy={copy} onDiscard={setPendingChange} />)}
      <ConfirmDialog
        open={pending !== null}
        onOpenChange={(next) => !next && close()}
        title={pending && "change" in pending ? t("SCM.DISCARD_FILE_TITLE", { name: splitPath(pending.change.file.path).name }) : t("SCM.DISCARD_ALL_TITLE")}
        description={pending && "change" in pending ? discardText(pending.change) : t("SCM.DISCARD_ALL_TEXT", { count: changes.length })}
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
