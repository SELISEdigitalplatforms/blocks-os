import { Download, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { useWorkflowExport } from "@/modules/logic/workflow/hooks/use-workflow-transfer";

type Props = {
  /** The workflows selected on this page. */
  selectedIds: string[];
  /** False when the list is empty. */
  canExportAll: boolean;
};

/** The list header's transfer buttons: Export selected (n), Export all. */
export const WorkflowTransferActions = ({ selectedIds, canExportAll }: Props) => {
  const { t } = useT("logic.workflow");
  const { startExport, pendingSelection } = useWorkflowExport();
  const exportingSelected = !!pendingSelection && "workflowIds" in pendingSelection;
  const exportingAll = !!pendingSelection && "all" in pendingSelection;
  const icon = (running: boolean) =>
    running ? (
      <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
    ) : (
      <Download className="h-4 w-4" aria-hidden="true" />
    );

  return (
    <>
      <Button
        type="button"
        size="sm"
        variant="ghost"
        className="gap-2 text-primary hover:text-primary"
        disabled={!selectedIds.length || exportingSelected}
        onClick={() => void startExport({ workflowIds: selectedIds })}
      >
        {icon(exportingSelected)}
        {t("WORKFLOW_TRANSFER.EXPORT_SELECTED", { count: selectedIds.length })}
      </Button>
      <Button
        type="button"
        size="sm"
        variant="ghost"
        className="gap-2 text-primary hover:text-primary"
        disabled={!canExportAll || exportingAll}
        onClick={() => void startExport({ all: true })}
      >
        {icon(exportingAll)}
        {t("WORKFLOW_TRANSFER.EXPORT_ALL")}
      </Button>
    </>
  );
};
