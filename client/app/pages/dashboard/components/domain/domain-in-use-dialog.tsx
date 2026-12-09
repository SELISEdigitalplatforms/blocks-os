import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Button } from "@/components/ui-kits/button/button";
import { Ban } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";

interface DomainInUseDialogProps {
  /** The server's `domain_used_by_repository` message, naming the repository; null keeps it closed. */
  message: string | null;
  onClose: () => void;
  onGoToRepositories: () => void;
  /** Where focus goes when the dialog closes (the delete button that opened it is gone by then). */
  onCloseAutoFocus: (event: Event) => void;
}

/**
 * "Can't delete this domain" (§4 G1): shown when deleting a domain is refused because a repository
 * of the project still serves it. The body is the server's message, which names the repository.
 */
export const DomainInUseDialog = ({
  message,
  onClose,
  onGoToRepositories,
  onCloseAutoFocus,
}: DomainInUseDialogProps) => {
  const { t } = useT("os.dashboard");

  return (
    <Dialog open={message !== null} onOpenChange={(open) => !open && onClose()}>
      <DialogContent
        role="alertdialog"
        hideCloseButton
        className="mr-4 w-full max-w-[480px] rounded-md"
        onCloseAutoFocus={onCloseAutoFocus}
      >
        <DialogHeader className="flex-row items-start gap-3 space-y-0 text-left">
          <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-full bg-destructive/10">
            <Ban className="h-5 w-5 text-destructive" aria-hidden="true" />
          </span>
          <div className="min-w-0 space-y-2">
            <DialogTitle className="text-lg font-semibold leading-7">
              {t("DOMAIN_IN_USE_DIALOG.CAN_T_DELETE_THIS_DOMAIN")}
            </DialogTitle>
            <DialogDescription className="wrap-break-word text-sm text-medium-emphasis">
              {message}
            </DialogDescription>
          </div>
        </DialogHeader>
        <DialogFooter className="mt-2 flex flex-row justify-end gap-2">
          <Button variant="outline" size="sm" onClick={onClose}>
            {t("common:CLOSE")}
          </Button>
          <Button size="sm" onClick={onGoToRepositories}>
            {t("DOMAIN_IN_USE_DIALOG.GO_TO_REPOSITORIES")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
