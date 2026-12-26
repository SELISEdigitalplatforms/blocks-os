import { PageHeader } from "@/components/page-header/page-header";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { DialogTrigger } from "@/components/ui-kits/dialog/dialog";
import { SECRET_MANAGEMENT_NAV_GROUPS } from "@/constants/secret-management-nav";
import { CreateSecretButton } from "@/cross-modules/secrets/components/secret-form-modal/create-secret-button";
import { CreateClientCredential } from "@blocks-idp/authentication/components/create-client-credential/create-client-credential";
import { useListAuthClientCredentials } from "@blocks-idp/authentication/hooks/use-auth-clients";
import { AddService } from "@blocks-identifier/components/add-service/add-service";
import { CreateOIDC } from "@blocks-idp/authentication/components/create-oidc";
import { ConfigureCaptchaModal } from "@blocks-idp/captcha/modals/configure-captcha-modal";
import { ConfigureMagicUrlModal } from "@blocks-utilities/components/magic-url-config-dialog/configure-magic-url-modal";
import {
  OidcBrandingHeaderProvider,
  useOidcBrandingHeaderOptional,
} from "@blocks-idp/authentication/contexts/oidc-branding-header-context";
import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import { Plus, Loader2, Notebook, LayoutTemplate, Smartphone } from "lucide-react";
import { parseAsBoolean, parseAsString, useQueryState } from "nuqs";
import { useNotificationNavigation } from "@/cross-modules/communication/notification/hooks/use-notification-navigation";
import { NotificationConfigTransferActions } from "@/cross-modules/communication/notification/components/notification-config-transfer-actions";
import { Outlet, useLocation, useNavigate } from "react-router";
import { useScopedPath } from "@seliseblocks/genesis-os/hooks";
import { EmailOrganizationPicker } from "@blocks-communication/mail/components/email-service/email-organization-picker/email-organization-picker";
import { ADD_WEBHOOK_QUERY_KEY } from "@/cross-modules/webhooks/constants/webhooks.constant";
import { useGetWebhooks } from "@/cross-modules/webhooks/hooks/use-webhooks";
import { WebhookTransferActions } from "@/cross-modules/webhooks/components/webhook-transfer-actions";
import { ActionTransferActions } from "@/cross-modules/actions/components/action-transfer-actions";
import { useCan } from "@/lib/feature-access/feature-access-context";

const KEY_ADD_CONFIGURATION = "SECRET_MANAGEMENT.ADD_CONFIGURATION";

function SecretManagementHeaderActions({
  isOidcBranding,
  currentPath,
  setIsAddIdpOpen,
  setIsEmailConfigOpen,
  openNotificationNew,
  openNotificationPush,
  setIsManagedServicesGuideOpen,
  setIsClientCredentialOpen,
  setIsAddWebhookOpen,
}: Readonly<{
  isOidcBranding: boolean;
  currentPath: string;
  setIsAddIdpOpen: (value: boolean) => void;
  setIsEmailConfigOpen: (value: boolean) => void;
  openNotificationNew: () => void;
  openNotificationPush: () => void;
  setIsManagedServicesGuideOpen: (value: boolean) => void;
  setIsClientCredentialOpen: (value: boolean) => void;
  setIsAddWebhookOpen: (value: boolean) => void;
}>) {
  const { t } = useT("os.secret-management");
  const brandingHeader = useOidcBrandingHeaderOptional();
  const navigate = useNavigate();
  const scoped = useScopedPath();
  // Header actions only for a member holding the operation they need (SPEC37 H13).
  const can = useCan();

  if (isOidcBranding && brandingHeader?.actions && can("oidc", "manage")) {
    const { onSave, onUndo, isBusy, isDirty, isValid } = brandingHeader.actions;
    return (
      <>
        <Button
          type="button"
          variant="outline"
          size="sm"
          onClick={onUndo}
          disabled={isBusy || !isDirty}
        >
          {t("SECRET_MANAGEMENT.UNDO")}
        </Button>
        <Button type="button" size="sm" onClick={onSave} disabled={isBusy || !isDirty || !isValid}>
          {isBusy ? (
            <>
              <Loader2 className="mr-2 h-4 w-4 animate-spin" />
              {t("SECRET_MANAGEMENT.SAVING")}
            </>
          ) : (
            t("common:SAVE")
          )}
        </Button>
      </>
    );
  }

  return (
    <>
      {!isOidcBranding && currentPath === "oidc" && can("oidc", "manage") && (
        <>
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() => navigate(scoped("secret-management/oidc/branding"))}
          >
            <LayoutTemplate className="h-4 w-4" />
            <span className="ml-2">{t("SECRET_MANAGEMENT.MANAGE_TEMPLATE")}</span>
          </Button>
          <CreateOIDC />
        </>
      )}
      {currentPath === "client-credentials" && can("client-credentials", "manage") && (
        <Button size="sm" onClick={() => setIsClientCredentialOpen(true)}>
          <Plus className="h-5 w-5" />
          <span className="sr-only sm:not-sr-only sm:ml-2.5 sm:text-sm sm:whitespace-nowrap">
            {t("common:ADD")}
          </span>
        </Button>
      )}
      {currentPath === "identity-providers" && can("identity-providers", "manage") && (
        <Button size="sm" onClick={() => setIsAddIdpOpen(true)}>
          <Plus className="h-5 w-5" />
          <span className="sr-only sm:not-sr-only sm:ml-2.5 sm:text-sm sm:whitespace-nowrap">
            {t("common:ADD")}
          </span>
        </Button>
      )}
      {currentPath === "captcha" && can("captcha", "manage") && (
        <ConfigureCaptchaModal>
          <DialogTrigger asChild>
            <Button size="sm">
              <Plus className="h-5 w-5" />
              <span className="sr-only sm:not-sr-only sm:ml-2.5 sm:text-sm sm:whitespace-nowrap">
                {t(KEY_ADD_CONFIGURATION)}
              </span>
            </Button>
          </DialogTrigger>
        </ConfigureCaptchaModal>
      )}
      {currentPath === "magic-url" && (
        <ConfigureMagicUrlModal>
          <DialogTrigger asChild>
            <Button size="sm">
              <Plus className="h-5 w-5" />
              <span className="sr-only sm:not-sr-only sm:ml-2.5 sm:text-sm sm:whitespace-nowrap">
                {t(KEY_ADD_CONFIGURATION)}
              </span>
            </Button>
          </DialogTrigger>
        </ConfigureMagicUrlModal>
      )}
      {currentPath === "my-services" && (
        <>
          <Button variant="outline" size="sm" onClick={() => setIsManagedServicesGuideOpen(true)}>
            <Notebook className="aspect-square w-4" />
            <span className="sr-only sm:not-sr-only sm:ml-2 sm:text-sm sm:whitespace-nowrap">
              {t("SECRET_MANAGEMENT.SETUP_GUIDE")}
            </span>
          </Button>
          {can("services", "register") && <AddService />}
        </>
      )}
      {currentPath === "email" && (
        <>
          {/* Multi-org projects only; the page lists the picked organization's configurations. */}
          <EmailOrganizationPicker />
          {can("email", "manage") && (
            <Button size="sm" onClick={() => setIsEmailConfigOpen(true)}>
              <Plus className="h-5 w-5" />
              <span className="sr-only sm:not-sr-only sm:ml-2.5 sm:text-sm sm:whitespace-nowrap">
                {t(KEY_ADD_CONFIGURATION)}
              </span>
            </Button>
          )}
        </>
      )}
      {currentPath === "notification" && can("notification", "manage") && (
        <>
          <NotificationConfigTransferActions />
          <Button variant="outline" size="sm" onClick={openNotificationPush}>
            <Smartphone className="h-4 w-4" />
            <span className="sr-only sm:not-sr-only sm:ml-2 sm:text-sm sm:whitespace-nowrap">
              {t("SECRET_MANAGEMENT.PUSH")}
            </span>
          </Button>
          <Button size="sm" onClick={openNotificationNew}>
            <Plus className="h-5 w-5" />
            <span className="sr-only sm:not-sr-only sm:ml-2.5 sm:text-sm sm:whitespace-nowrap">
              {t("SECRET_MANAGEMENT.ADD_NOTIFICATION")}
            </span>
          </Button>
        </>
      )}
      {currentPath === "actions" && can("actions", "manage") && <ActionTransferActions />}
      {currentPath === "webhooks" && can("webhooks", "manage") && (
        <>
          <WebhookTransferActions />
          <AddWebhookHeaderButton onOpen={setIsAddWebhookOpen} />
        </>
      )}
      {currentPath === "secret" && can("secrets", "edit") && <CreateSecretButton />}
    </>
  );
}

// The empty list shows its own "Add webhook" button, so the header one appears only once
// webhooks exist. It shares the list page's query, so this adds no request.
function AddWebhookHeaderButton({ onOpen }: Readonly<{ onOpen: (value: boolean) => void }>) {
  const { t } = useT("os.secret-management");
  const { data } = useGetWebhooks();
  if (!data || data.length === 0) return null;
  return (
    <Button size="sm" onClick={() => onOpen(true)}>
      <Plus className="h-5 w-5" />
      <span className="sr-only sm:not-sr-only sm:ml-2.5 sm:text-sm sm:whitespace-nowrap">
        {t("SECRET_MANAGEMENT.ADD_WEBHOOK")}
      </span>
    </Button>
  );
}

export default function SecretManagementLayout() {
  const { pathname } = useLocation();
  const scoped = useScopedPath();
  // /secret-management/notification/<new|push|id> still belongs to the notification page.
  const notificationMatch = /\/secret-management\/notification(?:\/([^/]+))?\/?$/.exec(pathname);
  const currentPath = notificationMatch ? "notification" : (pathname.split("/").pop() ?? "secret");
  const oidcBrandingMatch = pathname.match(/\/oidc\/branding$/);
  const isOidcBranding = Boolean(oidcBrandingMatch);
  const secretManagementBase = scoped("secret-management");

  const tenantId = useProjectStore().selectedProject?.tenantId || "";
  // Each query drives header actions for its own page only, so gate it on the
  // active route to avoid fetching every page's data on every page.
  const { data: clientsData } = useListAuthClientCredentials(
    { projectKey: tenantId },
    currentPath === "client-credentials",
  );

  // Shared via URL so child routes can read/close the same modal
  const [, setIsAddIdpOpen] = useQueryState("addIdp", parseAsBoolean.withDefault(false));
  const [, setIsEmailConfigOpen] = useQueryState("emailConfig", parseAsBoolean.withDefault(false));
  const [, setIsAddWebhookOpen] = useQueryState(
    ADD_WEBHOOK_QUERY_KEY,
    parseAsBoolean.withDefault(false),
  );
  const notificationNav = useNotificationNavigation();
  // The notification form and the push page show their own title, so the list header steps aside.
  const isNotificationPageOpen = Boolean(notificationMatch?.[1]);
  const [, setIsManagedServicesGuideOpen] = useQueryState(
    "guideOpen",
    parseAsBoolean.withDefault(false),
  );
  const [isClientCredentialOpen, setIsClientCredentialOpen] = useQueryState(
    "clientCredentialOpen",
    parseAsBoolean.withDefault(false),
  );
  const [clientCredentialItemId, setClientCredentialItemId] = useQueryState(
    "clientCredentialItemId",
    parseAsString.withDefault(""),
  );

  const breadcrumbTitles = isOidcBranding
    ? {
        [`${secretManagementBase}/oidc`]: "OIDC",
        // null hides the segment, so the trail ends at "OIDC".
        [`${secretManagementBase}/oidc/branding`]: null,
      }
    : undefined;

  const currentItem =
    isOidcBranding || isNotificationPageOpen
      ? null
      : SECRET_MANAGEMENT_NAV_GROUPS.flatMap((g) => g.items).find(
          (item) => item.value === currentPath,
        );

  const headerActions = (
    <SecretManagementHeaderActions
      isOidcBranding={isOidcBranding}
      currentPath={currentPath}
      setIsAddIdpOpen={setIsAddIdpOpen}
      setIsEmailConfigOpen={setIsEmailConfigOpen}
      openNotificationNew={notificationNav.openNew}
      openNotificationPush={notificationNav.openPush}
      setIsManagedServicesGuideOpen={setIsManagedServicesGuideOpen}
      setIsClientCredentialOpen={setIsClientCredentialOpen}
      setIsAddWebhookOpen={setIsAddWebhookOpen}
    />
  );

  return (
    <OidcBrandingHeaderProvider>
      <div className="flex h-full min-h-0 flex-col overflow-hidden">
        <div className="flex-1 overflow-y-auto px-6 pb-6 pt-4">
          {isOidcBranding ? (
            <header className="mb-4 flex items-center justify-between gap-4 sm:mb-6">
              <PageBreadcrumb
                breadcrumbIndex={3}
                className="flex"
                customTitles={breadcrumbTitles}
              />
              <div className="flex shrink-0 items-center gap-2">{headerActions}</div>
            </header>
          ) : currentItem ? (
            <PageHeader
              title={currentItem.label}
              description={currentItem.desc}
              actions={headerActions}
            />
          ) : null}
          <Outlet />
        </div>
      </div>
      {currentPath === "client-credentials" && (
        <CreateClientCredential
          editClient={
            clientCredentialItemId
              ? ((clientsData ?? []).find((c) => c.itemId === clientCredentialItemId) ?? null)
              : null
          }
          open={isClientCredentialOpen}
          onOpenChange={(open) => {
            setIsClientCredentialOpen(open);
            if (!open) setClientCredentialItemId("");
          }}
          hideTrigger
        />
      )}
    </OidcBrandingHeaderProvider>
  );
}
