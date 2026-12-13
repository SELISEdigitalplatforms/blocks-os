import { useCallback } from "react";
import { useMutation } from "@tanstack/react-query";
import { tStatic } from "@seliseblocks/genesis-os";
import { toast } from "@/hooks/use-toast";
import { transferErrorBody } from "@/components/data-transfer/data-transfer.service";
import {
  transferErrorText,
  transferReasonText,
  transferWarningText,
  type PreviewWarning,
  type UnwrappedEnvelope,
} from "@/components/import-review";
import { workflowService } from "@/modules/logic/workflow/services/workflow.service";
import type {
  WorkflowExportSelection,
  WorkflowTransferItem,
} from "@/modules/logic/workflow/types/workflow.service.type";

/*
 * Workflow export and import (story #258 S3). The jobs and "finished" notifications are S2's; this hook
 * starts them and words the workflow codes. Shared codes keep S1's wording.
 */

const LOGIC_WORKFLOW_MODULE = "logic.workflow";

const WORKFLOW_ERROR_CODES = new Set(["WORKFLOW_EXPORT_SELECTION_INVALID", "WORKFLOW_NOT_FOUND"]);

const WORKFLOW_WARNING_CODES = new Set([
  "NODES_DROPPED",
  "EDGES_DROPPED",
  "ALERT_TARGET_CLEARED",
  "MAILBOX_CLEARED",
  "AGENT_CLEARED",
]);

const text = (key: string, values?: Record<string, string | number>) =>
  tStatic(LOGIC_WORKFLOW_MODULE, `WORKFLOW_TRANSFER.${key}`, values);

/** The text of a refused export or import request: workflow codes here, shared codes as S1 words them. */
export const workflowTransferErrorText = (error: unknown): string => {
  const body = transferErrorBody(error);
  if (body && WORKFLOW_ERROR_CODES.has(body.code)) return text(`ERROR.${body.code}`);
  return transferErrorText(body ?? { code: "" });
};

/** The text of a preview warning. `REFERENCE_MISSING` is an S1 reason code, so it takes the reason wording. */
export const workflowWarningText = (warning: PreviewWarning): string => {
  if (WORKFLOW_WARNING_CODES.has(warning.code)) {
    const count = warning.values?.count;
    return text(`WARNING.${warning.code}`, { count: typeof count === "number" ? count : "" });
  }
  if (warning.code === "REFERENCE_MISSING") {
    return transferReasonText(warning.code, warning.values);
  }
  return transferWarningText(warning);
};

/** The text of a blocked preview row. */
export const workflowBlockedText = (reasonCode: string | null | undefined): string =>
  reasonCode === "INVALID_ITEM"
    ? text("REASON.INVALID_ITEM")
    : transferReasonText(reasonCode ?? "");

/** Export of one, selected or all workflows as a background job ("export finished" comes from S2). */
export const useWorkflowExport = () => {
  const { mutateAsync, isPending, variables } = useMutation({
    mutationFn: workflowService.startExport,
  });

  const startExport = useCallback(
    async (selection: WorkflowExportSelection): Promise<boolean> => {
      try {
        await mutateAsync(selection);
        toast({ variant: "success", title: text("EXPORT_STARTED") });
        return true;
      } catch (error) {
        toast({
          variant: "destructive",
          title: text("EXPORT_FAILED"),
          // A failure without a code (network) has only the title: S1's fallback text speaks of importing.
          description: transferErrorBody(error) ? workflowTransferErrorText(error) : undefined,
        });
        return false;
      }
    },
    [mutateAsync],
  );

  /** The selection whose request is running, if any. */
  const pendingSelection = isPending ? variables : undefined;
  return { startExport, pendingSelection };
};

/** Read, preview and apply of an import file. Apply success shows "Import started". */
export const useWorkflowImport = () => {
  const read = useMutation({ mutationFn: workflowService.readImportFile });

  const preview = useMutation({
    mutationFn: (envelope: UnwrappedEnvelope<WorkflowTransferItem>) =>
      workflowService.previewImport({
        items: envelope.items,
        maskedValues: envelope.maskedValues,
        sourceVersion: envelope.schemaVersion,
      }),
  });

  const apply = useMutation({
    mutationFn: workflowService.applyImport,
    onSuccess: () => toast({ variant: "success", title: text("IMPORT_STARTED") }),
  });

  return { read, preview, apply };
};
