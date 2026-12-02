import React, { ReactNode } from "react";
import {
  DialogDescription,
  DialogHeader,
  DialogTitle,
  DialogContent,
  DialogFooter,
  DialogTrigger,
} from "@/components/ui-kits/dialog/dialog";
import { Button } from "@/components/ui-kits/button/button";
import { useT } from "@seliseblocks/genesis-os";
interface ConfirmationModalProps {
  data: {
    dialogTitle: string;
    dialogSubtitle: ReactNode;
    confirmButton?: string;
    cancelButton?: string;
  };
  /** Optional block (for example a warning Banner) between the header and the buttons, outside the description. */
  notice?: ReactNode;
  onCancel: () => void;
  onConfirm: () => void;
  buttonState?: {
    confirm: { disable: boolean };
  };
}
export const ConfirmationModal: React.FC<ConfirmationModalProps> = ({
  data,
  onConfirm,
  buttonState,
  notice,
}) => {
  const { t } = useT("os.shared");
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
      {notice}
      <DialogFooter className="mt-4 flex flex-row gap-2">
        <DialogTrigger asChild>
          <Button variant="outline" size="sm">
            {data.cancelButton || t("common:CANCEL")}
          </Button>
        </DialogTrigger>
        <Button size="sm" onClick={onConfirm} disabled={buttonState?.confirm.disable}>
          {data.confirmButton || t("common:YES")}
        </Button>
      </DialogFooter>
    </DialogContent>
  );
};
