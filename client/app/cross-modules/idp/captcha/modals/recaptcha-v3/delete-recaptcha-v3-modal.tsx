import { ReactNode, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui-kits/dialog/dialog";
import { Button } from "@/components/ui-kits/button/button";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import { useDeleteCaptchaV3Config } from "../../hooks/use-captcha-v3";
import type { ICaptchaV3Config } from "../../models/captcha-v3";
import { recaptchaV3RefusalMessage } from "../../utils/recaptcha-v3-refusal";
import { RecaptchaV3AffectedText } from "./toggle-recaptcha-v3-modal";

type DeleteRecaptchaV3ModalProps = {
  settings: ICaptchaV3Config;
  /** The trigger, inside a `DialogTrigger`. */
  children: ReactNode;
};

/**
 * Deletes the reCAPTCHA v3 settings after a confirmation. While v3 is on, the dialog also says
 * what switching it off means for the APIs that need a captcha (spec §4.4).
 */
export const DeleteRecaptchaV3Modal = ({ settings, children }: DeleteRecaptchaV3ModalProps) => {
  const { t } = useT("os.idp.captcha");
  const [open, setOpen] = useState(false);
  const { mutateAsync, isPending } = useDeleteCaptchaV3Config();

  const onConfirm = async () => {
    try {
      await mutateAsync();
      showSuccessToast({ description: t("RECAPTCHA_V3_DELETE.DELETED") });
      setOpen(false);
    } catch (error) {
      const message = recaptchaV3RefusalMessage(error);
      if (message) showErrorToast({ errors: message });
      else if (isErrorWithErrors(error)) showErrorToast({ errors: error.errors });
    }
  };

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      {children}
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{t("RECAPTCHA_V3_DELETE.TITLE")}</DialogTitle>
          <DialogDescription>{t("RECAPTCHA_V3_DELETE.DESCRIPTION")}</DialogDescription>
        </DialogHeader>
        {settings.isEnable && (
          <p className="text-sm text-muted-foreground">
            <RecaptchaV3AffectedText count={settings.captchaRuleCount} enable={false} />
          </p>
        )}
        <DialogFooter>
          <DialogTrigger asChild>
            <Button variant="outline" size="sm">
              {t("common:CANCEL")}
            </Button>
          </DialogTrigger>
          <Button
            size="sm"
            variant="destructive"
            onClick={() => void onConfirm()}
            disabled={isPending}
          >
            {t("DELETE_CAPTCHA_MODAL.CONFIRM")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
