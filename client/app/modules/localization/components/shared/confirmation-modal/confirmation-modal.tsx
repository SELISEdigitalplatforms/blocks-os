import React, { ReactNode } from "react";
import {
  DialogDescription,
  DialogHeader,
  DialogTitle,
  DialogContent,
  DialogFooter,
  DialogTrigger,
} from "@/components/ui-kits/dialog/dialog";
import { LoaderCircle } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { useT } from "@seliseblocks/genesis-os/i18n";

interface ConfirmationModalProps {
  data: {
    dialogTitle: string;
    dialogSubtitle: ReactNode;
    confirmButton?: string;
    cancelButton?: string;
  };
  onCancel: () => void;
  onConfirm: () => void;
  buttonState?: {
    /** `loading` adds a spinner to the confirm button (optional; existing callers leave it out). */
    confirm: { disable: boolean; loading?: boolean };
  };
}

const ConfirmationModal: React.FC<ConfirmationModalProps> = ({ data, onConfirm, buttonState }) => {
  const { t } = useT("localization.shared");
  return (
    <DialogContent className="mr-4 w-full max-w-[425px] rounded-md">
      <DialogHeader>
        <DialogTitle className="text-left text-lg font-semibold leading-7">
          {data.dialogTitle}
        </DialogTitle>
        <DialogDescription className="mb-6 mt-2 wrap-break-word text-left text-sm font-normal leading-5 text-medium-emphasis">
          {data.dialogSubtitle}
        </DialogDescription>
      </DialogHeader>
      <DialogFooter className="mt-4 flex gap-2">
        <DialogTrigger asChild>
          <Button variant="outline" size="sm">
            {data.cancelButton || t("common:CANCEL")}
          </Button>
        </DialogTrigger>

        <Button size="sm" onClick={onConfirm} disabled={buttonState?.confirm.disable}>
          {buttonState?.confirm.loading && (
            <LoaderCircle className="h-4 w-4 animate-spin" aria-hidden="true" />
          )}
          {data.confirmButton || t("common:YES")}
        </Button>
      </DialogFooter>
    </DialogContent>
  );
};

export default ConfirmationModal;
