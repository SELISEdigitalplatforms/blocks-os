import { ComponentPropsWithoutRef, forwardRef, ReactNode } from "react";
import { Pencil, Power, PowerOff, Trash2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui-kits/card/card";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Banner } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { DialogTrigger } from "@/components/ui-kits/dialog/dialog";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { MaskedText } from "@/components/masked-text";
import { CopyToClipboardButton } from "@/components/copy-to-clipboard-button";
import { LinkedSecretStatusValue } from "@/cross-modules/secrets/components/linked-secret-status/linked-secret-status";
import { useCan } from "@/lib/feature-access/feature-access-context";
import { formatUiNumber } from "@/lib/ui-locale";
import { cn } from "@/lib/utils";
import { useGetCaptchaV3Config } from "../../hooks/use-captcha-v3";
import type { ICaptchaV3Config } from "../../models/captcha-v3";
import {
  ConfigureRecaptchaV3Modal,
  DeleteRecaptchaV3Modal,
  ToggleRecaptchaV3Modal,
} from "../../modals/recaptcha-v3";

const Item = ({ label, children }: { label: string; children: ReactNode }) => (
  <div className="min-w-0 space-y-1">
    <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">{label}</p>
    <div className="break-words text-sm font-medium text-high-emphasis">{children}</div>
  </div>
);

/**
 * An icon action with its tooltip; the name says "reCAPTCHA v3" so it differs from today's cards.
 * Forwards its ref and props: it is the child of a `DialogTrigger` and a `TooltipTrigger`.
 */
const IconAction = forwardRef<
  HTMLButtonElement,
  ComponentPropsWithoutRef<typeof Button> & { label: string }
>(({ label, className, children, ...props }, ref) => (
  <Button
    ref={ref}
    variant="ghost"
    size="sm"
    className={cn("h-7 w-7 p-0 text-muted-foreground hover:text-high-emphasis", className)}
    aria-label={label}
    {...props}
  >
    {children}
  </Button>
));
IconAction.displayName = "RecaptchaV3IconAction";

const Actions = ({ projectKey, settings }: { projectKey: string; settings: ICaptchaV3Config }) => {
  const { t } = useT("os.idp.captcha");
  const can = useCan();
  const enabled = settings.isEnable;
  const toggleLabel = enabled ? t("RECAPTCHA_V3.DISABLE") : t("RECAPTCHA_V3.ENABLE");
  return (
    <div className="flex shrink-0 items-center gap-1">
      {can("captcha", "manage") && (
        <>
          <Tooltip>
            <TooltipTrigger asChild>
              <ConfigureRecaptchaV3Modal settings={settings}>
                <DialogTrigger asChild>
                  <IconAction label={t("RECAPTCHA_V3.EDIT")}>
                    <Pencil className="h-3.5 w-3.5" />
                  </IconAction>
                </DialogTrigger>
              </ConfigureRecaptchaV3Modal>
            </TooltipTrigger>
            <TooltipContent>{t("RECAPTCHA_V3.EDIT")}</TooltipContent>
          </Tooltip>
          <Tooltip>
            <TooltipTrigger asChild>
              <ToggleRecaptchaV3Modal projectKey={projectKey} settings={settings}>
                <DialogTrigger asChild>
                  <IconAction
                    label={toggleLabel}
                    className={cn(
                      "hover:bg-transparent",
                      enabled ? "text-emerald-600" : "text-destructive",
                    )}
                  >
                    {enabled ? (
                      <Power className="h-3.5 w-3.5" />
                    ) : (
                      <PowerOff className="h-3.5 w-3.5" />
                    )}
                  </IconAction>
                </DialogTrigger>
              </ToggleRecaptchaV3Modal>
            </TooltipTrigger>
            <TooltipContent>{toggleLabel}</TooltipContent>
          </Tooltip>
        </>
      )}
      {can("captcha", "delete") && (
        <Tooltip>
          <TooltipTrigger asChild>
            <DeleteRecaptchaV3Modal settings={settings}>
              <DialogTrigger asChild>
                <IconAction label={t("RECAPTCHA_V3.DELETE")} className="hover:text-destructive">
                  <Trash2 className="h-3.5 w-3.5" />
                </IconAction>
              </DialogTrigger>
            </DeleteRecaptchaV3Modal>
          </TooltipTrigger>
          <TooltipContent>{t("RECAPTCHA_V3.DELETE")}</TooltipContent>
        </Tooltip>
      )}
    </div>
  );
};

const Values = ({ settings }: { settings: ICaptchaV3Config }) => {
  const { t } = useT("os.idp.captcha");
  const siteKey = settings.captchaKey ?? "";
  return (
    <div className="grid grid-cols-1 gap-4 sm:grid-cols-3">
      <Item label={t("CONFIGURE_CAPTCHA_LIST.SITE_KEY")}>
        {siteKey ? (
          <CopyToClipboardButton textToCopy={siteKey}>
            <MaskedText text={siteKey} length={30} />
          </CopyToClipboardButton>
        ) : (
          <span className="text-muted-foreground">{t("CONFIGURE_CAPTCHA_LIST.NOT_SET")}</span>
        )}
      </Item>
      <Item label={t("CONFIGURE_CAPTCHA_LIST.SECRET_KEY")}>
        {/* The server never returns the secret, only whether one is linked and its state. */}
        <LinkedSecretStatusValue
          status={settings.secretStatus}
          fallback={
            <span className="text-muted-foreground">
              {settings.secretId
                ? t("CONFIGURE_CAPTCHA_LIST.CONFIGURED")
                : t("CONFIGURE_CAPTCHA_LIST.NOT_SET")}
            </span>
          }
        />
      </Item>
      <Item label={t("RECAPTCHA_V3.THRESHOLD")}>
        {typeof settings.threshold === "number" ? (
          formatUiNumber(settings.threshold, { minimumFractionDigits: 1 })
        ) : (
          <span className="text-muted-foreground">{t("CONFIGURE_CAPTCHA_LIST.NOT_SET")}</span>
        )}
      </Item>
    </div>
  );
};

/**
 * The reCAPTCHA v3 settings below today's captcha cards (spec §4.2, §4.3). It loads on its own,
 * so today's cards stay usable while it loads or fails. It never loads a script from Google.
 */
export const RecaptchaV3Section = ({ projectKey }: { projectKey: string }) => {
  const { t } = useT("os.idp.captcha");
  const can = useCan();
  const { data: settings, isPending, isError, refetch } = useGetCaptchaV3Config(projectKey);

  let badge: ReactNode = null;
  let actions: ReactNode = null;
  let content: ReactNode;
  if (isPending) {
    content = (
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-3" data-testid="recaptcha-v3-loading">
        <Skeleton className="h-5 w-40" />
        <Skeleton className="h-5 w-32" />
        <Skeleton className="h-5 w-16" />
      </div>
    );
  } else if (isError) {
    content = (
      <Banner variant="info" className="mb-0">
        <span className="block">{t("RECAPTCHA_V3.LOAD_ERROR")}</span>
        <Button
          type="button"
          variant="link"
          size="sm"
          className="h-auto p-0"
          onClick={() => void refetch()}
        >
          {t("RECAPTCHA_V3.TRY_AGAIN")}
        </Button>
      </Banner>
    );
  } else if (!settings) {
    content = can("captcha", "manage") ? (
      <ConfigureRecaptchaV3Modal settings={null}>
        <DialogTrigger asChild>
          <Button size="sm" variant="outline" className="self-start">
            {t("RECAPTCHA_V3.SET_UP")}
          </Button>
        </DialogTrigger>
      </ConfigureRecaptchaV3Modal>
    ) : (
      <p className="text-sm text-muted-foreground">{t("RECAPTCHA_V3.NOT_SET_UP")}</p>
    );
  } else {
    badge = (
      <Badge variant={settings.isEnable ? "success" : "secondary"}>
        {settings.isEnable ? t("RECAPTCHA_V3.ON") : t("RECAPTCHA_V3.OFF")}
      </Badge>
    );
    actions = <Actions projectKey={projectKey} settings={settings} />;
    content = (
      <>
        {settings.isEnable && !settings.isUsable && (
          <Banner variant="warning" className="mb-0">
            {t("RECAPTCHA_V3.NOT_USABLE")}
          </Banner>
        )}
        <Values settings={settings} />
      </>
    );
  }

  return (
    <Card role="region" aria-labelledby="recaptcha-v3-title">
      <CardHeader className="flex-row items-center justify-between gap-3 space-y-0">
        <div className="flex min-w-0 flex-wrap items-center gap-2">
          <CardTitle id="recaptcha-v3-title" className="text-base">
            {t("RECAPTCHA_V3.TITLE")}
          </CardTitle>
          {badge}
        </div>
        {actions}
      </CardHeader>
      <CardContent className="flex flex-col gap-4 border-t pt-4">
        <p className="text-sm text-muted-foreground">{t("RECAPTCHA_V3.NOTE")}</p>
        {content}
      </CardContent>
    </Card>
  );
};
