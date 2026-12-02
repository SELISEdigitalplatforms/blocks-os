import React, { useState } from "react";
import { Mail } from "lucide-react";
import DeleteEmailConfig from "@blocks-communication/mail/components/email-service/modals/delete-email-config/delete-email-config";
import NewConfiguration from "@blocks-communication/mail/components/email-service/modals/new-configuration/new-configuration";
import { AssignTemplatesDialog } from "@blocks-communication/mail/components/email-service/modals/assign-templates/assign-templates";
import { DefaultForOrganizationsDialog } from "@blocks-communication/mail/components/email-service/modals/default-for-organizations/default-for-organizations";
import EditDefaultSenderName from "@blocks-communication/mail/components/email-service/modals/edit-default-sender-name/edit-default-sender-name";
import {
  EmailConfigCard,
  isProjectDefaultEligible,
} from "@blocks-communication/mail/components/email-service/email-config-card/email-config-card";
import { Accordion } from "@/components/ui-kits/accordion/accordion";
import { Banner } from "@/components/ui-kits/banner/banner";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { IEmailConfig } from "@blocks-communication/mail/models/email";
import {
  useGetEmailSecretConfigs,
  useSetOrganizationDefaults,
  useSetProjectFallback,
} from "@blocks-communication/mail/hooks/use-email-config";
import { showErrorToast, toast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import { useEmailOrganization } from "@blocks-communication/mail/hooks/use-email-organization";
import {
  DEFAULT_ORGANIZATION_ID,
  organizationOf,
} from "@blocks-communication/mail/constants/organization";
import { sharedOrganizationDefault } from "@blocks-communication/mail/constants/template-organization";
import { useGetOrganizationById } from "@blocks-idp/iam/hooks/use-organization";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { EmptyState } from "@/components/ui-kits/empty-state";
import { parseAsBoolean, useQueryState } from "nuqs";
import { useProjectStore, useT } from "@seliseblocks/genesis-os";

interface EmailConfigurationProps {
  addConfigOpen?: boolean;
  onAddConfigOpenChange?: (open: boolean) => void;
  /**
   * The Email page lists one organization at a time, picked in its header. Other hosts (the
   * authentication settings dialog) list every configuration, as before organizations.
   */
  organizationScoped?: boolean;
}

interface ConfigListProps {
  configs: IEmailConfig[];
  showOrganization: boolean;
  organizationNameOf: (config: IEmailConfig) => string;
  /** The list whose first card opens expanded; a later section starts collapsed. */
  expandFirst: boolean;
  /**
   * Every configuration the page loaded (the organization's and the Default organization's), for
   * the Assign templates dialog's "Current configuration" names. Without it, no card offers the
   * dialog (hosts other than the Email page).
   */
  assignConfigs?: IEmailConfig[];
  /** The PLATFORM DEFAULT and PROJECT DEFAULT chips, which the Email page shows with or without organizations. */
  showDefaultChips?: boolean;
  /**
   * Whether the cards offer "Set/Remove as project default": the Email page while it shows the
   * Default organization, or without organizations. Never on another organization's page.
   */
  canChangeProjectDefault?: boolean;
  /**
   * Whether the cards offer "Default for organizations" and show whom they are the default of: the
   * Email page while it shows the Default organization, with organizations on.
   */
  canManageSharedDefaults?: boolean;
  /**
   * The organization whose page lists these shared cards, with its own default's name: the cards
   * say whether they are its default and offer to start or stop that.
   */
  sharedFor?: SharedForOrganization;
  /**
   * The Default organization configuration the page's organization shares as its default, named in
   * the edit form of the organization's own configurations.
   */
  sharedDefaultName?: string;
}

interface SharedForOrganization {
  id: string;
  name: string;
  ownDefaultName?: string;
}

/**
 * Sets or removes the project default for one configuration, with the toasts the Email page shows.
 * Nothing changes on the card until the list refetches, so a failure leaves it as it was.
 */
function useToggleProjectDefault() {
  const { t } = useT("os.communication.mail");
  const { mutateAsync, isPending, variables } = useSetProjectFallback();
  const toggle = async (config: IEmailConfig) => {
    const isProjectFallback = !config.isProjectFallback;
    try {
      const res = await mutateAsync({ configurationId: config.itemId, isProjectFallback });
      if (res.isSuccess) {
        toast({
          variant: "success",
          title: t("common:SUCCESS"),
          description: isProjectFallback
            ? t("EMAIL_CONFIGURE.PROJECT_DEFAULT_SET", { name: config.name })
            : t("EMAIL_CONFIGURE.PROJECT_DEFAULT_REMOVED", { name: config.name }),
        });
      } else {
        showErrorToast({ errors: res.errors });
      }
    } catch (error) {
      showErrorToast({ errors: isErrorWithErrors(error) ? error.errors : undefined });
    }
  };
  return {
    toggle,
    isPendingFor: (config: IEmailConfig) =>
      isPending && variables?.configurationId === config.itemId,
  };
}

/**
 * Starts or stops a shared configuration being one organization's default, from that
 * organization's page, with the toasts the Email page shows. The card changes when the list
 * refetches, so a failure leaves it as it was.
 */
function useToggleSharedDefault() {
  const { t } = useT("os.communication.mail");
  const { mutateAsync, isPending, variables } = useSetOrganizationDefaults();
  const toggle = async (config: IEmailConfig, organization: SharedForOrganization) => {
    const isListed = !!config.defaultForOrganizationIds?.includes(organization.id);
    const ids = [organization.id];
    try {
      const res = await mutateAsync({
        configurationId: config.itemId,
        add: isListed ? [] : ids,
        remove: isListed ? ids : [],
      });
      if (res.isSuccess) {
        const values = { name: config.name, organization: organization.name };
        toast({
          variant: "success",
          title: t("common:SUCCESS"),
          description: isListed
            ? t("EMAIL_CONFIGURE.ORGANIZATION_DEFAULT_REMOVED", values)
            : t("EMAIL_CONFIGURE.ORGANIZATION_DEFAULT_SET", values),
        });
      } else {
        showErrorToast({ errors: res.errors });
      }
    } catch (error) {
      showErrorToast({ errors: isErrorWithErrors(error) ? error.errors : undefined });
    }
  };
  return {
    toggle,
    isPendingFor: (config: IEmailConfig) =>
      isPending && variables?.configurationId === config.itemId,
  };
}

/**
 * Cards with their own edit and delete dialogs. The id of the one row whose dialog is open is kept,
 * because every row renders its own dialog: a shared boolean opened all of them at once, and the
 * last row's dialog, on top, was the one acted on.
 */
function ConfigList({
  configs,
  showOrganization,
  organizationNameOf,
  expandFirst,
  assignConfigs,
  showDefaultChips = false,
  canChangeProjectDefault = false,
  canManageSharedDefaults = false,
  sharedFor,
  sharedDefaultName,
}: Readonly<ConfigListProps>) {
  const { t } = useT("os.communication.mail");
  const projectDefault = useToggleProjectDefault();
  const sharedDefault = useToggleSharedDefault();
  const [editingId, setEditingId] = useState<string | null>(null);
  const [deletingId, setDeletingId] = useState<string | null>(null);
  const [assigningId, setAssigningId] = useState<string | null>(null);
  const [sharingId, setSharingId] = useState<string | null>(null);

  return (
    <Accordion
      type="single"
      collapsible
      className="mt-6"
      defaultValue={expandFirst ? configs[0]?.itemId : undefined}
    >
      {configs.map((config, index) => (
        <EmailConfigCard
          key={config.itemId}
          config={config}
          isFirst={index === 0}
          showOrganization={showOrganization}
          organizationName={organizationNameOf(config)}
          onEdit={() => setEditingId(config.itemId)}
          onDelete={() => setDeletingId(config.itemId)}
          onAssign={assignConfigs ? () => setAssigningId(config.itemId) : undefined}
          showDefaultChips={showDefaultChips}
          onToggleProjectDefault={
            canChangeProjectDefault ? () => void projectDefault.toggle(config) : undefined
          }
          projectDefaultPending={projectDefault.isPendingFor(config)}
          onDefaultForOrganizations={
            canManageSharedDefaults ? () => setSharingId(config.itemId) : undefined
          }
          sharedFor={
            sharedFor && {
              ...sharedFor,
              onToggle: () => void sharedDefault.toggle(config, sharedFor),
              pending: sharedDefault.isPendingFor(config),
            }
          }
        >
          <Dialog
            open={editingId === config.itemId}
            onOpenChange={(isOpen) => setEditingId(isOpen ? config.itemId : null)}
          >
            {/* The form lives only while its dialog is open, so Cancel drops unsaved input
                and the next open starts from the stored record. */}
            {editingId === config.itemId && config.isDefault && (
              <EditDefaultSenderName config={config} onClose={() => setEditingId(null)} />
            )}
            {editingId === config.itemId && !config.isDefault && (
              <NewConfiguration
                dialogTitle={t("EMAIL_CONFIGURE.EDIT_CONFIGURATION")}
                previousData={config}
                isEdit={true}
                organization={
                  showOrganization
                    ? { id: organizationOf(config), name: organizationNameOf(config) }
                    : undefined
                }
                sharedDefaultName={sharedDefaultName}
                onClose={() => setEditingId(null)}
              />
            )}
          </Dialog>
          <Dialog
            open={deletingId === config.itemId}
            onOpenChange={(isOpen) => setDeletingId(isOpen ? config.itemId : null)}
          >
            {deletingId === config.itemId && (
              <DeleteEmailConfig
                configId={config.itemId}
                projectDefaultName={config.isProjectFallback ? config.name : undefined}
                // H14 for every non-empty list the page loaded; an organization's page holds only its own id.
                sharedDefault={{
                  name: config.name,
                  count: config.defaultForOrganizationIds?.length ?? 0,
                }}
                onClose={() => setDeletingId(null)}
              />
            )}
          </Dialog>
          {assignConfigs && (
            <Dialog
              open={assigningId === config.itemId}
              onOpenChange={(isOpen) => setAssigningId(isOpen ? config.itemId : null)}
            >
              {/* Mounted only while open, so each opening starts with no selection (C9). */}
              {assigningId === config.itemId && (
                <AssignTemplatesDialog
                  config={config}
                  configs={assignConfigs}
                  organizationName={organizationNameOf(config)}
                  showOrganization={showOrganization}
                  onClose={() => setAssigningId(null)}
                />
              )}
            </Dialog>
          )}
          {canManageSharedDefaults && (
            // Opened from the menu or the card's Change, never by a trigger inside: it only closes.
            <Dialog open={sharingId === config.itemId} onOpenChange={() => setSharingId(null)}>
              {/* Mounted only while open, so each opening starts from the card's current list. */}
              {sharingId === config.itemId && (
                <DefaultForOrganizationsDialog config={config} onClose={() => setSharingId(null)} />
              )}
            </Dialog>
          )}
        </EmailConfigCard>
      ))}
    </Accordion>
  );
}

/** The page's organization, its name, and whether the page is split by organization at all. */
function useListedOrganization(organizationScoped: boolean) {
  const { t } = useT("os.communication.mail");
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  const organization = useEmailOrganization();
  const byOrganization = organizationScoped && organization.isMultiOrgEnabled;
  const selectedOrganizationId = organization.selectedOrganizationId;
  // A non-Default organization of a multi-org page; the Default organization is not an IAM record.
  const isOtherOrganization = byOrganization && selectedOrganizationId !== DEFAULT_ORGANIZATION_ID;
  const { data: selectedOrganization } = useGetOrganizationById({
    projectKey: tenantId,
    itemId: isOtherOrganization ? selectedOrganizationId : "",
  });
  const defaultOrganizationName = t("EMAIL_CONFIGURE.DEFAULT_ORGANIZATION");
  const selectedOrganizationName = isOtherOrganization
    ? (selectedOrganization?.organization?.name ?? selectedOrganizationId)
    : defaultOrganizationName;

  return {
    byOrganization,
    isOtherOrganization,
    selectedOrganizationId,
    selectedOrganizationName,
    // The Email page waits for the organization config; other hosts list everything at once.
    isLoading: organizationScoped && organization.isLoading,
    organizationNameOf: (config: IEmailConfig) =>
      organizationOf(config) === DEFAULT_ORGANIZATION_ID
        ? defaultOrganizationName
        : selectedOrganizationName,
  };
}

/** The selected organization's configurations, and the Default organization's shared ones below them. */
const splitByOrganization = (
  data: IEmailConfig[],
  listed: { byOrganization: boolean; isOtherOrganization: boolean; selectedOrganizationId: string },
) => ({
  organizationConfigs: listed.byOrganization
    ? data.filter((config) => organizationOf(config) === listed.selectedOrganizationId)
    : data,
  sharedConfigs: listed.isOtherOrganization
    ? data.filter((config) => organizationOf(config) === DEFAULT_ORGANIZATION_ID)
    : [],
});

/**
 * "No project default yet", naming the platform default: shown while no configuration is the
 * project default and at least one could be. Nothing when the platform record isn't loaded.
 */
function NoProjectDefaultBanner({ configs }: Readonly<{ configs: IEmailConfig[] }>) {
  const { t } = useT("os.communication.mail");
  const platformDefault = configs.find((config) => config.isDefault && !config.isInbound);
  const show =
    !!platformDefault &&
    !configs.some((config) => config.isProjectFallback) &&
    configs.some(isProjectDefaultEligible);
  if (!show) return null;
  return (
    <Banner variant="info" className="mb-0 mt-6">
      {t("EMAIL_CONFIGURE.NO_PROJECT_DEFAULT", { name: platformDefault.name })}
    </Banner>
  );
}

/** No configurations: the project's empty state, or the selected organization's. */
function ConfigurationsEmptyState({ organizationName }: Readonly<{ organizationName?: string }>) {
  const { t } = useT("os.communication.mail");
  return organizationName ? (
    <EmptyState
      icon={Mail}
      title={t("EMAIL_CONFIGURE.ORGANIZATION_EMPTY_TITLE", { organization: organizationName })}
      description={t("EMAIL_CONFIGURE.ORGANIZATION_EMPTY_DESCRIPTION", {
        organization: organizationName,
      })}
    />
  ) : (
    <EmptyState
      icon={Mail}
      title={t("EMAIL_CONFIGURE.EMPTY_TITLE")}
      description={t("EMAIL_CONFIGURE.EMPTY_DESCRIPTION")}
    />
  );
}

export function EmailConfiguration({
  addConfigOpen,
  onAddConfigOpenChange,
  organizationScoped = false,
}: EmailConfigurationProps = {}) {
  const { t } = useT("os.communication.mail");
  const [internalOpen, setInternalOpen] = useState<boolean>(false);
  const open = addConfigOpen ?? internalOpen;
  const setOpen = onAddConfigOpenChange || setInternalOpen;

  const listed = useListedOrganization(organizationScoped);
  // Without organizations the page lists everything, as before; it waits for the organization
  // config on the Email page so it doesn't list everything first and then one organization.
  const { isLoading, data: secretData } = useGetEmailSecretConfigs(
    listed.byOrganization ? listed.selectedOrganizationId : undefined,
    !listed.isLoading,
  );
  // Assign templates is an Email-page action (SPEC32 H6); other hosts list cards only.
  const assignConfigs = organizationScoped ? (secretData?.configurations ?? []) : undefined;
  // The project default is changed on the Email page while it shows the Default organization, or
  // when the project has no organizations; an organization's page only lists the shared cards.
  const canChangeProjectDefault = organizationScoped && !listed.isOtherOrganization;
  const { organizationConfigs, sharedConfigs } = splitByOrganization(
    secretData?.configurations || [],
    listed,
  );
  // Shared defaults exist only with organizations: managed on the Default organization's page,
  // started or stopped per organization on its own page.
  const canManageSharedDefaults = listed.byOrganization && !listed.isOtherOrganization;
  const sharedFor = listed.isOtherOrganization
    ? {
        id: listed.selectedOrganizationId,
        name: listed.selectedOrganizationName,
        ownDefaultName: organizationConfigs.find(
          (config) => config.isOrganizationDefault && !config.isInbound,
        )?.name,
      }
    : undefined;
  const sharedDefaultName = listed.isOtherOrganization
    ? sharedOrganizationDefault(sharedConfigs, listed.selectedOrganizationId)?.name
    : undefined;

  if (isLoading || listed.isLoading) {
    return (
      <div className="grid gap-2">
        {Array.from({ length: 6 }).map((_, index) => (
          <Skeleton key={index} className="h-12 w-full rounded" />
        ))}
      </div>
    );
  }

  return (
    <div>
      <Dialog open={open} onOpenChange={setOpen}>
        {open && (
          <NewConfiguration
            dialogTitle={t("EMAIL_CONFIGURE.ADD_CONFIGURATION")}
            onClose={() => setOpen(false)}
            isEdit={false}
            organization={
              listed.byOrganization
                ? { id: listed.selectedOrganizationId, name: listed.selectedOrganizationName }
                : undefined
            }
            organizationHasDefault={organizationConfigs.some(
              (config) => config.isOrganizationDefault,
            )}
            sharedDefaultName={sharedDefaultName}
          />
        )}
      </Dialog>
      {listed.byOrganization && (
        <div className="mt-6 flex flex-col gap-1">
          <h2 className="text-sm font-semibold uppercase tracking-wide text-muted-foreground">
            {t("EMAIL_CONFIGURE.ORGANIZATION_SECTION", {
              organization: listed.selectedOrganizationName,
              count: organizationConfigs.length,
            })}
          </h2>
          {!listed.isOtherOrganization && (
            <p className="text-sm text-muted-foreground">
              {t("EMAIL_CONFIGURE.DEFAULT_ORGANIZATION_SECTION_HINT")}
            </p>
          )}
        </div>
      )}
      {canChangeProjectDefault && <NoProjectDefaultBanner configs={organizationConfigs} />}
      {organizationConfigs.length > 0 ? (
        <ConfigList
          configs={organizationConfigs}
          showOrganization={listed.byOrganization}
          organizationNameOf={listed.organizationNameOf}
          expandFirst
          assignConfigs={assignConfigs}
          showDefaultChips={organizationScoped}
          canChangeProjectDefault={canChangeProjectDefault}
          canManageSharedDefaults={canManageSharedDefaults}
          sharedDefaultName={sharedDefaultName}
        />
      ) : (
        <ConfigurationsEmptyState
          organizationName={
            listed.isOtherOrganization ? listed.selectedOrganizationName : undefined
          }
        />
      )}
      {sharedConfigs.length > 0 && (
        <section className="mt-8">
          <h2 className="text-sm font-semibold uppercase tracking-wide text-muted-foreground">
            {t("EMAIL_CONFIGURE.FROM_DEFAULT_ORGANIZATION")}
          </h2>
          <p className="text-sm text-muted-foreground">
            {t("EMAIL_CONFIGURE.DEFAULT_ORGANIZATION_SECTION_HINT")}
          </p>
          <ConfigList
            configs={sharedConfigs}
            showOrganization={listed.byOrganization}
            organizationNameOf={listed.organizationNameOf}
            expandFirst={organizationConfigs.length === 0}
            assignConfigs={assignConfigs}
            showDefaultChips={organizationScoped}
            sharedFor={sharedFor}
          />
        </section>
      )}
    </div>
  );
}

export function EmailConfigurationPage() {
  const [addOpen, setAddOpen] = useQueryState("emailConfig", parseAsBoolean.withDefault(false));
  return (
    <EmailConfiguration
      addConfigOpen={addOpen}
      onAddConfigOpenChange={setAddOpen}
      organizationScoped
    />
  );
}
