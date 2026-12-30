import { useId, useState } from "react";
import { ChevronRight, Pencil, Plus, Power, PowerOff, Trash2, Waypoints } from "lucide-react";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";
import {
  externalIdpLabel,
  groupByCatalogue,
  providers as catalogue,
  type ExternalIdp,
} from "@blocks-idp/authentication/constants/authentication.constant";
import {
  getSigningAlgorithms,
  keySourceLabel,
  type ThirdPartyJwtProvider,
} from "@/cross-modules/identifier/models/third-party-jwt-provider.model";
import { ProviderLogo } from "./provider-logo";
import { useCan } from "@/lib/feature-access/feature-access-context";

const I18N_MODULE = "os.idp.auth";

const algorithmLabel = (value: number) =>
  getSigningAlgorithms().find((a) => a.value === value)?.label ?? "—";

/** What a configured entry can do; the page owns the dialogs and mutations behind each one. */
type ExternalIdpEntryActions = {
  onToggleActive: (provider: ThirdPartyJwtProvider) => void;
  isTogglingActive: boolean;
  onOpen: (provider: ThirdPartyJwtProvider) => void;
  onEdit: (provider: ThirdPartyJwtProvider) => void;
  onMapClaims: (provider: ThirdPartyJwtProvider) => void;
  onDelete: (provider: ThirdPartyJwtProvider) => void;
};

function Detail({
  label,
  value,
  muted,
}: Readonly<{ label: string; value: string; muted?: boolean }>) {
  return (
    <div className="space-y-1">
      <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">{label}</p>
      <div className={`break-all text-sm font-medium ${muted ? "text-muted-foreground" : ""}`}>
        {value}
      </div>
    </div>
  );
}

/**
 * One configured provider inside its type's card. The logo is the card's (an unknown name under
 * Others gets the fallback); the name is the catalogue label, or the stored string when unknown.
 */
function ProviderEntry({
  type,
  provider,
  onToggleActive,
  isTogglingActive,
  onOpen,
  onEdit,
  onMapClaims,
  onDelete,
}: Readonly<{ type: ExternalIdp; provider: ThirdPartyJwtProvider } & ExternalIdpEntryActions>) {
  const { t } = useT(I18N_MODULE);
  // Mapping claims, status, edit and delete change the provider (SPEC37 H13); Details stays.
  const canManage = useCan()("external-idp", "manage");

  return (
    <li>
      <div className="space-y-3 rounded-md border p-3">
        <div className="flex flex-wrap items-start justify-between gap-2">
          <div className="flex min-w-0 flex-wrap items-center gap-2">
            <ProviderLogo provider={type} size="inline" />
            <span className="break-all text-sm font-semibold">
              {externalIdpLabel(provider.providerName)}
            </span>
            <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs">{provider.key}</code>
            {!provider.isActive && <Badge variant="secondary">{t("CERTIFICATES.INACTIVE")}</Badge>}
          </div>
          <div className="flex flex-wrap gap-1">
            {canManage && (
              <Button
                size="sm"
                variant="outline"
                className="h-8"
                aria-label={t("CERTIFICATES.MAP_JWT_CLAIM_FOR", { key: provider.key })}
                onClick={() => onMapClaims(provider)}
              >
                <Waypoints className="mr-2 h-4 w-4" />
                {t("CERTIFICATES.MAP_JWT_CLAIM")}
              </Button>
            )}
            <Button
              size="sm"
              variant="ghost"
              className="h-8"
              aria-label={t("CERTIFICATES.VIEW_DETAILS_FOR", { key: provider.key })}
              onClick={() => onOpen(provider)}
            >
              {t("common:DETAILS")}
              <ChevronRight className="ml-1 h-4 w-4" />
            </Button>
            {canManage && (
              <>
                <Tooltip>
                  <TooltipTrigger asChild>
                    <Button
                      size="icon"
                      variant="ghost"
                      className={cn(
                        "h-8 w-8",
                        provider.isActive
                          ? "text-emerald-600 hover:text-destructive"
                          : "text-muted-foreground hover:text-emerald-600",
                      )}
                      aria-label={
                        provider.isActive
                          ? t("CERTIFICATES.DISABLE_KEY", { key: provider.key })
                          : t("CERTIFICATES.ENABLE_KEY", { key: provider.key })
                      }
                      disabled={isTogglingActive}
                      onClick={() => onToggleActive(provider)}
                    >
                      {provider.isActive ? (
                        <Power className="h-4 w-4" />
                      ) : (
                        <PowerOff className="h-4 w-4" />
                      )}
                    </Button>
                  </TooltipTrigger>
                  <TooltipContent>
                    {provider.isActive ? t("CERTIFICATES.DISABLE") : t("CERTIFICATES.ENABLE")}
                  </TooltipContent>
                </Tooltip>
                <Button
                  size="icon"
                  variant="ghost"
                  className="h-8 w-8"
                  aria-label={t("CERTIFICATES.EDIT_KEY", { key: provider.key })}
                  onClick={() => onEdit(provider)}
                >
                  <Pencil className="h-4 w-4" />
                </Button>
                <Button
                  size="icon"
                  variant="ghost"
                  className="h-8 w-8"
                  aria-label={t("CERTIFICATES.DELETE_KEY", { key: provider.key })}
                  onClick={() => onDelete(provider)}
                >
                  <Trash2 className="h-4 w-4" />
                </Button>
              </>
            )}
          </div>
        </div>

        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Detail label={t("CERTIFICATES.ISSUER")} value={provider.issuer} />
          <Detail
            label={t("CERTIFICATES.AUDIENCE")}
            value={
              provider.audiences?.length
                ? provider.audiences.join(", ")
                : t("CERTIFICATES.AUDIENCE_ANY")
            }
            muted={!provider.audiences?.length}
          />
          <Detail
            label={t("CERTIFICATES.ALGORITHM")}
            value={provider.algorithms?.map(algorithmLabel).join(", ") || "—"}
          />
          <Detail label={t("CERTIFICATES.KEY_SOURCE")} value={keySourceLabel(provider)} />
          <Detail
            label={t("CERTIFICATES.USER_ID_CLAIM")}
            value={provider.claimsMapping?.userId || "—"}
          />
        </div>
      </div>
    </li>
  );
}

/**
 * The card's status, in the footer whether or not the type has entries: a plain "Not configured"
 * pill, or an "N configured" button that folds the entry list away.
 */
function ConfigurationStatus({
  count,
  expanded,
  onToggle,
  listId,
}: Readonly<{ count: number; expanded: boolean; onToggle: () => void; listId: string }>) {
  const { t } = useT(I18N_MODULE);

  if (count === 0) {
    return (
      <span className="inline-flex shrink-0 items-center gap-1.5 rounded-full bg-muted px-2 py-0.5 text-[11px] font-semibold text-medium-emphasis">
        <span className="h-1.5 w-1.5 shrink-0 rounded-full bg-low-emphasis" />
        {t("EXTERNAL_IDP_GALLERY.NOT_CONFIGURED")}
      </span>
    );
  }

  return (
    <button
      type="button"
      aria-expanded={expanded}
      aria-controls={listId}
      onClick={onToggle}
      className="inline-flex shrink-0 items-center gap-1 rounded-full bg-muted px-2 py-0.5 text-[11px] font-semibold text-medium-emphasis transition-colors hover:text-high-emphasis focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2"
    >
      <ChevronRight
        className={cn(
          "h-3 w-3 shrink-0 transition-transform duration-200",
          expanded && "rotate-90",
        )}
      />
      {t("EXTERNAL_IDP_GALLERY.CONFIGURED_COUNT", { count })}
    </button>
  );
}

function ExternalIdpCard({
  type,
  entries,
  onAdd,
  ...actions
}: Readonly<
  {
    type: ExternalIdp;
    entries: ThirdPartyJwtProvider[];
    onAdd: (providerName: string) => void;
  } & ExternalIdpEntryActions
>) {
  const { t } = useT(I18N_MODULE);
  // Starts expanded every time; folding is a local view choice and is not remembered.
  const [expanded, setExpanded] = useState(true);
  const listId = useId();
  const addLabel = t("EXTERNAL_IDP_GALLERY.ADD_PROVIDER", { label: type.label });
  const canManage = useCan()("external-idp", "manage");

  return (
    <Card className="p-0">
      <CardContent className="flex flex-col gap-3.5 p-4 sm:p-5">
        <div className="flex items-start gap-3.5">
          <ProviderLogo provider={type} size="tile" />
          <div className="min-w-0 flex-1">
            <h3 className="text-[14.5px] font-semibold text-high-emphasis">{type.label}</h3>
            <p className="mt-1 text-[13px] leading-relaxed text-muted-foreground">
              {type.description}
            </p>
          </div>
          {canManage && (
            <Button
              type="button"
              variant="outline"
              size="sm"
              aria-label={addLabel}
              title={addLabel}
              className="h-7 w-7 shrink-0 p-0 hover:border-primary hover:bg-transparent hover:text-primary"
              onClick={() => onAdd(type.name)}
            >
              <Plus className="h-3.5 w-3.5" />
            </Button>
          )}
        </div>

        {entries.length > 0 && expanded && (
          <ul
            id={listId}
            aria-label={t("EXTERNAL_IDP_GALLERY.CONFIGURED_LIST", { label: type.label })}
            className="space-y-2"
          >
            {entries.map((provider) => (
              <ProviderEntry key={provider.itemId} type={type} provider={provider} {...actions} />
            ))}
          </ul>
        )}

        <div className="border-t pt-3">
          <ConfigurationStatus
            count={entries.length}
            expanded={expanded}
            onToggle={() => setExpanded((e) => !e)}
            listId={listId}
          />
        </div>
      </CardContent>
    </Card>
  );
}

type ExternalIdpGalleryProps = {
  providers: ThirdPartyJwtProvider[];
  /** Opens the add dialog with this stored name already picked. */
  onAdd: (providerName: string) => void;
} & ExternalIdpEntryActions;

/**
 * Every supported external IdP type as a card, in catalogue order and whatever the data, with
 * the configured providers listed under the type their stored name matches. Laid out like the
 * Identity Providers gallery.
 */
export function ExternalIdpGallery({
  providers,
  onAdd,
  ...actions
}: Readonly<ExternalIdpGalleryProps>) {
  const { t } = useT(I18N_MODULE);
  const groups = groupByCatalogue(providers);

  return (
    <section className="space-y-3">
      <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
        <h2 className="text-base font-semibold text-high-emphasis">
          {t("EXTERNAL_IDP_GALLERY.SECTION_TITLE")}
        </h2>
        <span className="text-sm text-muted-foreground">
          {t("EXTERNAL_IDP_GALLERY.SECTION_HINT")}
        </span>
      </div>
      <div className="grid grid-cols-1 items-start gap-4 lg:grid-cols-2">
        {catalogue.map((type) => (
          <ExternalIdpCard
            key={type.id}
            type={type}
            entries={groups[type.id]}
            onAdd={onAdd}
            {...actions}
          />
        ))}
      </div>
    </section>
  );
}

export const ExternalIdpGallerySkeleton = () => (
  <div className="space-y-3">
    <Skeleton className="h-4 w-40" />
    <div className="grid grid-cols-1 items-start gap-4 lg:grid-cols-2">
      {catalogue.map((type) => (
        <Card key={type.id} className="p-0">
          <CardContent className="flex flex-col gap-3.5 p-4 sm:p-5">
            <div className="flex items-start gap-3.5">
              <Skeleton className="h-10 w-10 shrink-0 rounded-[10px]" />
              <div className="flex-1 space-y-2">
                <Skeleton className="h-4 w-24" />
                <Skeleton className="h-3 w-3/4" />
              </div>
            </div>
            <Skeleton className="h-3 w-full" />
          </CardContent>
        </Card>
      ))}
    </div>
  </div>
);
