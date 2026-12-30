import { useEffect } from "react";
import {
  registerCommand,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";
import { ExportDialog } from "@/modules/logic/function-app/components/project-transfer/export-dialog";
import { ImportDialog } from "@/modules/logic/function-app/components/project-transfer/import-dialog";
import { useTransferDialogs } from "@/modules/logic/function-app/components/project-transfer/use-transfer";

/** Registers `functions.import` and `functions.export` (the More menu shows "Move code" then) and renders their dialogs. */
export const TransferHost = () => {
  const { dialog, openExport, openImport, close } = useTransferDialogs();

  useEffect(() => {
    const removers = [
      registerCommand(WORKBENCH_COMMANDS.IMPORT, openImport),
      registerCommand(WORKBENCH_COMMANDS.EXPORT, openExport),
    ];
    return () => removers.forEach((remove) => remove());
  }, [openExport, openImport]);

  if (dialog === "export") return <ExportDialog onClose={close} />;
  if (dialog === "import") return <ImportDialog onClose={close} />;
  return null;
};
