import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";

/** Languages and modules travel in one file (story #258): `/api/localization/LocalizationTransfer/*`. */
export const localizationTransferApi = createTransferAreaApi(
  api.localization,
  "/LocalizationTransfer",
);

type LocalizationProps = {
  /** The languages or modules ticked in the table: exported instead of all. */
  selectedIds: string[];
  onExported: () => void;
};

/** Import and Export of the project's languages and modules, for the Languages and Modules page headers. */
export const LocalizationTransferActions = ({ selectedIds, onExported }: LocalizationProps) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return (
    <TransferActions
      api={localizationTransferApi}
      importTitle={t("IMPORT.TITLE.localization")}
      selectedIds={selectedIds}
      onExported={onExported}
    />
  );
};

/** The glossary on the shared flow: `/api/localization/GlossaryTransfer/*`. */
export const glossaryTransferApi = createTransferAreaApi(api.localization, "/GlossaryTransfer");

type GlossaryProps = {
  /** The terms ticked in the table: exported instead of all. */
  selectedIds: string[];
  canExport: boolean;
  onExported: () => void;
};

/** Import and Export of the glossary, for the Glossary page header. */
export const GlossaryTransferActions = ({ selectedIds, canExport, onExported }: GlossaryProps) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return (
    <TransferActions
      api={glossaryTransferApi}
      importTitle={t("IMPORT.TITLE.glossary")}
      selectedIds={selectedIds}
      canExport={canExport}
      onExported={onExported}
    />
  );
};
