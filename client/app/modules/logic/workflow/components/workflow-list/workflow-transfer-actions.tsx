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
 * The list header's transfer buttons, icon-only as in the Data Gateway: Import, and Export, which exports the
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
        icon={<FolderInput className="h-4 w-4" aria-hidden="true" />}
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
            <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
          ) : (
            <Download className="h-4 w-4" aria-hidden="true" />
          )
        }
        count={count}
        disabled={(!count && !canExportAll) || !!pendingSelection}
        onClick={() => void startExport(count ? { workflowIds: selectedIds } : { all: true })}
      />
      <WorkflowImportDialog open={importOpen} onOpenChange={setImportOpen} />
    </>
  );
};
