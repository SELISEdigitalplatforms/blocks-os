import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";

/** Mail templates on the shared flow (story #258): `/api/os/MailTemplateTransfer/*`. */
export const mailTemplateTransferApi = createTransferAreaApi(api.os, "/MailTemplateTransfer");

type Props = {
  /** False while the list loads or when it is empty. */
  canExport: boolean;
  /** The ticked template ids: exported instead of all. */
  selectedIds?: string[];
  /** Called after an export starts (the list clears its selection). */
  onExported?: () => void;
};

/** Import and Export of the mail templates, for the Templates tab header. */
export const MailTemplateTransferActions = ({ canExport, selectedIds, onExported }: Props) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return (
    <TransferActions
      api={mailTemplateTransferApi}
      importTitle={t("IMPORT.TITLE.mail-template")}
      canExport={canExport}
      selectedIds={selectedIds}
      onExported={onExported}
    />
  );
};
