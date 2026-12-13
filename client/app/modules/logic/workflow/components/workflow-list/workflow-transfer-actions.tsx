import { useState } from "react";
import { Download, FolderInput, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { TransferIconButton } from "@/components/data-transfer";
import { WorkflowImportDialog } from "@/modules/logic/workflow/components/workflow-import-dialog";
import { useWorkflowExport } from "@/modules/logic/workflow/hooks/use-workflow-transfer";

type Props = {
  /** The workflows selected on this page. */
  selectedIds: string[];
  /** False when the list is empty. */
  canExportAll: boolean;
};

/**
 * The list header's transfer buttons, with an icon and a label: Import, and Export, which exports the
 * selected workflows, or all of them when none is selected.
 */
export const WorkflowTransferActions = ({ selectedIds, canExportAll }: Props) => {
  const { t } = useT("logic.workflow");
  const [importOpen, setImportOpen] = useState(false);
  const { startExport, pendingSelection } = useWorkflowExport();
  const count = selectedIds.length;

  return (
    <>
      <TransferIconButton
        label={t("IMPORT_WORKFLOW.IMPORT")}
        text={t("IMPORT_WORKFLOW.IMPORT")}
        icon={<FolderInput className="h-3.5 w-3.5" aria-hidden="true" />}
        onClick={() => setImportOpen(true)}
      />
      <TransferIconButton
        label={
          count
            ? t("WORKFLOW_TRANSFER.EXPORT_SELECTED", { count })
            : t("WORKFLOW_TRANSFER.EXPORT_ALL")
        }
        icon={
          pendingSelection ? (
            <Loader2 className="h-3.5 w-3.5 animate-spin" aria-hidden="true" />
          ) : (
            <Download className="h-3.5 w-3.5" aria-hidden="true" />
          )
        }
        text={t("WORKFLOW_TRANSFER.EXPORT")}
        count={count}
        disabled={(!count && !canExportAll) || !!pendingSelection}
        onClick={() => void startExport(count ? { workflowIds: selectedIds } : { all: true })}
      />
      <WorkflowImportDialog open={importOpen} onOpenChange={setImportOpen} />
    </>
  );
};
