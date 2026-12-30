import { Button } from "@/components/ui-kits/button/button";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { CAPTCHA_PROVIDERS, ICaptchaConfig } from "../../models/captcha";
import { ConfigureCaptchaModal } from "../../modals/configure-captcha-modal";
import { DialogTrigger } from "@/components/ui-kits/dialog/dialog";
import { cn } from "@/lib/utils";
import { Pencil, Power, PowerOff, Settings, Trash2 } from "lucide-react";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui-kits/card/card";
import { EmptyState } from "@/components/ui-kits/empty-state";
import { MaskedText } from "@/components/masked-text";
import { CopyToClipboardButton } from "@/components/copy-to-clipboard-button";
import { ToggleCaptchaStatusModal } from "@blocks-idp/captcha/modals/toggle-captcha-status-modal";
import { DeleteCaptchaModal } from "@blocks-idp/captcha/modals/delete-captcha-modal";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { ReactNode } from "react";
import { LinkedSecretStatusValue } from "@/cross-modules/secrets/components/linked-secret-status/linked-secret-status";
import { useT } from "@seliseblocks/genesis-os";
import { useCan } from "@/lib/feature-access/feature-access-context";

const LoadingSkelton = () => (
  <Card>
    <CardHeader className="flex-row items-center justify-between">
      <div className="flex flex-col gap-1">
        <Skeleton className="h-4 w-32" />
      </div>
      <div className="flex items-center gap-1">
        <Skeleton className="h-7 w-7 rounded" />
        <Skeleton className="h-7 w-7 rounded" />
      </div>
    </CardHeader>
    <CardContent>
      <div className="grid grid-cols-1 gap-3 border-t pt-4 sm:grid-cols-2">
        <div className="flex flex-col gap-1">
          <Skeleton className="h-3 w-14" />
          <Skeleton className="h-5 w-48" />
        </div>
        <div className="flex flex-col gap-1">
          <Skeleton className="h-3 w-16" />
          <Skeleton className="h-5 w-48" />
        </div>
      </div>
    </CardContent>
  </Card>
);

const EmptyCaptchaConfig = () => {
  const { t } = useT("os.idp.captcha");
  return (
    <EmptyState
      icon={Settings}
      title={t("CONFIGURE_CAPTCHA_LIST.EMPTY_TITLE")}
      description={t("CONFIGURE_CAPTCHA_LIST.EMPTY_DESCRIPTION")}
    />
  );
};

const Item = ({ label, children }: { label: string; children: ReactNode }) => {
  return (
    <div className="space-y-1">
      <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">{label}</p>
      <div className="text-sm font-medium text-high-emphasis">{children}</div>
    </div>
  );
};

const CaptchaSwitcher = ({ enabled }: { enabled: boolean }) =>
  enabled ? <Power className="h-3.5 w-3.5" /> : <PowerOff className="h-3.5 w-3.5" />;

const CaptchaConfigCard = ({ configuration }: { configuration: ICaptchaConfig }) => {
  const { t } = useT("os.idp.captcha");
  const can = useCan();
  const provider = CAPTCHA_PROVIDERS[configuration.provider];
  if (!provider) return null;
  // Edit and status need `captcha::manage`, delete `captcha::delete` (SPEC37 H13).
  const canManage = can("captcha", "manage");
  const canDelete = can("captcha", "delete");

  const enabled = !!configuration.isEnable;
  return (
    <Card className={cn("transition-colors", enabled ? "border-border" : "border-border")}>
      <CardHeader className="flex-row items-center justify-between gap-3 space-y-0">
        <div className="flex min-w-0 items-center gap-3">
          <div className="flex min-w-0 flex-col">
            <CardTitle className="truncate text-base">{provider.label}</CardTitle>
          </div>
        </div>
        <div className="flex items-center gap-1">
          {canManage && (
            <>
              <Tooltip>
                <TooltipTrigger asChild>
                  <ConfigureCaptchaModal configuration={configuration}>
                    <DialogTrigger asChild>
                      <Button
                        variant="ghost"
                        size="sm"
                        className="h-7 w-7 p-0 text-muted-foreground hover:text-high-emphasis"
                        aria-label={t("common:EDIT")}
                      >
                        <Pencil className="h-3.5 w-3.5" />
                      </Button>
                    </DialogTrigger>
                  </ConfigureCaptchaModal>
                </TooltipTrigger>
                <TooltipContent>{t("common:EDIT")}</TooltipContent>
              </Tooltip>
              <Tooltip>
                <TooltipTrigger asChild>
                  <ToggleCaptchaStatusModal configuration={configuration}>
                    <DialogTrigger asChild>
                      <Button
                        variant="ghost"
                        size="sm"
                        className={cn(
                          "h-7 w-7 p-0 hover:bg-transparent",
                          enabled ? "text-emerald-600" : "text-destructive",
                        )}
                        aria-label={
                          enabled
                            ? t("CONFIGURE_CAPTCHA_LIST.DISABLE")
                            : t("CONFIGURE_CAPTCHA_LIST.ENABLE")
                        }
                      >
                        <CaptchaSwitcher enabled={enabled} />
                      </Button>
                    </DialogTrigger>
                  </ToggleCaptchaStatusModal>
                </TooltipTrigger>
                <TooltipContent>
                  {enabled
                    ? t("CONFIGURE_CAPTCHA_LIST.DISABLE")
                    : t("CONFIGURE_CAPTCHA_LIST.ENABLE")}
                </TooltipContent>
              </Tooltip>
            </>
          )}
          {canDelete && (
            <Tooltip>
              <TooltipTrigger asChild>
                <DeleteCaptchaModal configuration={configuration}>
                  <DialogTrigger asChild>
                    <Button
                      variant="ghost"
                      size="sm"
                      className="h-7 w-7 p-0 text-muted-foreground hover:text-destructive"
                      aria-label={t("common:DELETE")}
                    >
                      <Trash2 className="h-3.5 w-3.5" />
                    </Button>
                  </DialogTrigger>
                </DeleteCaptchaModal>
              </TooltipTrigger>
              <TooltipContent>{t("common:DELETE")}</TooltipContent>
            </Tooltip>
          )}
        </div>
      </CardHeader>
      <CardContent className="border-t pt-4">
        <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
          <Item label={t("CONFIGURE_CAPTCHA_LIST.SITE_KEY")}>
            <CopyToClipboardButton textToCopy={configuration.captchaKey}>
              <MaskedText text={configuration.captchaKey} length={30} />
            </CopyToClipboardButton>
          </Item>
          <Item label={t("CONFIGURE_CAPTCHA_LIST.SECRET_KEY")}>
            {/* The backend never returns the secret itself — only whether one is set and,
                when one is, whether it still works. */}
            <LinkedSecretStatusValue
              status={configuration.secretStatus}
              fallback={
                <span className="text-muted-foreground">
                  {configuration.secretId
                    ? t("CONFIGURE_CAPTCHA_LIST.CONFIGURED")
                    : t("CONFIGURE_CAPTCHA_LIST.NOT_SET")}
                </span>
              }
            />
          </Item>
        </div>
      </CardContent>
    </Card>
  );
};

type ConfigureCaptchaListProps = {
  isLoading: boolean;
  configurations: ICaptchaConfig[];
};
export const ConfigureCaptchaList = ({ isLoading, configurations }: ConfigureCaptchaListProps) => {
  if (isLoading) return <LoadingSkelton />;
  if (!configurations.length) return <EmptyCaptchaConfig />;

  return (
    <div className="flex flex-col gap-4">
      {configurations.map((configuration) => (
        <CaptchaConfigCard key={configuration.id} configuration={configuration} />
      ))}
    </div>
  );
};
