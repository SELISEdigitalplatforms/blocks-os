import { useState } from "react";
import { AlertCircle, Plus } from "lucide-react";
import { parseAsBoolean, parseAsString, useQueryState } from "nuqs";
import { Banner } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Label } from "@/components/ui-kits/label/label";
import { Switch } from "@/components/ui-kits/switch/switch";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { useGetProject } from "@/hooks/use-project";
import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import {
  useDeleteThirdPartyJwtProvider,
  useGetThirdPartyJwtProviders,
  useSaveThirdPartyJwtProvider,
  useUpdateThirdPartyJwtEnabled,
} from "@blocks-idp/authentication/hooks/use-third-party-jwt-provider";
import {
  requiresIdpHeader,
  toSavePayload,
  type ThirdPartyJwtProvider,
} from "@/cross-modules/identifier/models/third-party-jwt-provider.model";
import { ExternalIdpGallery, ExternalIdpGallerySkeleton } from "./external-idp-gallery";
import { MapJwtClaimModal } from "./map-jwt-claim-modal";
import { ProviderDetails } from "./provider-details";
import { ProviderFormModal } from "./provider-form-modal";
import { useCan } from "@/lib/feature-access/feature-access-context";

const I18N_MODULE = "os.idp.auth";

type TrustToggleProps = {
  checked: boolean;
  canEnable: boolean;
  activeCount: number;
  totalCount: number;
  isLoading: boolean;
  isError: boolean;
  isPending: boolean;
  onToggle: (next: boolean) => void;
};

/**
 * Tenant-scoped trust switch, set right beside its label so the two read as one control. Stays
 * disabled when enable would be rejected (no active provider). While a change is saving it shows
 * the requested position and ignores further clicks rather than greying out, so the thumb neither
 * vanishes nor jumps back; a refused change returns it to the stored value.
 */
function TrustToggle({
  checked,
  canEnable,
  activeCount,
  totalCount,
  isLoading,
  isError,
  isPending,
  onToggle,
}: Readonly<TrustToggleProps>) {
  const { t } = useT(I18N_MODULE);
  const canManage = useCan()("external-idp", "manage");
  const disabled = isLoading || isError || (!checked && !canEnable) || !canManage;

  if (isError) {
    return (
      <div className="flex min-w-0 grow basis-80 items-start gap-2.5 py-1" role="alert">
        <AlertCircle className="mt-0.5 h-4 w-4 shrink-0 text-destructive" aria-hidden="true" />
        <div className="min-w-0 space-y-0.5">
          <p className="text-sm font-medium text-destructive">
            {t("CERTIFICATES.TRUST_LOAD_ERROR_TITLE")}
          </p>
          <p className="text-xs text-muted-foreground">
            {t("CERTIFICATES.TRUST_LOAD_ERROR_MESSAGE")}
          </p>
        </div>
      </div>
    );
  }

  // One line of context after the label: why the switch is locked, otherwise how many of the
  // configured providers it currently covers. Nothing when there are none to count.
  let status: string | null = null;
  if (!checked && !canEnable) {
    status = t("CERTIFICATES.TRUST_NEEDS_PROVIDER");
  } else if (totalCount > 0) {
    status = t("CERTIFICATES.TRUST_ACTIVE_COUNT", { active: activeCount, count: totalCount });
  }

  return (
    <div className="flex min-w-0 grow basis-80 items-center gap-3">
      <Switch
        id="external-idp-trust"
        size="sm"
        checked={checked}
        disabled={disabled}
        aria-busy={isPending || undefined}
        aria-label={t("CERTIFICATES.TRUST_LABEL")}
        onCheckedChange={(next) => {
          if (disabled || isPending) return;
          onToggle(next);
        }}
      />
      <div className="flex min-w-0 flex-wrap items-baseline gap-x-3 gap-y-0.5">
        <Label htmlFor="external-idp-trust" className="text-sm font-semibold text-high-emphasis">
          {t("CERTIFICATES.TRUST_LABEL")}
        </Label>
        {isLoading ? (
          <Skeleton className="h-3 w-40 self-center" />
        ) : (
          status && <span className="text-[13px] text-muted-foreground">{status}</span>
        )}
      </div>
    </div>
  );
}

export const Certificates = () => {
  const { t } = useT(I18N_MODULE);
  // Adding a provider and the trust switch change the configuration (SPEC37 H13).
  const canManage = useCan()("external-idp", "manage");
  const projectKey = useProjectStore().selectedProject?.tenantId ?? "";
  const {
    data: projectResponse,
    isLoading: isProjectLoading,
    isError: isProjectError,
  } = useGetProject();
  const { data: providers, isLoading: isProvidersLoading } =
    useGetThirdPartyJwtProviders(projectKey);
  const { mutateAsync: deleteProvider } = useDeleteThirdPartyJwtProvider();
  const { mutateAsync: saveProvider, isPending: isTogglingActive } = useSaveThirdPartyJwtProvider();
  const { mutateAsync: updateTrust, isPending: isTrustPending } = useUpdateThirdPartyJwtEnabled();

  const [isFormOpen, setIsFormOpen] = useQueryState(
    "editExternalIdp",
    parseAsBoolean.withDefault(false),
  );
  const [editing, setEditing] = useState<ThirdPartyJwtProvider | null>(null);
  // The type picked by a card's "+". Component state, not part of the URL: a deep link to the
  // form opens it with nothing picked, and closing the form forgets it.
  const [preset, setPreset] = useState<string | undefined>(undefined);
  const [mapping, setMapping] = useState<ThirdPartyJwtProvider | null>(null);
  const [statusTarget, setStatusTarget] = useState<ThirdPartyJwtProvider | null>(null);
  // A query parameter rather than a path segment: the surrounding layout resolves its heading and
  // active nav item from the last path segment, which an id would take over.
  const [openItemId, setOpenItemId] = useQueryState("provider", parseAsString);
  // The position the user asked for, held only until the save and the project refetch behind it
  // settle; the switch then reads the stored value again.
  const [requestedTrust, setRequestedTrust] = useState<boolean | null>(null);

  const list = providers ?? [];
  const trustEnabled = requestedTrust ?? projectResponse?.data?.isThirdPartyJwtEnabled === true;
  const activeProviderCount = list.filter((p) => p.isActive).length;
  const canEnable = activeProviderCount > 0;

  const toggleTrust = async (next: boolean) => {
    setRequestedTrust(next);
    try {
      const result = await updateTrust(next);
      if (!result.isSuccess) {
        showErrorToast({ errors: result.errors ?? t("CERTIFICATES.TRUST_UPDATE_FAILED") });
        return;
      }
      showSuccessToast({
        description: next ? t("CERTIFICATES.TRUST_ENABLED") : t("CERTIFICATES.TRUST_DISABLED"),
      });
    } catch {
      showErrorToast({ errors: t("CERTIFICATES.TRUST_UPDATE_FAILED") });
    } finally {
      setRequestedTrust(null);
    }
  };

  const openAdd = (providerName?: string) => {
    setEditing(null);
    setPreset(providerName);
    void setIsFormOpen(true);
  };

  const openEdit = (provider: ThirdPartyJwtProvider) => {
    setEditing(provider);
    void setIsFormOpen(true);
  };

  const openClaimMapping = (provider: ThirdPartyJwtProvider) => setMapping(provider);

  const openDetails = (provider: ThirdPartyJwtProvider) => void setOpenItemId(provider.itemId);

  // Disabling stops tokens being accepted without discarding the configuration, so it is asked
  // about rather than done on the first click — the same confirmation client credentials use.
  const confirmStatusChange = async () => {
    if (!statusTarget) return;

    const willEnable = !statusTarget.isActive;
    const result = await saveProvider(toSavePayload(statusTarget, { isActive: willEnable }));

    if (!result.isSuccess) {
      showErrorToast({
        errors:
          Object.values(result.errors ?? {}).join(" ") ||
          (willEnable ? t("CERTIFICATES.ENABLE_FAILED") : t("CERTIFICATES.DISABLE_FAILED")),
      });
      return;
    }

    setStatusTarget(null);
    // Named by provider, not key: the key comes back masked, so it read as "**** enabled".
    showSuccessToast({
      description: willEnable
        ? t("CERTIFICATES.PROVIDER_ENABLED", { name: statusTarget.providerName })
        : t("CERTIFICATES.PROVIDER_DISABLED", { name: statusTarget.providerName }),
    });
  };

  const remove = async (provider: ThirdPartyJwtProvider) => {
    // Deleting the row is what revokes the credential: the encrypted secret lives on it, so
    // nothing is left behind elsewhere.
    const result = await deleteProvider(provider.itemId);

    if (!result.isSuccess) {
      showErrorToast({
        errors: Object.values(result.errors ?? {}).join(" ") || t("CERTIFICATES.DELETE_FAILED"),
      });
      return;
    }

    if (provider.itemId === openItemId) void setOpenItemId(null);
    showSuccessToast({
      description: t("CERTIFICATES.PROVIDER_REMOVED", { name: provider.providerName }),
    });
  };

  // One bar above the gallery: the trust switch and its label on the left, the page-level add on
  // the right, so neither floats on a row of its own. The add waits for the list, which the form
  // needs for its issuer checks.
  const controlBar = (
    <Card className="flex flex-wrap items-center justify-between gap-x-6 gap-y-2 px-4 py-2.5">
      <TrustToggle
        checked={trustEnabled}
        canEnable={canEnable}
        activeCount={activeProviderCount}
        totalCount={list.length}
        isLoading={isProjectLoading || isProvidersLoading}
        isError={isProjectError}
        isPending={isTrustPending}
        onToggle={(next) => {
          void toggleTrust(next);
        }}
      />
      {canManage && (
        <Button
          size="sm"
          className="ml-auto shrink-0"
          disabled={isProvidersLoading}
          onClick={() => openAdd()}
        >
          <Plus className="mr-2 h-4 w-4" />
          {t("CERTIFICATES.ADD_PROVIDER")}
        </Button>
      )}
    </Card>
  );

  if (isProvidersLoading) {
    return (
      <div className="space-y-6">
        {controlBar}
        <ExternalIdpGallerySkeleton />
      </div>
    );
  }

  const ambiguous = list.filter((p) => p.isActive && requiresIdpHeader(p, list));
  const opened = openItemId ? list.find((p) => p.itemId === openItemId) : undefined;

  const modals = (
    <>
      <ProviderFormModal
        open={isFormOpen}
        onOpenChange={(open) => {
          void setIsFormOpen(open);
          if (!open) {
            setEditing(null);
            setPreset(undefined);
          }
        }}
        existing={editing}
        presetProviderName={preset}
        projectKey={projectKey}
        siblingIssuers={list
          .filter((p) => p.isActive && p.itemId !== editing?.itemId)
          .map((p) => p.issuer)}
      />

      <MapJwtClaimModal
        open={!!mapping}
        onOpenChange={(open) => {
          if (!open) setMapping(null);
        }}
        provider={mapping && (list.find((p) => p.itemId === mapping.itemId) ?? mapping)}
      />

      <Dialog
        open={!!statusTarget}
        onOpenChange={(open) => {
          if (!open) setStatusTarget(null);
        }}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>
              {statusTarget?.isActive
                ? t("CERTIFICATES.DISABLE_PROVIDER")
                : t("CERTIFICATES.ENABLE_PROVIDER")}
            </DialogTitle>
            <DialogDescription>
              {statusTarget?.isActive
                ? t("CERTIFICATES.DISABLE_DESCRIPTION", { key: statusTarget?.key ?? "" })
                : t("CERTIFICATES.ENABLE_DESCRIPTION", { key: statusTarget?.key ?? "" })}
            </DialogDescription>
          </DialogHeader>
          <DialogFooter className="flex gap-2">
            <Button
              variant="outline"
              size="sm"
              onClick={() => setStatusTarget(null)}
              disabled={isTogglingActive}
            >
              {t("common:CANCEL")}
            </Button>
            <Button
              variant={statusTarget?.isActive ? "destructive" : "default"}
              size="sm"
              onClick={confirmStatusChange}
              disabled={isTogglingActive}
            >
              {statusTarget?.isActive ? t("CERTIFICATES.DISABLE") : t("CERTIFICATES.ENABLE")}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );

  if (opened) {
    return (
      <>
        <ProviderDetails
          provider={opened}
          allProviders={list}
          projectKey={projectKey}
          onBack={() => void setOpenItemId(null)}
          onEdit={openEdit}
          onMapClaims={openClaimMapping}
        />
        {modals}
      </>
    );
  }

  return (
    <div className="space-y-6">
      {controlBar}

      {ambiguous.length > 0 && (
        <Banner variant="warning">
          {t("CERTIFICATES.AMBIGUOUS", { count: ambiguous.length, header: "x-blocks-idp" })}
        </Banner>
      )}

      <ExternalIdpGallery
        providers={list}
        onAdd={openAdd}
        onToggleActive={setStatusTarget}
        isTogglingActive={isTogglingActive}
        onOpen={openDetails}
        onEdit={openEdit}
        onMapClaims={openClaimMapping}
        onDelete={remove}
      />

      {modals}
    </div>
  );
};
