import { useState } from "react";
import { Download, FolderInput, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { TransferIconButton } from "@/components/data-transfer";
import { ScheduleImportDialog } from "@/modules/logic/scheduler/components/schedule-import-dialog";
import { useScheduleExport } from "@/modules/logic/scheduler/hooks/use-schedule-transfer";

type Props = {
  /** The schedules selected on this page. */
  selectedIds: string[];
  /** False while the list loads or when it is empty. */
  canExport: boolean;
  /** Called after an export request is accepted (the page clears its selection). */
  onExported: () => void;
};

/**
 * The Schedules title row's transfer buttons, with an icon and a label: Import, and Export, which exports
 * the selected schedules, or all of them when none is selected.
 */
export const ScheduleTransferActions = ({ selectedIds, canExport, onExported }: Props) => {
  const { t } = useT("logic.scheduler");
  const [importOpen, setImportOpen] = useState(false);
  const { startExport, isExporting } = useScheduleExport();
  const count = selectedIds.length;

  const exportSchedules = async () => {
    const accepted = await startExport(count ? { itemIds: selectedIds } : { all: true });
    if (accepted) onExported();
  };

  return (
    <div className="flex flex-wrap items-center justify-end gap-1">
      <TransferIconButton
        label={t("SCHEDULE_TRANSFER.IMPORT")}
        text={t("SCHEDULE_TRANSFER.IMPORT")}
        icon={<FolderInput className="h-3.5 w-3.5" aria-hidden="true" />}
        onClick={() => setImportOpen(true)}
      />
      <TransferIconButton
        label={
          count
            ? t("SCHEDULE_TRANSFER.EXPORT_SELECTED", { count })
            : t("SCHEDULE_TRANSFER.EXPORT_ALL")
        }
        icon={
          isExporting ? (
            <Loader2 className="h-3.5 w-3.5 animate-spin" aria-hidden="true" />
          ) : (
            <Download className="h-3.5 w-3.5" aria-hidden="true" />
          )
        }
        text={t("SCHEDULE_TRANSFER.EXPORT")}
        count={count}
        disabled={!canExport || isExporting}
        onClick={() => void exportSchedules()}
      />
      <ScheduleImportDialog open={importOpen} onOpenChange={setImportOpen} />
    </div>
  );
};
