import { useState } from "react";
import { Download, Loader2, Upload } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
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

/** The Schedules title row's transfer buttons: Import, Export all / Export selected (n). */
export const ScheduleTransferActions = ({ selectedIds, canExport, onExported }: Props) => {
  const { t } = useT("logic.scheduler");
  const [importOpen, setImportOpen] = useState(false);
  const { startExport, isExporting } = useScheduleExport();

  const exportSchedules = async () => {
    const accepted = await startExport(
      selectedIds.length ? { itemIds: selectedIds } : { all: true },
    );
    if (accepted) onExported();
  };

  const label = (text: string) => <span className="sr-only sm:not-sr-only sm:ml-2.5">{text}</span>;

  return (
    <div className="flex flex-wrap items-center justify-end gap-1">
      <Button
        type="button"
        size="sm"
        variant="ghost"
        className="text-primary hover:text-primary"
        onClick={() => setImportOpen(true)}
      >
        <Upload className="h-4 w-4" aria-hidden="true" />
        {label(t("SCHEDULE_TRANSFER.IMPORT"))}
      </Button>
      <Button
        type="button"
        size="sm"
        variant="ghost"
        className="text-primary hover:text-primary"
        disabled={!canExport || isExporting}
        onClick={() => void exportSchedules()}
      >
        {isExporting ? (
          <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
        ) : (
          <Download className="h-4 w-4" aria-hidden="true" />
        )}
        {label(
          selectedIds.length
            ? t("SCHEDULE_TRANSFER.EXPORT_SELECTED", { count: selectedIds.length })
            : t("SCHEDULE_TRANSFER.EXPORT_ALL"),
        )}
      </Button>
      <ScheduleImportDialog open={importOpen} onOpenChange={setImportOpen} />
    </div>
  );
};
