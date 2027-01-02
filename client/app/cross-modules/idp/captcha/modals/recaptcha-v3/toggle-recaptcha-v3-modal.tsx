import { ReactNode, useState } from "react";
import { useQuery } from "@tanstack/react-query";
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
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Banner } from "@/components/ui-kits/banner/banner";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import { captchaV3QueryKey, useSaveCaptchaV3Config } from "../../hooks/use-captcha-v3";
import { captchaV3Service } from "../../services/captcha-v3.service";
import type { ICaptchaV3Config } from "../../models/captcha-v3";
import { recaptchaV3RefusalMessage } from "../../utils/recaptcha-v3-refusal";

/** The text about the APIs a switch affects (spec §4.5). */
export const RecaptchaV3AffectedText = ({ count, enable }: { count: number; enable: boolean }) => {
  const { t } = useT("os.idp.captcha");
  if (count === 0) return <>{t("RECAPTCHA_V3_TOGGLE.NO_API_AFFECTED")}</>;
  return (
    <>
      {enable
        ? t("RECAPTCHA_V3_TOGGLE.ENABLE_AFFECTED", { count })
        : t("RECAPTCHA_V3_TOGGLE.DISABLE_AFFECTED", { count })}
    </>
  );
};

type ToggleBodyProps = {
  projectKey: string;
  enable: boolean;
  onDone: () => void;
};

/**
 * Mounted only while the dialog is open, so every opening reads the settings again before it
 * shows how many APIs are affected. Confirm stays disabled until that answer arrives.
 */
const ToggleBody = ({ projectKey, enable, onDone }: ToggleBodyProps) => {
  const { t } = useT("os.idp.captcha");
  const check = useQuery({
    queryKey: [...captchaV3QueryKey(projectKey), "toggle-check"],
    queryFn: () => captchaV3Service.getCaptchaV3Config(),
    staleTime: 0,
    gcTime: 0,
    retry: false,
  });
  const { mutateAsync, isPending } = useSaveCaptchaV3Config();
  const current: ICaptchaV3Config | null | undefined = check.data;

  const onConfirm = async () => {
    try {
      // No secret: the stored one stays. The rest is sent as just read.
      await mutateAsync({
        isEnable: enable,
        captchaKey: current?.captchaKey ?? "",
        ...(typeof current?.threshold === "number" ? { threshold: current.threshold } : {}),
      });
      showSuccessToast({
        description: enable
          ? t("RECAPTCHA_V3_TOGGLE.ENABLED_SUCCESS")
          : t("RECAPTCHA_V3_TOGGLE.DISABLED_SUCCESS"),
      });
      onDone();
    } catch (error) {
      const message = recaptchaV3RefusalMessage(error);
      if (message) showErrorToast({ errors: message });
      else if (isErrorWithErrors(error)) showErrorToast({ errors: error.errors });
    }
  };

  let body: ReactNode;
  if (check.isError) {
    body = (
      <Banner variant="info" className="mb-0">
        <span className="block">{t("RECAPTCHA_V3_TOGGLE.READ_ERROR")}</span>
        <Button
          type="button"
          variant="link"
          size="sm"
          className="h-auto p-0"
          onClick={() => void check.refetch()}
        >
          {t("RECAPTCHA_V3.TRY_AGAIN")}
        </Button>
      </Banner>
    );
  } else if (check.isPending || check.isFetching) {
    body = (
      <div role="status" className="py-1">
        <span className="sr-only">{t("RECAPTCHA_V3_TOGGLE.CHECKING")}</span>
        <Skeleton className="h-4 w-full" />
      </div>
    );
  } else {
    body = (
      <DialogDescription>
        <RecaptchaV3AffectedText count={current?.captchaRuleCount ?? 0} enable={enable} />
      </DialogDescription>
    );
  }

  const ready = check.isSuccess && !check.isFetching;
  return (
    <>
      {body}
      <DialogFooter>
        <DialogTrigger asChild>
          <Button variant="outline" size="sm">
            {t("common:CANCEL")}
          </Button>
        </DialogTrigger>
        <Button size="sm" onClick={() => void onConfirm()} disabled={!ready || isPending}>
          {t("common:YES")}
        </Button>
      </DialogFooter>
    </>
  );
};

type ToggleRecaptchaV3ModalProps = {
  projectKey: string;
  settings: ICaptchaV3Config;
  /** The trigger, inside a `DialogTrigger`. */
  children: ReactNode;
};

/** Switches reCAPTCHA v3 on or off after saying how many APIs need a captcha (spec §4.4). */
export const ToggleRecaptchaV3Modal = ({
  projectKey,
  settings,
  children,
}: ToggleRecaptchaV3ModalProps) => {
  const { t } = useT("os.idp.captcha");
  const [open, setOpen] = useState(false);
  const enable = !settings.isEnable;
  return (
    <Dialog open={open} onOpenChange={setOpen}>
      {children}
      <DialogContent aria-describedby={undefined}>
        <DialogHeader>
          <DialogTitle>
            {enable
              ? t("RECAPTCHA_V3_TOGGLE.TITLE_ENABLE")
              : t("RECAPTCHA_V3_TOGGLE.TITLE_DISABLE")}
          </DialogTitle>
        </DialogHeader>
        {open && (
          <ToggleBody projectKey={projectKey} enable={enable} onDone={() => setOpen(false)} />
        )}
      </DialogContent>
    </Dialog>
  );
};
