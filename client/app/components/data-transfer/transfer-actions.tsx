import { useState } from "react";
import { useMutation } from "@tanstack/react-query";
import { Download, FolderInput, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { toast } from "@/hooks/use-toast";
import { transferErrorText } from "@/components/import-review";
import { transferErrorBody } from "@/components/data-transfer/data-transfer.service";
import { DATA_TRANSFER_MODULE } from "@/components/data-transfer/transfer-job-reason-text";
import { TransferIconButton } from "@/components/data-transfer/transfer-icon-button";
import { TransferImportDialog } from "@/components/data-transfer/transfer-import-dialog";
import type { TransferAreaApi } from "@/components/data-transfer/transfer-import";

type Props = {
  api: TransferAreaApi;
  /** The import dialog title, already translated. */
  importTitle: string;
  /** The ids chosen on the page: exported instead of all. */
  selectedIds?: string[];
  /** False while the list loads or when it is empty. */
  canExport?: boolean;
  /** Hides Import for an export-only area. */
  exportOnly?: boolean;
  /** Called after an export request is accepted (a page clears its selection). */
  onExported?: () => void;
};

/**
 * A list header's Import and Export buttons for a transfer area (story #258). Export queues a job (the file downloads
 * when it is ready); Import opens the shared tick-only dialog.
 */
export const TransferActions = ({
  api,
  importTitle,
  selectedIds = [],
  canExport = true,
  exportOnly = false,
  onExported,
}: Props) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  const [importOpen, setImportOpen] = useState(false);
  const count = selectedIds.length;
  const exportJob = useMutation({ mutationFn: api.startExport });

  const startExport = async () => {
    try {
      await exportJob.mutateAsync(count ? { itemIds: selectedIds } : {});
      toast({ variant: "success", title: t("EXPORT.STARTED") });
      onExported?.();
    } catch (error) {
      const body = transferErrorBody(error);
      toast({
        variant: "destructive",
        title: t("EXPORT.FAILED"),
        description: body ? transferErrorText(body) : undefined,
      });
    }
  };

  return (
    <div className="flex flex-wrap items-center justify-end gap-1">
      {exportOnly ? null : (
        <TransferIconButton
          label={t("IMPORT.OPEN")}
          text={t("IMPORT.OPEN")}
          icon={<FolderInput className="h-3.5 w-3.5" aria-hidden="true" />}
          onClick={() => setImportOpen(true)}
        />
      )}
      <TransferIconButton
        label={count ? t("EXPORT.SELECTED", { count }) : t("EXPORT.ALL")}
        text={t("EXPORT.OPEN")}
        count={count}
        icon={
          exportJob.isPending ? (
            <Loader2 className="h-3.5 w-3.5 animate-spin" aria-hidden="true" />
          ) : (
            <Download className="h-3.5 w-3.5" aria-hidden="true" />
          )
        }
        disabled={!canExport || exportJob.isPending}
        onClick={() => void startExport()}
      />
      {exportOnly ? null : (
        <TransferImportDialog
          open={importOpen}
          onOpenChange={setImportOpen}
          title={importTitle}
          api={api.imports}
          onStarted={() => toast({ variant: "success", title: t("IMPORT.STARTED") })}
        />
      )}
    </div>
  );
};
