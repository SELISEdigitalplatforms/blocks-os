import { useState } from "react";
import { Button } from "@/components/ui-kits/button/button";
import {
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { showErrorToast, toast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import { useT } from "@seliseblocks/genesis-os";
import { OrganizationChecklist } from "@blocks-communication/mail/components/email-service/organization-checklist/organization-checklist";
import { organizationOf } from "@blocks-communication/mail/constants/organization";
import { sharedOrganizationDefault } from "@blocks-communication/mail/constants/template-organization";
import {
  useGetEmailSecretConfigs,
  useSetOrganizationDefaults,
} from "@blocks-communication/mail/hooks/use-email-config";
import { useOrganizationChecklistData } from "@blocks-communication/mail/hooks/use-template-copy";
import type { IEmailConfig } from "@blocks-communication/mail/models/email";

type DefaultTodayKey = "TODAY_OWN" | "TODAY_SHARED" | "TODAY_PROJECT" | "TODAY_PLATFORM";

/**
 * What an organization sends through today, first match: its own default (which stays first),
 * another shared configuration that lists it (which it moves from), the project default, the
 * platform default. `configs` must be every configuration with its full list (`Mail/Gets` without
 * an organization); `configurationId` is the dialog's own configuration.
 */
export const defaultTodayOf = (
  configs: IEmailConfig[],
  organizationId: string,
  configurationId: string,
): { key: DefaultTodayKey; name: string } | undefined => {
  const outbound = configs.filter((config) => !config.isInbound);
  const own = outbound.find(
    (config) => config.isOrganizationDefault && organizationOf(config) === organizationId,
  );
  if (own) return { key: "TODAY_OWN", name: own.name };
  const shared = sharedOrganizationDefault(
    outbound.filter((config) => config.itemId !== configurationId),
    organizationId,
  );
  if (shared) return { key: "TODAY_SHARED", name: shared.name };
  const project = outbound.find((config) => config.isProjectFallback);
  if (project) return { key: "TODAY_PROJECT", name: project.name };
  const platform = outbound.find((config) => config.isDefault);
  return platform ? { key: "TODAY_PLATFORM", name: platform.name } : undefined;
};

interface DefaultForOrganizationsDialogProps {
  /** An outbound Default organization configuration, not the platform record or project default. */
  config: IEmailConfig;
  onClose: () => void;
}

/**
 * Picks the organizations a Default organization configuration is the default of, while they have
 * none of their own (design G). The selection is kept by id across pages and searches; Save sends
 * only what changed since the dialog opened.
 */
export function DefaultForOrganizationsDialog({
  config,
  onClose,
}: Readonly<DefaultForOrganizationsDialogProps>) {
  const { t } = useT("os.communication.mail");
  // No template, so no copies lookup: only the enabled organizations, 25 per page.
  const data = useOrganizationChecklistData(undefined);
  // Every configuration with its full list, for the "Default today" column.
  const { data: allConfigs } = useGetEmailSecretConfigs(undefined);
  const { mutateAsync, isPending } = useSetOrganizationDefaults();
  // Fixed while the dialog is open (it mounts per opening): the delta is taken against it.
  const [initialIds] = useState(() => new Set(config.defaultForOrganizationIds ?? []));
  // Ids are what is counted and sent; a name stands in as the id until the organization's page loads.
  const [selected, setSelected] = useState<ReadonlyMap<string, string>>(
    () => new Map([...initialIds].map((id) => [id, id])),
  );

  const add = [...selected.keys()].filter((id) => !initialIds.has(id));
  const remove = [...initialIds].filter((id) => !selected.has(id));
  const canSave = !isPending && (add.length > 0 || remove.length > 0);

  const configs = allConfigs?.configurations ?? [];
  const defaultTodayText = (organizationId: string) => {
    const today = defaultTodayOf(configs, organizationId, config.itemId);
    return today ? t(`DEFAULT_FOR_ORGANIZATIONS.${today.key}`, { name: today.name }) : "";
  };

  const onSave = async () => {
    try {
      const res = await mutateAsync({ configurationId: config.itemId, add, remove });
      if (res.isSuccess) {
        toast({
          variant: "success",
          title: t("common:SUCCESS"),
          description: t("DEFAULT_FOR_ORGANIZATIONS.SAVED", {
            name: config.name,
            count: selected.size,
          }),
        });
        onClose();
        return;
      }
      // The dialog and its selection stay, so the admin can retry (C15).
      showErrorToast({ errors: res.errors });
    } catch (error) {
      showErrorToast({ errors: isErrorWithErrors(error) ? error.errors : undefined });
    }
  };

  return (
    <DialogContent className="w-[min(760px,calc(100%-32px))] max-w-none max-h-[90vh] overflow-y-auto rounded-md sm:max-w-none">
      <DialogHeader>
        <DialogTitle className="text-left">{t("DEFAULT_FOR_ORGANIZATIONS.TITLE")}</DialogTitle>
        <DialogDescription className="text-left">
          {t("DEFAULT_FOR_ORGANIZATIONS.DESCRIPTION", { name: config.name })}
        </DialogDescription>
      </DialogHeader>

      <OrganizationChecklist
        idPrefix="default-for-organization"
        data={data}
        existing="keep"
        selected={selected}
        onSelectedChange={setSelected}
        statusColumn={{
          heading: t("DEFAULT_FOR_ORGANIZATIONS.DEFAULT_TODAY"),
          textOf: defaultTodayText,
        }}
      />

      <output aria-live="polite" className="block text-sm text-muted-foreground">
        {t("DEFAULT_FOR_ORGANIZATIONS.SELECTED", { count: selected.size })}
      </output>

      <DialogFooter className="gap-2">
        <Button type="button" variant="outline" onClick={onClose}>
          {t("common:CANCEL")}
        </Button>
        <Button type="button" disabled={!canSave} onClick={() => void onSave()}>
          {t("common:SAVE")}
        </Button>
      </DialogFooter>
    </DialogContent>
  );
}
