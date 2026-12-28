import React from "react";
import {
  Building2,
  CircleOff,
  EllipsisVertical,
  ListChecks,
  Pencil,
  Star,
  StarOff,
  Trash,
} from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import {
  AccordionContent,
  AccordionItem,
  AccordionTrigger,
} from "@/components/ui-kits/accordion/accordion";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { useMediaQuery } from "@/components/ui-kits/stepper/use-media-query";
import { cn } from "@/lib/utils";
import { LinkedSecretStatusValue } from "@/cross-modules/secrets/components/linked-secret-status/linked-secret-status";
import {
  getMailProviderLabel,
  IEmailConfig,
  usesPasswordAuthentication,
} from "@blocks-communication/mail/models/email";
import { useGetEmailConfigUsage } from "@blocks-communication/mail/hooks/use-email-config";
import { useOrganizationName } from "@blocks-communication/mail/hooks/use-email-organization";
import {
  DEFAULT_ORGANIZATION_ID,
  organizationOf,
} from "@blocks-communication/mail/constants/organization";
import { useCan } from "@/lib/feature-access/feature-access-context";

/**
 * Whether a configuration may be the project default: outbound, of the Default organization, and
 * not the platform record.
 */
export const isProjectDefaultEligible = (config: IEmailConfig) =>
  !config.isInbound && !config.isDefault && organizationOf(config) === DEFAULT_ORGANIZATION_ID;

/**
 * Whether a configuration may be organizations' shared default: as for the project default, and
 * not the project default itself, which already applies to every organization.
 */
export const isSharedDefaultEligible = (config: IEmailConfig) =>
  isProjectDefaultEligible(config) && !config.isProjectFallback;

/** How many organization names the "Default for" row lists before "and N more". */
const DEFAULT_FOR_NAMES_SHOWN = 3;

// Credentials follow the authentication type in both directions: an Office 365
// inbound record signs in with OAuth and has no username or password to show.
function ConfigCredentials({
  config,
  gridClassName,
}: Readonly<{ config: IEmailConfig; gridClassName: string }>) {
  const { t } = useT("os.communication.mail");
  if (usesPasswordAuthentication(config.provider, config.isInbound, config.authenticationType)) {
    return (
      <div className={gridClassName}>
        <div>
          <p className="text-sm text-muted-foreground">
            {config.isInbound
              ? t("EMAIL_CONFIGURE.USERNAME")
              : t("EMAIL_CONFIGURE.SENDER_USERNAME")}
          </p>
          <p className="text-base">{config.senderUserName}</p>
        </div>
        <div>
          <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.ACCOUNT_PASSWORD")}</p>
          <p className="trucate break-all text-base">*********************</p>
        </div>
      </div>
    );
  }
  return (
    <div className={gridClassName}>
      <div>
        <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.TENANT_ID")}</p>
        <p className="trucate break-all text-base">{config.tenantId}</p>
      </div>
      <div>
        <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.CLIENT_ID")}</p>
        <p className="trucate break-all text-base">{config.clientId}</p>
      </div>
      <div>
        <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.MAILBOX_ADDRESS")}</p>
        <p className="trucate break-all text-base">{config.mailboxAddress}</p>
      </div>
      <div>
        <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.CLIENT_SECRET")}</p>
        <LinkedSecretStatusValue
          status={config.clientSecretStatus}
          fallback={
            <p className="text-base">
              {config.isClientSecretConfigured
                ? t("EMAIL_CONFIGURE.CONFIGURED")
                : t("EMAIL_CONFIGURE.NOT_CONFIGURED")}
            </p>
          }
        />
      </div>
    </div>
  );
}

/**
 * The project's copy of the platform default: it is sent with the platform's own server and
 * credentials, which never reach the project, so only what the project controls is shown.
 */
function PlatformManagedDetails({
  config,
  gridClassName,
}: Readonly<{ config: IEmailConfig; gridClassName: string }>) {
  const { t } = useT("os.communication.mail");
  return (
    <>
      <p className="pb-3 text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.PLATFORM_MANAGED")}</p>
      <div className={gridClassName}>
        <div>
          <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.SENDER_NAME")}</p>
          <p className="text-base">{config.senderName}</p>
        </div>
        <div>
          <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.SENDER_ADDRESS")}</p>
          <p className="text-base">{config.senderAddress}</p>
        </div>
        <div>
          <p className="text-sm text-muted-foreground">{t("common:TYPE")}</p>
          <p className="text-base">{t("EMAIL_CONFIGURE.OUTBOUND")}</p>
        </div>
      </div>
    </>
  );
}

/**
 * "Used by N templates". It renders only inside the expanded content, which mounts only while the
 * card is open, so the count is fetched for the open card and never for the rest.
 */
function ConfigUsage({ configurationId }: Readonly<{ configurationId: string }>) {
  const { t } = useT("os.communication.mail");
  const { data, isLoading, isError, refetch } = useGetEmailConfigUsage(configurationId);
  return (
    <div>
      <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.USAGE")}</p>
      {isLoading && <Skeleton className="mt-1 h-5 w-32 rounded" />}
      {isError && (
        <p className="text-base">
          {t("EMAIL_CONFIGURE.USAGE_UNAVAILABLE")}{" "}
          <Button
            type="button"
            variant="link"
            className="h-auto p-0 text-base"
            onClick={() => void refetch()}
          >
            {t("EMAIL_CONFIGURE.RETRY")}
          </Button>
        </p>
      )}
      {!isLoading && !isError && typeof data === "number" && (
        <p className="text-base">{t("EMAIL_CONFIGURE.USED_BY_TEMPLATES", { count: data })}</p>
      )}
    </div>
  );
}

// One organization's name. Its own component, so the name lookup isn't a hook called in a loop.
function OrganizationNameText({ organizationId }: Readonly<{ organizationId: string }>) {
  return <>{useOrganizationName(organizationId)}</>;
}

/** "Default for": the organizations sharing the configuration as their default (H15). */
function DefaultForRow({
  organizationIds,
  onChange,
}: Readonly<{ organizationIds: string[]; onChange?: () => void }>) {
  const { t } = useT("os.communication.mail");
  const shown = organizationIds.slice(0, DEFAULT_FOR_NAMES_SHOWN);
  const more = organizationIds.length - shown.length;
  return (
    <div>
      <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.DEFAULT_FOR")}</p>
      <p className="text-base">
        {shown.map((organizationId, index) => (
          <React.Fragment key={organizationId}>
            {index > 0 && t("SHARE_WITH_ORGANIZATIONS.LIST_SEPARATOR")}
            <OrganizationNameText organizationId={organizationId} />
          </React.Fragment>
        ))}
        {/* Spaced by margin, so no untranslated text sits between the parts. */}
        {more > 0 && <span className="ml-1">{t("EMAIL_CONFIGURE.AND_MORE", { count: more })}</span>}
        {onChange && (
          <Button
            type="button"
            variant="link"
            className="ml-2 h-auto p-0 text-base"
            onClick={onChange}
          >
            {t("EMAIL_CONFIGURE.CHANGE")}
          </Button>
        )}
      </p>
    </div>
  );
}

/** A shared card on an organization's page, and what that organization's default is. */
interface SharedCardOrganization {
  id: string;
  name: string;
  /** The organization's own default configuration's name, when it has one: it comes first. */
  ownDefaultName?: string;
  /** Adds the organization to the card's list, or removes it. */
  onToggle: () => void;
  /** The card's request is pending: the item is disabled so it can't be sent twice. */
  pending: boolean;
}

interface EmailConfigCardProps {
  config: IEmailConfig;
  isFirst: boolean;
  /** Multi-org projects mark organization and project defaults and show the organization. */
  showOrganization: boolean;
  /**
   * The PLATFORM DEFAULT and PROJECT DEFAULT chips. The Email page shows them with multi-org on and
   * off; other hosts show them only with {@link showOrganization}, as before.
   */
  showDefaultChips?: boolean;
  /** The card's organization name; shown only with {@link showOrganization}. */
  organizationName?: string;
  onEdit: () => void;
  onDelete: () => void;
  /**
   * Opens Assign templates. Offered on outbound cards only, since an inbound configuration can't
   * send mail; a host without it shows no such item.
   */
  onAssign?: () => void;
  /**
   * Sets or removes the project default. Given only where the page may change it (the Email page
   * showing the Default organization, or without organizations); the item then shows on eligible
   * cards only.
   */
  onToggleProjectDefault?: () => void;
  /** The project-default request of this card is pending: the item is disabled so it can't be sent twice. */
  projectDefaultPending?: boolean;
  /**
   * Opens "Default for organizations". Given only on the Email page showing the Default
   * organization with organizations on: the card then shows DEFAULT FOR N ORGS and its "Default
   * for" row, and eligible cards offer the dialog.
   */
  onDefaultForOrganizations?: () => void;
  /**
   * The organization whose page shows this shared card. Given only on another organization's
   * Email page: the card says whether it is that organization's default, and eligible cards offer
   * to start or stop that.
   */
  sharedFor?: SharedCardOrganization;
  /** The open edit and delete dialogs, rendered next to the card rather than inside its header. */
  children?: React.ReactNode;
}

/**
 * Where a shared card stands on organization X's page: whether X is on its list (which then holds
 * at most X), and the name of X's own default that comes first instead, if X has one.
 */
const sharedStanding = (config: IEmailConfig, sharedFor?: SharedCardOrganization) => {
  const isSharedDefaultOf =
    !!sharedFor && (config.defaultForOrganizationIds ?? []).includes(sharedFor.id);
  return {
    isSharedDefaultOf,
    inUseInstead: isSharedDefaultOf ? sharedFor.ownDefaultName : undefined,
  };
};

/** The header chips: ORG DEFAULT or ASSIGNED · NOT IN USE, the platform and project defaults, DEFAULT FOR N ORGS. */
function CardChips({
  config,
  showOrganization,
  showsDefaultChips,
  showsDefaultForCount,
  isSharedDefaultOf,
  inUseInstead,
}: Readonly<{
  config: IEmailConfig;
  showOrganization: boolean;
  showsDefaultChips: boolean;
  showsDefaultForCount: boolean;
  isSharedDefaultOf: boolean;
  inUseInstead?: string;
}>) {
  const { t } = useT("os.communication.mail");
  const defaultForIds = config.defaultForOrganizationIds ?? [];
  // The organization's own default comes first, so a shared one is then assigned but not in use.
  const showsOrgDefault =
    (showOrganization && !!config.isOrganizationDefault) || (isSharedDefaultOf && !inUseInstead);
  return (
    <>
      {showsOrgDefault && <Badge variant="info">{t("EMAIL_CONFIGURE.ORG_DEFAULT")}</Badge>}
      {inUseInstead && <Badge variant="outline">{t("EMAIL_CONFIGURE.ASSIGNED_NOT_IN_USE")}</Badge>}
      {showsDefaultChips && config.isDefault && (
        <Badge variant="secondary">{t("EMAIL_CONFIGURE.PLATFORM_DEFAULT")}</Badge>
      )}
      {showsDefaultChips && config.isProjectFallback && (
        <Badge variant="success">{t("EMAIL_CONFIGURE.PROJECT_DEFAULT")}</Badge>
      )}
      {showsDefaultForCount && defaultForIds.length > 0 && (
        <Badge variant="outline">
          {t("EMAIL_CONFIGURE.DEFAULT_FOR_COUNT", { count: defaultForIds.length })}
        </Badge>
      )}
    </>
  );
}

/**
 * Which menu actions a card offers. The default record is editable only in its sender name, which
 * an inbound record does not have; it is never deletable. Every change needs `email::manage`,
 * delete `email::delete` (SPEC37 H13).
 */
const cardActions = (
  config: IEmailConfig,
  can: (feature: string, operation?: string) => boolean,
  offered: {
    assign: boolean;
    projectDefault: boolean;
    defaultForOrganizations: boolean;
    sharedFor: boolean;
  },
) => {
  const canManage = can("email", "manage");
  const sharedEligible = canManage && isSharedDefaultEligible(config);
  return {
    canEdit: canManage && (!config.isDefault || !config.isInbound),
    canDelete: can("email", "delete") && !config.isDefault,
    canAssign: canManage && offered.assign && !config.isInbound,
    canToggleProjectDefault:
      canManage && offered.projectDefault && isProjectDefaultEligible(config),
    canDefaultForOrganizations: sharedEligible && offered.defaultForOrganizations,
    canToggleSharedDefault: sharedEligible && offered.sharedFor,
  };
};

/** One configuration: header with chips and the ⋮ menu, details when expanded. */
export function EmailConfigCard({
  config,
  isFirst,
  showOrganization,
  organizationName,
  onEdit,
  onDelete,
  onAssign,
  showDefaultChips = false,
  onToggleProjectDefault,
  projectDefaultPending = false,
  onDefaultForOrganizations,
  sharedFor,
  children,
}: Readonly<EmailConfigCardProps>) {
  const { t } = useT("os.communication.mail");
  const can = useCan();
  const isMediumScreen = useMediaQuery(`(max-width: 1180px)`);
  const isMobileScreen = useMediaQuery(`(max-width: 768px)`);
  const gridClassName = cn(
    "mt-5 grid grid-cols-3 space-y-2",
    isMediumScreen && "gap-12",
    isMobileScreen && "grid-cols-1 gap-6",
  );
  const {
    canEdit,
    canDelete,
    canAssign,
    canToggleProjectDefault,
    canDefaultForOrganizations,
    canToggleSharedDefault,
  } = cardActions(config, can, {
    assign: !!onAssign,
    projectDefault: !!onToggleProjectDefault,
    defaultForOrganizations: !!onDefaultForOrganizations,
    sharedFor: !!sharedFor,
  });
  const defaultForIds = config.defaultForOrganizationIds ?? [];
  const { isSharedDefaultOf, inUseInstead } = sharedStanding(config, sharedFor);

  return (
    <AccordionItem
      value={config.itemId}
      className={cn("rounded-sm border bg-background px-4", !isFirst && "mt-6")}
    >
      {/* The menu sits beside the trigger, not inside it: a button inside the accordion's button
          is invalid, and would fold "More actions for …" into the card's own accessible name. */}
      <div className="relative">
        <AccordionTrigger className="text-xl font-semibold hover:no-underline">
          <div className="flex w-full min-w-0 flex-wrap items-center gap-2 pr-14 text-left">
            <span className="break-words">{config.name}</span>
            <CardChips
              config={config}
              showOrganization={showOrganization}
              showsDefaultChips={showDefaultChips || showOrganization}
              showsDefaultForCount={!!onDefaultForOrganizations}
              isSharedDefaultOf={isSharedDefaultOf}
              inUseInstead={inUseInstead}
            />
          </div>
        </AccordionTrigger>
        {(canAssign ||
          canDefaultForOrganizations ||
          canToggleSharedDefault ||
          canToggleProjectDefault ||
          canEdit ||
          canDelete) && (
          <div className="absolute right-6 top-1/2 -translate-y-1/2">
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <Button
                  size="sm"
                  variant="ghost"
                  aria-label={t("EMAIL_CONFIGURE.MORE_ACTIONS", { name: config.name })}
                  className="h-7 w-7 p-0 text-muted-foreground hover:text-high-emphasis"
                >
                  <EllipsisVertical className="h-4 w-4" />
                </Button>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="end">
                {canAssign && (
                  <DropdownMenuItem className="gap-2" onSelect={onAssign}>
                    <ListChecks className="h-3.5 w-3.5" />
                    <span>{t("EMAIL_CONFIGURE.ASSIGN_TEMPLATES")}</span>
                  </DropdownMenuItem>
                )}
                {canDefaultForOrganizations && (
                  <DropdownMenuItem className="gap-2" onSelect={onDefaultForOrganizations}>
                    <Building2 className="h-3.5 w-3.5" />
                    <span>{t("EMAIL_CONFIGURE.DEFAULT_FOR_ORGANIZATIONS")}</span>
                  </DropdownMenuItem>
                )}
                {sharedFor && canToggleSharedDefault && (
                  <DropdownMenuItem
                    className="gap-2"
                    disabled={sharedFor.pending}
                    onSelect={sharedFor.onToggle}
                  >
                    {isSharedDefaultOf ? (
                      <CircleOff className="h-3.5 w-3.5" />
                    ) : (
                      <Building2 className="h-3.5 w-3.5" />
                    )}
                    <span>
                      {isSharedDefaultOf
                        ? t("EMAIL_CONFIGURE.STOP_USING_AS_ORGANIZATION_DEFAULT", {
                            organization: sharedFor.name,
                          })
                        : t("EMAIL_CONFIGURE.USE_AS_ORGANIZATION_DEFAULT", {
                            organization: sharedFor.name,
                          })}
                    </span>
                  </DropdownMenuItem>
                )}
                {canToggleProjectDefault && (
                  <DropdownMenuItem
                    className="gap-2"
                    disabled={projectDefaultPending}
                    onSelect={onToggleProjectDefault}
                  >
                    {config.isProjectFallback ? (
                      <StarOff className="h-3.5 w-3.5" />
                    ) : (
                      <Star className="h-3.5 w-3.5" />
                    )}
                    <span>
                      {config.isProjectFallback
                        ? t("EMAIL_CONFIGURE.REMOVE_AS_PROJECT_DEFAULT")
                        : t("EMAIL_CONFIGURE.SET_AS_PROJECT_DEFAULT")}
                    </span>
                  </DropdownMenuItem>
                )}
                {canEdit && (
                  <DropdownMenuItem className="gap-2" onSelect={onEdit}>
                    <Pencil className="h-3.5 w-3.5" />
                    <span>{t("common:EDIT")}</span>
                  </DropdownMenuItem>
                )}
                {canDelete && (
                  <DropdownMenuItem className="gap-2 text-destructive" onSelect={onDelete}>
                    <Trash className="h-3.5 w-3.5" />
                    <span>{t("common:DELETE")}</span>
                  </DropdownMenuItem>
                )}
              </DropdownMenuContent>
            </DropdownMenu>
          </div>
        )}
      </div>
      {sharedFor && inUseInstead && (
        <p className="pb-3 text-sm text-muted-foreground">
          {t("EMAIL_CONFIGURE.OWN_DEFAULT_COMES_FIRST", {
            own: inUseInstead,
            organization: sharedFor.name,
          })}
        </p>
      )}
      {children}
      <AccordionContent>
        {config.isPlatformManaged ? (
          <PlatformManagedDetails config={config} gridClassName={gridClassName} />
        ) : (
          <>
            <div className={gridClassName}>
              <div>
                <p className="text-sm text-muted-foreground">
                  {config.isInbound ? t("EMAIL_CONFIGURE.SERVER_NAME") : t("EMAIL_CONFIGURE.HOST")}
                </p>
                <p className="text-base">{config.host}</p>
              </div>
              <div className="ml-1">
                <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.PORT")}</p>
                <p className="text-base">{config.port}</p>
              </div>
              <div>
                <div className="mb-4">
                  <p className="text-sm text-muted-foreground">{t("common:TYPE")}</p>
                  <p className="text-base">
                    {config.isInbound
                      ? t("EMAIL_CONFIGURE.INBOUND")
                      : t("EMAIL_CONFIGURE.OUTBOUND")}
                  </p>
                </div>
              </div>
            </div>
            <div className={gridClassName}>
              {!config.isInbound && (
                <>
                  <div>
                    <p className="text-sm text-muted-foreground">
                      {t("EMAIL_CONFIGURE.SENDER_NAME")}
                    </p>
                    <p className="text-base">{config.senderName}</p>
                  </div>
                  <div>
                    <p className="text-sm text-muted-foreground">
                      {t("EMAIL_CONFIGURE.SENDER_ADDRESS")}
                    </p>
                    <p className="text-base">{config.senderAddress}</p>
                  </div>
                </>
              )}
              <div>
                <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.PROVIDER")}</p>
                <p className="text-base">{getMailProviderLabel(config.provider)}</p>
              </div>
            </div>
            <ConfigCredentials config={config} gridClassName={gridClassName} />
          </>
        )}
        <div className={gridClassName}>
          {showOrganization && (
            <div>
              <p className="text-sm text-muted-foreground">{t("EMAIL_CONFIGURE.ORGANIZATION")}</p>
              <p className="text-base">{organizationName}</p>
            </div>
          )}
          <ConfigUsage configurationId={config.itemId} />
          {onDefaultForOrganizations && defaultForIds.length > 0 && (
            <DefaultForRow
              organizationIds={defaultForIds}
              onChange={canDefaultForOrganizations ? onDefaultForOrganizations : undefined}
            />
          )}
        </div>
      </AccordionContent>
    </AccordionItem>
  );
}
