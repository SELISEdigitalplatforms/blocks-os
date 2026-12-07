import { useCallback } from "react";
import { useMutation } from "@tanstack/react-query";
import { tStatic } from "@seliseblocks/genesis-os";
import { toast } from "@/hooks/use-toast";
import { transferErrorBody } from "@/components/data-transfer/data-transfer.service";
import type { UnwrappedEnvelope } from "@/components/import-review";
import { scheduleService } from "@/modules/logic/scheduler/services/schedule.service";
import { scheduleTransferErrorText } from "@/modules/logic/scheduler/utils/schedule-transfer";
import type {
  ScheduleExportSelection,
  ScheduleTransferItem,
} from "@/modules/logic/scheduler/types/schedule.service.type";

/*
 * Schedule export and import (story #258 S4). The jobs and "finished" notifications are S2's; this hook
 * starts them.
 */

const text = (key: string) => tStatic("logic.scheduler", `SCHEDULE_TRANSFER.${key}`);

/** Export of one, selected or all schedules as a background job ("export finished" comes from S2). */
export const useScheduleExport = () => {
  const { mutateAsync, isPending } = useMutation({ mutationFn: scheduleService.startExport });

  const startExport = useCallback(
    async (selection: ScheduleExportSelection): Promise<boolean> => {
      try {
        await mutateAsync(selection);
        toast({ variant: "success", title: text("EXPORT_STARTED") });
        return true;
      } catch (error) {
        toast({
          variant: "destructive",
          title: text("EXPORT_FAILED"),
          // A failure without a code (network) has only the title: S1's fallback text speaks of importing.
          description: transferErrorBody(error) ? scheduleTransferErrorText(error) : undefined,
        });
        return false;
      }
    },
    [mutateAsync],
  );

  return { startExport, isExporting: isPending };
};

/** Read, preview and apply of an import file. Apply success shows "Import started". */
export const useScheduleImport = () => {
  const read = useMutation({ mutationFn: scheduleService.readImportFile });

  const preview = useMutation({
    mutationFn: (envelope: UnwrappedEnvelope<ScheduleTransferItem>) =>
      scheduleService.previewImport({
        items: envelope.items,
        maskedValues: envelope.maskedValues,
        sourceVersion: envelope.schemaVersion,
      }),
  });

  const apply = useMutation({
    mutationFn: scheduleService.applyImport,
    onSuccess: () => toast({ variant: "success", title: text("IMPORT_STARTED") }),
  });

  return { read, preview, apply };
};
